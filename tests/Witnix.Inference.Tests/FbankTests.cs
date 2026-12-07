using Witnix.Inference.Diarization;

namespace Witnix.Inference.Tests;

public class FbankTests
{
    /// The diarizer computes the rows of overlapping windows once and normalizes per window:
    /// that must give exactly the numbers of each window computed alone.
    [Fact]
    public void Shared_rows_of_overlapping_windows_equal_each_window_alone()
    {
        const int win = 160000, step = 16000, windows = 4;
        var rng = new Random(5);
        var audio = Enumerable.Range(0, win + (windows - 1) * step).Select(i => (float)(0.3 * Math.Sin(i * 0.01) + 0.05 * (rng.NextDouble() - 0.5))).ToArray();
        var frames = Fbank.NumFrames(win);
        var perStep = step / Fbank.Shift;
        var rows = (windows - 1) * perStep + frames;
        var shared = new float[rows * 80];
        Fbank.LogMel(audio, 0, 100, shared.AsSpan(0, 100 * 80));                       // in two pieces, as the
        Fbank.LogMel(audio, 100, rows - 100, shared.AsSpan(100 * 80, (rows - 100) * 80)); // diarizer splits them

        for (var w = 0; w < windows; w++)
        {
            var alone = new float[frames * 80];
            Fbank.Compute(audio.AsSpan(w * step, win), alone);
            var fromShared = shared.AsSpan(w * perStep * 80, frames * 80).ToArray();
            Fbank.Normalize(fromShared);
            Assert.Equal(alone, fromShared);
        }
    }
}
