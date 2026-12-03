using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Witnix.Inference.Transcription;

/// faster-whisper's Silero VAD (silero_vad_v6.onnx + get_speech_timestamps), ported as is,
/// with the options app/transcription/openvino_whisper.speech_regions uses.
public sealed class SileroVad : IDisposable
{
    const int Sr = 16000, Window = 512, Context = 64;
    readonly InferenceSession session;

    public SileroVad(string modelPath)
    {
        var o = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 1, EnableCpuMemArena = false };
        session = new InferenceSession(modelPath, o);
    }

    public void Dispose() => session.Dispose();

    public float[] Probabilities(float[] audio)
    {
        var padded = new float[audio.Length + (Window - audio.Length % Window)];
        audio.CopyTo(padded, 0);
        var n = padded.Length / Window;
        var probs = new float[n];
        var h = new DenseTensor<float>([1, 1, 128]);
        var c = new DenseTensor<float>([1, 1, 128]);
        const int Batch = 10000;
        for (var b0 = 0; b0 < n; b0 += Batch)
        {
            var m = Math.Min(Batch, n - b0);
            var input = new DenseTensor<float>([m, Window + Context]);
            var span = input.Buffer.Span;
            for (var i = 0; i < m; i++)
            {
                var w = b0 + i;
                // context = last 64 samples of the previous window (zeros before the first)
                if (w > 0) padded.AsSpan((w - 1) * Window + Window - Context, Context).CopyTo(span.Slice(i * (Window + Context), Context));
                padded.AsSpan(w * Window, Window).CopyTo(span.Slice(i * (Window + Context) + Context, Window));
            }
            using var r = session.Run([
                NamedOnnxValue.CreateFromTensor("input", input),
                NamedOnnxValue.CreateFromTensor("h", h),
                NamedOnnxValue.CreateFromTensor("c", c)]);
            var outs = r.ToList();
            var p = outs[0].AsTensor<float>();
            for (var i = 0; i < m; i++) probs[b0 + i] = p.GetValue(i);
            h = outs[1].AsTensor<float>().ToDenseTensor();
            c = outs[2].AsTensor<float>().ToDenseTensor();
        }
        return probs;
    }

    /// get_speech_timestamps with VadOptions(max_speech_duration_s=maxSpeechSeconds)
    public List<(int Start, int End)> SpeechRegions(float[] audio, double maxSpeechSeconds)
    {
        const double threshold = 0.5, minSpeechMs = 0, minSilenceMs = 2000, padMs = 400;
        var negThreshold = Math.Max(threshold - 0.15, 0.01);
        double minSpeech = Sr * minSpeechMs / 1000, pad = Sr * padMs / 1000;
        double maxSpeech = Sr * maxSpeechSeconds - Window - 2 * pad;
        double minSilence = Sr * minSilenceMs / 1000, minSilenceAtMax = Sr * 98 / 1000.0;
        var probs = Probabilities(audio);

        var speeches = new List<int[]>();   // [start, end]
        int[]? cur = null;
        var triggered = false;
        int tempEnd = 0, prevEnd = 0, nextStart = 0;
        for (var i = 0; i < probs.Length; i++)
        {
            var p = probs[i];
            var pos = Window * i;
            if (p >= threshold && tempEnd != 0)
            {
                tempEnd = 0;
                if (nextStart < prevEnd) nextStart = pos;
            }
            if (p >= threshold && !triggered)
            {
                triggered = true;
                cur = [pos, 0];
                continue;
            }
            if (triggered && pos - cur![0] > maxSpeech)
            {
                if (prevEnd != 0)
                {
                    cur[1] = prevEnd;
                    speeches.Add(cur);
                    cur = null;
                    if (nextStart < prevEnd) triggered = false;
                    else cur = [nextStart, 0];
                    prevEnd = nextStart = tempEnd = 0;
                }
                else
                {
                    cur[1] = pos;
                    speeches.Add(cur);
                    cur = null;
                    prevEnd = nextStart = tempEnd = 0;
                    triggered = false;
                    continue;
                }
            }
            if (p < negThreshold && triggered)
            {
                if (tempEnd == 0) tempEnd = pos;
                if (pos - tempEnd > minSilenceAtMax) prevEnd = tempEnd;
                if (pos - tempEnd < minSilence) continue;
                cur![1] = tempEnd;
                if (cur[1] - cur[0] > minSpeech) speeches.Add(cur);
                cur = null;
                prevEnd = nextStart = tempEnd = 0;
                triggered = false;
            }
        }
        if (cur != null && audio.Length - cur[0] > minSpeech)
        {
            cur[1] = audio.Length;
            speeches.Add(cur);
        }
        for (var i = 0; i < speeches.Count; i++)
        {
            var s = speeches[i];
            if (i == 0) s[0] = (int)Math.Max(0, s[0] - pad);
            if (i != speeches.Count - 1)
            {
                var silence = speeches[i + 1][0] - s[1];
                if (silence < 2 * pad)
                {
                    s[1] += silence / 2;
                    speeches[i + 1][0] = Math.Max(0, speeches[i + 1][0] - silence / 2);
                }
                else
                {
                    s[1] = (int)Math.Min(audio.Length, s[1] + pad);
                    speeches[i + 1][0] = (int)Math.Max(0, speeches[i + 1][0] - pad);
                }
            }
            else s[1] = (int)Math.Min(audio.Length, s[1] + pad);
        }
        return speeches.Select(s => (s[0], s[1])).ToList();
    }
}
