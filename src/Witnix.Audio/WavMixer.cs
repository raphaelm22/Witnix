namespace Witnix.Audio;

/// The Python app's mix_wav_files: tracks summed with equal weight (index-aligned; the start
/// alignment already happened at capture), then peak-normalized. A lone track is copied as is.
public static class WavMixer
{
    public enum Normalize { Always, IfClipping }

    /// Mixes 16-bit mono WAVs of the same rate into dest. Returns false when no input exists.
    public static bool Mix(IReadOnlyList<string> inputs, string dest, Normalize normalize, double targetPeak = 0.95)
    {
        var present = inputs.Where(File.Exists).ToList();
        if (present.Count == 0) return false;
        if (present.Count == 1)
        {
            // dest is there whole or not at all: recovery counts on it
            File.Copy(present[0], dest + ".tmp", overwrite: true);
            File.Move(dest + ".tmp", dest, overwrite: true);
            return true;
        }
        var tracks = present.Select(AudioFile.ReadWav).ToList();
        var rate = tracks[0].Rate;
        if (tracks.Any(t => t.Rate != rate)) throw new InvalidDataException("tracks have different sample rates");
        var length = tracks.Max(t => t.Samples.Length);
        var mix = new float[length];
        var weight = 1f / tracks.Count;
        foreach (var (samples, _) in tracks)
            for (var i = 0; i < samples.Length; i++) mix[i] += samples[i] * weight;

        var peak = mix.Length == 0 ? 0 : mix.Max(MathF.Abs);
        var gain = normalize switch
        {
            Normalize.Always when peak > 0 => targetPeak / peak,
            Normalize.IfClipping when peak > 1 => targetPeak / peak,
            _ => 1.0,
        };
        if (gain != 1.0)
            for (var i = 0; i < mix.Length; i++) mix[i] = (float)(mix[i] * gain);

        var tmp = dest + ".tmp";
        var writer = new ChunkWriter(tmp, rate);
        writer.Put(mix);
        writer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        File.Move(tmp, dest, overwrite: true);
        return true;
    }
}
