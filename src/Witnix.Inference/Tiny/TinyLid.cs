using System.Runtime.InteropServices;
using Witnix.Core.Settings;
using Witnix.Inference.Transcription;
using static Witnix.Inference.Tiny.TinyAsrNative;

namespace Witnix.Inference.Tiny;

/// Which of the light engine's languages a recording is in (tinylid, in the same DLL). The
/// engine takes one language and never guesses it, so this answers first, once per recording.
public sealed unsafe class TinyLid : IDisposable
{
    public const string Model = "tinylid.bin";
    public const double SureEnough = 0.6;
    public const int Stretches = 3;

    IntPtr model;

    public TinyLid(string modelPath, string vadPath, string? libraryDir = null)
    {
        if (TinyAsr.Unavailable(libraryDir) is { } why) throw new TinyAsrException(why);
        var bytes = File.ReadAllBytes(modelPath);
        fixed (byte* p = bytes) model = tinylid_load(p, (nuint)bytes.Length);
        if (model == IntPtr.Zero) throw new TinyAsrException($"tinylid did not load {modelPath}: not a model it reads");
        var vad = File.ReadAllBytes(vadPath);
        int refused;
        fixed (byte* p = vad) refused = tinylid_set_vad(model, p, (nuint)vad.Length);
        if (refused != 0)
        {
            Dispose();
            throw new TinyAsrException($"tinylid did not take the VAD in {vadPath}");
        }
        tinylid_set_threads(model, TinyAsr.Threads);
    }

    /// The likeliest language of the speech (16 kHz mono) and how sure it is; null when it hears none.
    public (string? Language, float Probability) Detect(float[] speech)
    {
        var language = stackalloc byte[32];
        float probability = 0;
        int found;
        fixed (float* pcm = speech)
            found = tinylid_detect(model, pcm, (nuint)speech.Length, string.Join(',', LightEngine.Languages), language, 32, &probability);
        return found == 1 ? (Marshal.PtrToStringUTF8((IntPtr)language), probability) : (null, 0);
    }

    /// The language of a recording, from up to three one-minute stretches of its speech (the
    /// VAD's regions): the first answer sure enough wins, and null says that none was.
    public static string? Pick(float[] audio, List<(int Start, int End)> regions, Func<float[], (string? Language, float Probability)> detect)
    {
        foreach (var stretch in WhisperTranscriber.PlanBatches(regions, WhisperTranscriber.MaxBatchSeconds * WhisperTranscriber.SampleRate).Take(Stretches))
        {
            var speech = stretch.SelectMany(r => audio[r.Start..r.End]).ToArray();
            var (language, probability) = detect(speech);
            if (language is not null && probability >= SureEnough) return language;
        }
        return null;
    }

    public void Dispose()
    {
        if (model != IntPtr.Zero) tinylid_free(model);
        model = IntPtr.Zero;
    }
}
