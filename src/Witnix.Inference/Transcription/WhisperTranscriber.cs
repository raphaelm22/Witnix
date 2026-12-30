using Witnix.Inference.OpenVino;

namespace Witnix.Inference.Transcription;

/// Transcription the way the Python app does it on the Intel GPU (#131): Silero VAD first
/// (Whisper invents text over silence), speech joined into batches of at most 60 s, each batch
/// decoded by Whisper, and times mapped back to the recording. A GPU that fails, at load or
/// mid-run, hands over to the CPU in the same engine and the run continues from that batch.
/// Every batch passes the GPU gate, so a live batch can go between two batches of a job.
/// `open` makes the backend for a device ("NVIDIA", "GPU" or "CPU"); "CPU" must always work.
public sealed class WhisperTranscriber(Func<string, IWhisperEngine> open, SileroVad vad, PriorityGate gate) : IDisposable
{
    public const int SampleRate = 16000;
    public const int MaxBatchSeconds = 60;

    IWhisperEngine? whisper;

    /// OpenVINO's Whisper for "GPU" (Intel) and "CPU", with the model in `modelDir`.
    public WhisperTranscriber(string modelDir, SileroVad vad, string? cacheDir, PriorityGate gate)
        : this(device => new OvWhisper(modelDir, device, cacheDir), vad, gate) { }

    /// The device Whisper runs on now: "NVIDIA", "GPU" or "CPU".
    public string? Device => whisper?.Device;

    public SileroVad Vad => vad;

    public sealed record Segment(double Start, double End, string Text, string? Language = null);

    /// The language most of the text was heard in, each batch having been heard on its own; null
    /// when the engine did not say.
    public static string? SpokenLanguage(IEnumerable<Segment> segments) => segments
        .Where(s => !string.IsNullOrEmpty(s.Language))
        .GroupBy(s => s.Language)
        .MaxBy(g => g.Sum(s => s.End - s.Start))?.Key;

    /// Segments: the batch's text. Until: the second of the recording up to which all is done.
    public readonly record struct Progress(int BatchesDone, int Batches, string Device, IReadOnlyList<Segment> Segments, double Until);

    /// Loads Whisper on the preferred device ("NVIDIA", "GPU" or "CPU"); falls back to the CPU.
    /// Returns the error that caused a fallback, if any.
    public Exception? Load(string preferredDevice)
    {
        using var _ = gate.Enter(priority: false);
        if (whisper?.Device == preferredDevice) return null;
        whisper?.Dispose();
        whisper = null;
        try
        {
            whisper = open(preferredDevice);
            return null;
        }
        catch (Exception e) when (preferredDevice != "CPU" && IsDeviceFailure(e))
        {
            whisper = open("CPU");
            return e;
        }
    }

    /// Transcribes audio[offset..] and returns segments in recording time. The VAD regions are
    /// computed on the slice; batches are the only progress (and cancellation) points. The first
    /// progress, with no batch done, comes when the batches are known.
    public List<Segment> Transcribe(float[] audio, int offset, string? language,
        Action<Progress>? progress = null, Action<Exception>? deviceFallback = null, CancellationToken ct = default)
    {
        var slice = offset == 0 ? audio : audio[offset..];
        var regions = vad.SpeechRegions(slice, MaxBatchSeconds);
        var batches = PlanBatches(regions, MaxBatchSeconds * SampleRate);
        var segments = new List<Segment>();
        var shift = offset / (double)SampleRate;
        if (batches.Count > 0) progress?.Invoke(new Progress(0, batches.Count, whisper?.Device ?? "", [], shift));
        for (var b = 0; b < batches.Count; b++)
        {
            ct.ThrowIfCancellationRequested();
            var decoded = DecodeBatch(slice, batches[b], language, priority: false, deviceFallback, ct)
                .ConvertAll(s => s with { Start = s.Start + shift, End = s.End + shift });
            segments.AddRange(decoded);
            progress?.Invoke(new Progress(b + 1, batches.Count, whisper!.Device, decoded, batches[b][^1].End / (double)SampleRate + shift));
        }
        return segments;
    }

    /// Decodes one batch of regions of `audio`; times are relative to the start of `audio`.
    public List<Segment> DecodeBatch(float[] audio, List<(int Start, int End)> batch, string? language, bool priority,
        Action<Exception>? deviceFallback, CancellationToken ct, float scale = 1f)
    {
        if (whisper is null) Load("GPU");
        var speech = new float[batch.Sum(r => r.End - r.Start)];
        var o = 0;
        foreach (var (s, e) in batch)
        {
            audio.AsSpan(s, e - s).CopyTo(speech.AsSpan(o));
            o += e - s;
        }
        if (scale != 1f)
            for (var i = 0; i < speech.Length; i++) speech[i] *= scale;

        List<WhisperChunk> chunks;
        using (gate.Enter(priority, ct))
        {
            try
            {
                chunks = whisper!.Generate(speech, language);
            }
            catch (Exception e) when (whisper!.Device != "CPU" && IsDeviceFailure(e))
            {
                // e.g. ZE_RESULT_ERROR_DEVICE_LOST: go on on the CPU
                deviceFallback?.Invoke(e);
                whisper.Dispose();
                whisper = open("CPU");
                chunks = whisper.Generate(speech, language);
            }
        }
        var duration = speech.Length / (double)SampleRate;
        var segments = new List<Segment>();
        foreach (var c in chunks)
        {
            var text = c.Text.Trim();
            if (text.Length == 0) continue;
            var end = double.IsFinite(c.End) && c.End >= c.Start ? c.End : duration;
            segments.Add(new Segment(ToOriginal(batch, c.Start, isEnd: false), ToOriginal(batch, end, isEnd: true), text, c.Language));
        }
        return segments;
    }

    static bool IsDeviceFailure(Exception e) => e is OpenVinoException or GpuBackendException;

    /// openvino_whisper.plan_batches: consecutive regions up to maxSamples; a region longer than
    /// the limit is a batch of its own.
    public static List<List<(int Start, int End)>> PlanBatches(List<(int Start, int End)> regions, int maxSamples)
    {
        var batches = new List<List<(int, int)>>();
        var current = new List<(int, int)>();
        var size = 0;
        foreach (var (start, end) in regions)
        {
            if (current.Count > 0 && size + (end - start) > maxSamples)
            {
                batches.Add(current);
                current = [];
                size = 0;
            }
            current.Add((start, end));
            size += end - start;
        }
        if (current.Count > 0) batches.Add(current);
        return batches;
    }

    /// openvino_whisper.TimeMap.to_original: a time in the concatenated speech → recording time.
    /// A start exactly on a region boundary belongs to the next region; an end, to the previous.
    internal static double ToOriginal(List<(int Start, int End)> batch, double t, bool isEnd)
    {
        var spans = new List<(double BatchStart, double Start, double Length)>();
        var offset = 0;
        foreach (var (s, e) in batch)
        {
            spans.Add((offset / (double)SampleRate, s / (double)SampleRate, (e - s) / (double)SampleRate));
            offset += e - s;
        }
        t = Math.Clamp(t, 0, offset / (double)SampleRate);
        var span = spans[0];
        foreach (var c in spans.Skip(1))
        {
            if (t > c.BatchStart || (!isEnd && t == c.BatchStart)) span = c;
            else break;
        }
        return span.Start + Math.Min(t - span.BatchStart, span.Length);
    }

    public void Dispose() => whisper?.Dispose();
}
