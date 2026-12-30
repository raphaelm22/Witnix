using System.Buffers.Binary;

namespace Witnix.Audio;

/// The Python app's mix_wav_files: tracks summed with equal weight (index-aligned; the start
/// alignment already happened at capture), then peak-normalized. A lone track is copied as is.
/// Streamed in two passes (the peak, then the file): the memory taken does not grow with the
/// length of the meeting.
public static class WavMixer
{
    public enum Normalize { Always, IfClipping }

    /// Set by tests, to fail a mix with its file half written (given the file's path).
    internal static Action<string>? Writing { get; set; }

    const int BlockFrames = 1 << 16;

    /// Mixes 16-bit mono WAVs of the same rate into dest. Returns false when no input exists.
    /// Dest is replaced only by a complete file.
    public static bool Mix(IReadOnlyList<string> inputs, string dest, Normalize normalize, double targetPeak = 0.95)
    {
        var present = inputs.Where(File.Exists).ToList();
        if (present.Count == 0) return false;
        var tmp = dest + ".tmp";
        try
        {
            if (present.Count == 1) File.Copy(present[0], tmp, overwrite: true);
            else Sum(present, tmp, normalize, targetPeak);
            File.Move(tmp, dest, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return true;
    }

    static void Sum(List<string> inputs, string tmp, Normalize normalize, double targetPeak)
    {
        var tracks = new List<Track>(inputs.Count);
        try
        {
            foreach (var input in inputs) tracks.Add(new Track(input));
            var rate = tracks[0].Rate;
            if (tracks.Any(t => t.Rate != rate)) throw new InvalidDataException("tracks have different sample rates");
            var length = tracks.Max(t => t.Frames);
            var mix = new float[BlockFrames];

            float peak = 0;
            for (long at = 0; at < length; at += BlockFrames)
                foreach (var x in Block(tracks, at, length, mix))
                    if (MathF.Abs(x) > peak) peak = MathF.Abs(x);
            var gain = normalize switch
            {
                Normalize.Always when peak > 0 => targetPeak / peak,
                Normalize.IfClipping when peak > 1 => targetPeak / peak,
                _ => 1.0,
            };

            using var output = new FileStream(tmp, FileMode.Create, FileAccess.Write);
            output.Write(WavJoiner.Header(length, rate));
            Writing?.Invoke(tmp);
            var bytes = new byte[BlockFrames * 2];
            for (long at = 0; at < length; at += BlockFrames)
            {
                var block = Block(tracks, at, length, mix);
                for (var i = 0; i < block.Length; i++)
                {
                    var v = gain != 1.0 ? (float)(block[i] * gain) : block[i];
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767f));
                }
                output.Write(bytes, 0, block.Length * 2);
            }
            output.Flush(flushToDisk: true);
        }
        finally
        {
            foreach (var t in tracks) t.Dispose();
        }
    }

    /// The tracks summed from frame `at` on; a shorter track is silence past its end.
    static Span<float> Block(List<Track> tracks, long at, long length, float[] mix)
    {
        var block = mix.AsSpan(0, (int)Math.Min(BlockFrames, length - at));
        block.Clear();
        var weight = 1f / tracks.Count;
        foreach (var t in tracks)
        {
            var samples = t.Read(at, block.Length);
            for (var i = 0; i < samples.Length; i++) block[i] += samples[i] * weight;
        }
        return block;
    }

    /// One input, read a block at a time. Its length is what AudioFile.ReadWav takes: the
    /// header's, or what is in the file when the header says nothing or more than that.
    sealed class Track : IDisposable
    {
        readonly FileStream file;
        readonly int format, channels, bits, dataOffset;
        byte[] bytes = [];
        float[] mono = [];

        public int Rate { get; }
        public long Frames { get; }

        public Track(string path)
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                var head = new byte[(int)Math.Min(file.Length, 4096)];
                file.ReadExactly(head);
                (format, channels, Rate, bits, dataOffset) = AudioFile.Header(head);
                var size = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(dataOffset - 4));
                var available = file.Length - dataOffset;
                Frames = (size <= 0 || size > available ? available : size) / (bits / 8 * channels);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        public ReadOnlySpan<float> Read(long at, int count)
        {
            var n = (int)Math.Clamp(Frames - at, 0, count);
            if (n == 0) return [];
            var blockAlign = bits / 8 * channels;
            if (bytes.Length < n * blockAlign) bytes = new byte[n * blockAlign];
            if (mono.Length < n) mono = new float[n];
            file.Position = dataOffset + at * blockAlign;
            file.ReadExactly(bytes, 0, n * blockAlign);
            AudioFile.Decode(bytes.AsSpan(0, n * blockAlign), format, channels, bits, mono);
            return mono.AsSpan(0, n);
        }

        public void Dispose() => file.Dispose();
    }
}
