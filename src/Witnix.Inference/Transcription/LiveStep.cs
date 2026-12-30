namespace Witnix.Inference.Transcription;

/// Transcription while recording, one step at a time (the Python app's LiveSession.step, #139).
/// Stateless: the caller keeps how far the recording is done and the running peak, and passes
/// the mixed audio from that point on. A step transcribes only speech that has settled (ended
/// 3 s before the end of what was written, more than the VAD's 2 s minimum silence), in batches
/// long enough for context (see Limits); a short last batch waits for more speech.
public static class LiveStep
{
    public const double SettleSeconds = 3.0;

    /// MinBatchSeconds: the least speech decoded at once. MaxStretchSeconds: where unbroken
    /// speech is cut, and the most a batch gathers.
    public sealed record Limits(double MinBatchSeconds, int MaxStretchSeconds);

    public static Limits Whisper { get; } = new(30, WhisperTranscriber.MaxBatchSeconds);
    /// The light engine loses almost nothing on 20 s stretches, and someone following a draft
    /// should not wait a minute for it.
    public static Limits Light { get; } = new(5, 20);
    public const float TargetPeak = 0.95f; // as combined_audio.wav is normalized

    /// Segments in recording time; DoneUntil: samples transcribed or skipped as silence.
    public sealed record Result(List<WhisperTranscriber.Segment> Segments, long DoneUntil);

    /// audio: the live mix from doneUntil on. normalize: true when the mix has two tracks
    /// (combined_audio.wav is normalized only then; a lone track is copied verbatim).
    public static Result Run(WhisperTranscriber whisper, float[] audio, long doneUntil, float runningPeak, bool normalize,
        string? language, Limits limits, Action<Exception>? deviceFallback, CancellationToken ct)
    {
        const int sr = WhisperTranscriber.SampleRate;
        if (audio.Length < (SettleSeconds + limits.MinBatchSeconds) * sr) return new([], doneUntil);

        var (batches, consumed) = Plan(audio.Length, whisper.Vad.SpeechRegions(audio, limits.MaxStretchSeconds), limits);

        var scale = normalize && runningPeak > 0 ? TargetPeak / runningPeak : 1f;
        var offset = doneUntil / (double)sr;
        var segments = new List<WhisperTranscriber.Segment>();
        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var s in whisper.DecodeBatch(audio, batch, language, priority: true, deviceFallback, ct, scale))
                segments.Add(s with { Start = s.Start + offset, End = s.End + offset });
        }
        return new(segments, doneUntil + consumed);
    }

    /// What a step decodes of `length` samples whose speech is `regions`, and how many samples
    /// are done with after it.
    public static (List<List<(int Start, int End)>> Batches, int Consumed) Plan(int length, List<(int Start, int End)> regions, Limits limits)
    {
        const int sr = WhisperTranscriber.SampleRate;
        var limit = length - (int)(SettleSeconds * sr);
        if (limit < limits.MinBatchSeconds * sr) return ([], 0);
        // the silence before the first speech is consumed, so it is not scanned again next time
        var leading = Math.Min(regions.Count > 0 ? regions[0].Start : limit, limit);
        var ready = regions.Where(r => r.End <= limit).ToList();
        var batches = WhisperTranscriber.PlanBatches(ready, limits.MaxStretchSeconds * sr);
        while (batches.Count > 0 && batches[^1].Sum(r => r.End - r.Start) < limits.MinBatchSeconds * sr) batches.RemoveAt(batches.Count - 1);
        return batches.Count == 0 ? (batches, Math.Max(0, leading)) : (batches, batches[^1][^1].End);
    }
}
