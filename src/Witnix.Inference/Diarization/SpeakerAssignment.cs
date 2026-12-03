namespace Witnix.Inference.Diarization;

/// Puts speaker labels on transcript segments, as the Python app does.
public static class SpeakerAssignment
{
    /// diarizer._merge_diarization_with_transcript: each segment takes the speaker whose turn
    /// overlaps it most ("Unknown" when none does).
    public static string[] ByOverlap(IReadOnlyList<(double Start, double End)> segments, IReadOnlyList<Diarizer.Turn> turns)
    {
        var labels = new string[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            var (start, end) = segments[i];
            var best = "Unknown";
            var bestOverlap = 0.0;
            foreach (var t in turns)
            {
                var overlap = Math.Max(0, Math.Min(end, t.End) - Math.Max(start, t.Start));
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    best = t.Speaker;
                }
            }
            labels[i] = best;
        }
        return labels;
    }

    /// SimpleDiarizer: without a diarization model, "You" when the microphone track is louder over
    /// the segment, "Remote" when the system track is. Each track uses its own sample rate.
    public static string[] YouOrRemote(IReadOnlyList<(double Start, double End)> segments,
        float[]? mic, int micRate, float[]? system, int systemRate)
    {
        var labels = new string[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            var (start, end) = segments[i];
            var m = mic is null ? 0 : Rms(mic, micRate, start, end);
            var s = system is null ? 0 : Rms(system, systemRate, start, end);
            labels[i] = m > s * 1.5 ? "You" : s > m * 1.5 ? "Remote" : m >= s ? "You" : "Remote";
        }
        return labels;
    }

    static double Rms(float[] data, int rate, double startS, double endS)
    {
        var start = (int)(startS * rate);
        var end = Math.Min((int)(endS * rate), data.Length);
        if (start >= data.Length || end <= start) return 0;
        double sum = 0;
        for (var i = start; i < end; i++) sum += data[i] * (double)data[i];
        return Math.Sqrt(sum / (end - start));
    }
}
