namespace Witnix.Audio;

/// Resamples a stream chunk by chunk with the same Kaiser-windowed sinc as Resampler, keeping
/// the filter's history across chunks. Resampling each chunk on its own clicks at every chunk
/// boundary (the Python app had that crackle until it moved to a stateful resampler).
public sealed class StreamingResampler
{
    const int HalfTaps = 32;
    readonly double step;          // input samples per output sample
    readonly double cutoff;
    readonly double halfWidth;
    readonly List<float> history = [];
    double position;               // next output time, in input samples relative to history[0]

    public int FromRate { get; }
    public int ToRate { get; }

    public StreamingResampler(int fromRate, int toRate)
    {
        FromRate = fromRate;
        ToRate = toRate;
        step = (double)fromRate / toRate;
        cutoff = Math.Min(1.0, (double)toRate / fromRate);
        halfWidth = HalfTaps / cutoff;
    }

    /// The output for this chunk: every output sample whose filter window is complete.
    public float[] Process(ReadOnlySpan<float> input)
    {
        if (FromRate == ToRate) return input.ToArray();
        foreach (var x in input) history.Add(x);
        var output = new List<float>();
        while (position + halfWidth < history.Count)
        {
            output.Add(Sample(position));
            position += step;
        }
        // keep only what later windows still need
        var drop = (int)Math.Floor(position - halfWidth) - 1;
        if (drop > 0)
        {
            history.RemoveRange(0, Math.Min(drop, history.Count));
            position -= drop;
        }
        return output.ToArray();
    }

    /// The remaining output at the end of the stream (windows padded with silence).
    public float[] Flush()
    {
        if (FromRate == ToRate) return [];
        var output = new List<float>();
        while (position < history.Count)
        {
            output.Add(Sample(position));
            position += step;
        }
        history.Clear();
        position = 0;
        return output.ToArray();
    }

    float Sample(double center)
    {
        var first = (int)Math.Ceiling(center - halfWidth);
        var last = (int)Math.Floor(center + halfWidth);
        double acc = 0, norm = 0;
        // samples before the start or after the end of the stream count as silence
        for (var j = first; j <= last; j++)
        {
            var w = Resampler.Weight(j - center, cutoff, halfWidth);
            norm += w;
            if (j >= 0 && j < history.Count) acc += history[j] * w;
        }
        return norm == 0 ? 0 : (float)(acc / norm);
    }
}
