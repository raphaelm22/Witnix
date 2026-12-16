namespace Witnix.Audio;

/// A recording's audio through the time stretch, read in pieces from where the reader is.
public sealed class StretchReader(AudioReader reader, double speed)
{
    readonly TimeStretch stretch = new(reader.Rate) { Speed = speed };
    readonly float[] input = new float[2048];
    readonly double start = (double)reader.Position / reader.Rate;
    float[] output = new float[8192];
    int held, offset;   // produced samples not handed out yet
    double played;      // seconds of the recording handed out
    volatile float speedNow = (float)speed;
    bool ended;

    /// Where what was handed out ends, in seconds of the recording.
    public double Position => start + played;
    public bool Finished { get; private set; }

    public void SetSpeed(double value) => speedNow = (float)value;

    /// Fills dest; less than asked for, then 0, at the end.
    public int Read(Span<float> dest)
    {
        var written = 0;
        while (written < dest.Length)
        {
            if (held == 0 && !Refill()) break;
            var n = Math.Min(held, dest.Length - written);
            output.AsSpan(offset, n).CopyTo(dest[written..]);
            offset += n;
            held -= n;
            written += n;
            played += n * (double)speedNow / reader.Rate;
        }
        if (written == 0) Finished = true;
        return written;
    }

    bool Refill()
    {
        stretch.Speed = speedNow;
        offset = 0;
        if (output.Length < input.Length * 4) output = new float[input.Length * 4];
        while (true)
        {
            if (ended)
            {
                held = stretch.Flush(output);
                return held > 0;
            }
            var n = reader.Read(input);
            if (n == 0)
            {
                ended = true;
                continue;
            }
            held = stretch.Process(input.AsSpan(0, n), output);
            if (held > 0) return true;
        }
    }
}
