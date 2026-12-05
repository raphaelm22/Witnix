namespace Witnix.Inference.Diarization;

/// Kaldi-compatible 80-bin log-mel filterbank, as WeSpeaker computes it
/// (25 ms / 10 ms, Hamming window as pyannote configures it, pre-emphasis 0.97, no dither, snip edges),
/// followed by per-utterance mean normalization.
public static class Fbank
{
    const int SampleRate = 16000, FrameLength = 400, FrameShift = 160, FftSize = 512, Bins = 80;
    static readonly float[] Window = MakeWindow();
    static readonly (int First, float[] Weights)[] MelBanks = MakeMelBanks();

    public static int NumFrames(int samples) => samples < FrameLength ? 0 : 1 + (samples - FrameLength) / FrameShift;

    public const int Shift = FrameShift;

    /// samples in [-1, 1]; writes NumFrames x 80 into dest (row-major).
    public static void Compute(ReadOnlySpan<float> samples, Span<float> dest)
    {
        var frames = NumFrames(samples.Length);
        LogMel(samples, 0, frames, dest);
        Normalize(dest[..(frames * Bins)]);
    }

    /// The log-mel rows of frames [first, first + count) of samples, before normalization: a
    /// frame depends only on its own 400 samples, so overlapping windows can share these rows.
    public static void LogMel(ReadOnlySpan<float> samples, int first, int count, Span<float> dest)
    {
        Span<float> frame = stackalloc float[FrameLength];
        Span<float> re = stackalloc float[FftSize];
        Span<float> im = stackalloc float[FftSize];
        Span<float> power = stackalloc float[FftSize / 2 + 1];
        for (var f = 0; f < count; f++)
        {
            var src = samples.Slice((first + f) * FrameShift, FrameLength);
            float mean = 0;
            for (var i = 0; i < FrameLength; i++) { frame[i] = src[i] * 32768f; mean += frame[i]; }
            mean /= FrameLength;
            for (var i = 0; i < FrameLength; i++) frame[i] -= mean;
            for (var i = FrameLength - 1; i > 0; i--) frame[i] -= 0.97f * frame[i - 1];
            frame[0] -= 0.97f * frame[0];
            re.Clear(); im.Clear();
            for (var i = 0; i < FrameLength; i++) re[i] = frame[i] * Window[i];
            Fft(re, im);
            for (var i = 0; i <= FftSize / 2; i++) power[i] = re[i] * re[i] + im[i] * im[i];
            var row = dest.Slice(f * Bins, Bins);
            for (var b = 0; b < Bins; b++)
            {
                var (firstBin, w) = MelBanks[b];
                float e = 0;
                for (var k = 0; k < w.Length; k++) e += w[k] * power[firstBin + k];
                row[b] = MathF.Log(MathF.Max(e, 1.1920929e-07f));
            }
        }
    }

    /// Cepstral mean normalization over the utterance (rows of 80), in place.
    public static void Normalize(Span<float> rows)
    {
        var frames = rows.Length / Bins;
        Span<float> colMean = stackalloc float[Bins];
        colMean.Clear();
        for (var f = 0; f < frames; f++)
            for (var b = 0; b < Bins; b++) colMean[b] += rows[f * Bins + b];
        for (var b = 0; b < Bins; b++) colMean[b] /= Math.Max(1, frames);
        for (var f = 0; f < frames; f++)
            for (var b = 0; b < Bins; b++) rows[f * Bins + b] -= colMean[b];
    }

    static float[] MakeWindow()
    {
        var w = new float[FrameLength];
        for (var i = 0; i < FrameLength; i++)
            w[i] = 0.54f - 0.46f * MathF.Cos(2 * MathF.PI * i / (FrameLength - 1));   // Hamming, as pyannote
        return w;
    }

    static (int, float[])[] MakeMelBanks()
    {
        static double Mel(double hz) => 1127.0 * Math.Log(1 + hz / 700.0);
        const double low = 20, high = SampleRate / 2.0;
        double melLow = Mel(low), melHigh = Mel(high), delta = (melHigh - melLow) / (Bins + 1);
        var banks = new (int, float[])[Bins];
        for (var b = 0; b < Bins; b++)
        {
            double left = melLow + b * delta, center = left + delta, right = center + delta;
            int first = -1, last = -1;
            var weights = new float[FftSize / 2];
            for (var i = 0; i < FftSize / 2; i++)
            {
                var mel = Mel(i * (double)SampleRate / FftSize);
                if (mel <= left || mel >= right) continue;
                weights[i] = (float)(mel <= center ? (mel - left) / (center - left) : (right - mel) / (right - center));
                if (first < 0) first = i;
                last = i;
            }
            banks[b] = (first, weights[first..(last + 1)]);
        }
        return banks;
    }

    static void Fft(Span<float> re, Span<float> im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var ang = -2 * Math.PI / len;
            float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
            for (var i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
    }
}
