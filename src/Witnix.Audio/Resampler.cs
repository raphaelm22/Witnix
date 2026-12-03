namespace Witnix.Audio;

/// Band-limited resampling with a Kaiser-windowed sinc (the same family as scipy's
/// resample_poly, which the Python app uses for capture). Whole-buffer here; capture uses a
/// streaming variant so chunk boundaries never click.
public static class Resampler
{
    const int HalfTaps = 32;      // per side, at the lower of the two rates
    const double KaiserBeta = 8.0;

    public static float[] Resample(float[] input, int fromRate, int toRate)
    {
        if (fromRate == toRate) return (float[])input.Clone();
        var ratio = (double)toRate / fromRate;
        var outLength = (int)Math.Ceiling(input.Length * ratio);
        var output = new float[outLength];
        // cutoff at the lower Nyquist, so downsampling does not alias
        var cutoff = Math.Min(1.0, ratio);
        var halfWidth = HalfTaps / cutoff;
        Parallel.For(0, (outLength + 4095) / 4096, block =>
        {
            var end = Math.Min(outLength, (block + 1) * 4096);
            for (var i = block * 4096; i < end; i++)
            {
                var center = i / ratio;
                var first = (int)Math.Ceiling(center - halfWidth);
                var last = (int)Math.Floor(center + halfWidth);
                double acc = 0, norm = 0;
                // samples past either end count as silence (the filter is not renormalized there)
                for (var j = first; j <= last; j++)
                {
                    var w = Weight(j - center, cutoff, halfWidth);
                    norm += w;
                    if (j >= 0 && j < input.Length) acc += input[j] * w;
                }
                output[i] = norm == 0 ? 0 : (float)(acc / norm);
            }
        });
        return output;
    }

    /// Filter weight of an input sample at `offset` input samples from the output time.
    internal static double Weight(double offset, double cutoff, double halfWidth) =>
        Sinc(offset * cutoff) * Kaiser(offset / halfWidth);

    static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    // the window is evaluated per tap of every output sample: tabulated, linearly interpolated
    const int KaiserPoints = 8192;
    static readonly double[] KaiserTable = BuildKaiserTable();

    static double Kaiser(double t)
    {
        t = Math.Abs(t);
        if (t >= 1) return 0;
        var x = t * KaiserPoints;
        var i = (int)x;
        return KaiserTable[i] + (KaiserTable[i + 1] - KaiserTable[i]) * (x - i);
    }

    static double[] BuildKaiserTable()
    {
        var table = new double[KaiserPoints + 2];
        var norm = BesselI0(KaiserBeta);
        for (var i = 0; i <= KaiserPoints; i++)
        {
            var t = i / (double)KaiserPoints;
            table[i] = BesselI0(KaiserBeta * Math.Sqrt(Math.Max(0, 1 - t * t))) / norm;
        }
        return table;
    }

    static double BesselI0(double x)
    {
        double sum = 1, term = 1, half = x / 2;
        for (var k = 1; k < 50; k++)
        {
            term *= half / k * (half / k);
            sum += term;
            if (term < 1e-12 * sum) break;
        }
        return sum;
    }
}
