namespace Witnix.Audio;

/// Plays speech faster (or slower) without changing its pitch: WSOLA. Frames of 30 ms are
/// taken from the input every hop × Speed and overlap-added every hop, each one shifted by up
/// to 10 ms to where it best continues the previous one, so voices stay smooth instead of
/// warbling. At Speed 1 the input comes out unchanged (each frame's best fit is its own place).
public sealed class TimeStretch
{
    readonly int frame, hop, tolerance;
    readonly float[] window;
    readonly float[] overlap;

    float[] input = new float[1 << 15];
    int count;          // samples held in input
    long inputStart;    // absolute index of input[0]
    double nominal;     // absolute start of the next frame, before the shift
    long previous = -1; // absolute start of the previous frame taken
    bool flushed;

    /// Output per unit of input time. Can change while playing.
    public double Speed { get; set; } = 1;

    public TimeStretch(int rate)
    {
        frame = Math.Max(8, rate * 30 / 1000) & ~1;
        hop = frame / 2;
        tolerance = rate * 10 / 1000;
        // periodic Hann: frames half a frame apart add up to exactly 1
        window = new float[frame];
        for (var i = 0; i < frame; i++) window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / frame));
        overlap = new float[frame];
    }

    /// Adds input and writes what can be produced to output; returns the samples written. Call
    /// with an empty input to drain what is left (output must take at least a frame).
    public int Process(ReadOnlySpan<float> samples, Span<float> output)
    {
        Append(samples);
        var written = 0;
        while (written + hop <= output.Length && TryFrame(output.Slice(written, hop))) written += hop;
        return written;
    }

    /// The end of the input: pads with silence once so the last frames come out; call until
    /// it returns 0.
    public int Flush(Span<float> output)
    {
        if (!flushed)
        {
            flushed = true;
            Append(new float[frame + 2 * tolerance + hop]);
        }
        return Process([], output);
    }

    void Append(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return;
        // drop what no frame can reach any more
        var keepFrom = Math.Min((long)nominal - tolerance, previous < 0 ? long.MaxValue : previous + hop);
        var drop = (int)Math.Clamp(keepFrom - inputStart, 0, count);
        if (drop > 0)
        {
            Array.Copy(input, drop, input, 0, count - drop);
            count -= drop;
            inputStart += drop;
        }
        if (count + samples.Length > input.Length) Array.Resize(ref input, Math.Max(input.Length * 2, count + samples.Length));
        samples.CopyTo(input.AsSpan(count));
        count += samples.Length;
    }

    bool TryFrame(Span<float> output)
    {
        var center = (long)Math.Round(nominal);
        var end = inputStart + count;
        if (center + tolerance + frame > end) return false;
        if (previous >= 0 && previous + hop + frame > end) return false;

        var start = previous < 0 ? center : BestStart(center);
        var x = input.AsSpan((int)(start - inputStart), frame);
        for (var i = 0; i < frame; i++) overlap[i] += window[i] * x[i];
        overlap.AsSpan(0, hop).CopyTo(output);
        Array.Copy(overlap, hop, overlap, 0, frame - hop);
        Array.Clear(overlap, frame - hop, hop);

        previous = start;
        nominal += hop * Speed;
        return true;
    }

    /// The start near center whose frame best matches what naturally follows the previous one.
    long BestStart(long center)
    {
        var target = input.AsSpan((int)(previous + hop - inputStart), frame);
        // no shift wins ties: at Speed 1 that keeps the input exactly as it was
        var best = center;
        var bestScore = Score(target, center);
        for (var shift = -tolerance; shift <= tolerance; shift++)
        {
            var at = center + shift;
            if (shift == 0 || at < inputStart) continue;
            var score = Score(target, at);
            if (score > bestScore)
            {
                bestScore = score;
                best = at;
            }
        }
        return best;
    }

    // normalized cross-correlation, on every other sample: plenty for choosing a shift
    double Score(ReadOnlySpan<float> target, long at)
    {
        var c = input.AsSpan((int)(at - inputStart), frame);
        double dot = 0, energy = 1e-9;
        for (var i = 0; i < frame; i += 2)
        {
            dot += target[i] * c[i];
            energy += c[i] * c[i];
        }
        return dot / Math.Sqrt(energy);
    }
}
