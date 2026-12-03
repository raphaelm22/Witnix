namespace Witnix.Inference.Transcription;

/// Transcription while recording, one step at a time (the Python app's LiveSession.step, #139).
/// Stateless: the caller keeps how far the recording is done and the running peak, and passes
/// the mixed audio from that point on. A step transcribes only speech that has settled (ended
/// 3 s before the end of what was written, more than the VAD's 2 s minimum silence), in batches
/// of at least 30 s for context; a short last batch waits for more speech.
public static class LiveStep
{
    public const double SettleSeconds = 3.0;
    public const double MinBatchSeconds = 30.0;
    public const float TargetPeak = 0.95f; // as combined_audio.wav is normalized

    /// Segments in recording time; DoneUntil: samples transcribed or skipped as silence.
    public sealed record Result(List<WhisperTranscriber.Segment> Segments, long DoneUntil);

    /// audio: the live mix from doneUntil on. normalize: true when the mix has two tracks
    /// (combined_audio.wav is normalized only then; a lone track is copied verbatim).
    public static Result Run(WhisperTranscriber whisper, float[] audio, long doneUntil, float runningPeak, bool normalize,
        string? language, Action<Exception>? deviceFallback, CancellationToken ct)
    {
        const int sr = WhisperTranscriber.SampleRate;
        var settle = (int)(SettleSeconds * sr);
        var minBatch = (int)(MinBatchSeconds * sr);
        if (audio.Length < settle + minBatch) return new([], doneUntil);

        var regions = whisper.Vad.SpeechRegions(audio, WhisperTranscriber.MaxBatchSeconds);
        var limit = audio.Length - settle;
        // the silence before the first speech is consumed, so it is not scanned again next time
        var leading = Math.Min(regions.Count > 0 ? regions[0].Start : limit, limit);
        var ready = regions.Where(r => r.End <= limit).ToList();
        var batches = WhisperTranscriber.PlanBatches(ready, WhisperTranscriber.MaxBatchSeconds * sr);
        while (batches.Count > 0 && batches[^1].Sum(r => r.End - r.Start) < minBatch) batches.RemoveAt(batches.Count - 1);
        if (batches.Count == 0) return new([], doneUntil + Math.Max(0, leading));

        var scale = normalize && runningPeak > 0 ? TargetPeak / runningPeak : 1f;
        var offset = doneUntil / (double)sr;
        var segments = new List<WhisperTranscriber.Segment>();
        foreach (var batch in batches)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var s in whisper.DecodeBatch(audio, batch, language, priority: true, deviceFallback, ct, scale))
                segments.Add(s with { Start = s.Start + offset, End = s.End + offset });
        }
        return new(segments, doneUntil + batches[^1][^1].End);
    }
}
