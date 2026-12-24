using System.Buffers.Binary;

namespace Witnix.Audio.Tests;

/// The mix is made in blocks, and is byte for byte what mixing the whole tracks in memory made.
public sealed class WavMixerTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-mix-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    /// A 16-bit mono WAV of noise at most `level` loud; `declared` is what its header says it
    /// holds, when a crash left it behind what is there.
    string Track(string name, int frames, double level, int seed = 1, int rate = 16000, int? declared = null)
    {
        var bytes = new byte[44 + frames * 2];
        var data = (declared ?? frames) * 2;
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 36 + data);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), data);
        var random = new Random(seed);
        var max = (int)(level * 32767);
        for (var i = 0; i < frames; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + i * 2), (short)random.Next(-max, max + 1));
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// The mixer as it was: everything read, summed, scaled and written from memory.
    static async Task WholeInMemory(IReadOnlyList<string> inputs, string dest, WavMixer.Normalize normalize)
    {
        var tracks = inputs.Select(AudioFile.ReadWav).ToList();
        var mix = new float[tracks.Max(t => t.Samples.Length)];
        var weight = 1f / tracks.Count;
        foreach (var (samples, _) in tracks)
            for (var i = 0; i < samples.Length; i++) mix[i] += samples[i] * weight;
        var peak = mix.Length == 0 ? 0 : mix.Max(MathF.Abs);
        var gain = normalize switch
        {
            WavMixer.Normalize.Always when peak > 0 => 0.95 / peak,
            WavMixer.Normalize.IfClipping when peak > 1 => 0.95 / peak,
            _ => 1.0,
        };
        if (gain != 1.0)
            for (var i = 0; i < mix.Length; i++) mix[i] = (float)(mix[i] * gain);
        await using var writer = new ChunkWriter(dest, tracks[0].Rate);
        writer.Put(mix);
    }

    [Theory]
    [InlineData(2, 0.3, WavMixer.Normalize.Always)]
    [InlineData(2, 0.3, WavMixer.Normalize.IfClipping)]
    [InlineData(2, 1.0, WavMixer.Normalize.Always)]
    [InlineData(3, 0.6, WavMixer.Normalize.Always)]
    [InlineData(3, 0.6, WavMixer.Normalize.IfClipping)]
    public async Task The_mix_is_what_it_was(int count, double level, WavMixer.Normalize normalize)
    {
        // different lengths, over several blocks, one with a header behind its data
        var inputs = Enumerable.Range(0, count)
            .Select(i => Track($"{i}.wav", 200_000 - i * 70_001, level, i + 1, declared: i == 1 ? 90_000 : null))
            .ToList();
        var was = Path.Combine(dir, "was.wav");
        await WholeInMemory(inputs, was, normalize);

        var now = Path.Combine(dir, "now.wav");
        Assert.True(WavMixer.Mix(inputs, now, normalize));

        Assert.Equal(File.ReadAllBytes(was), File.ReadAllBytes(now));
    }

    [Fact]
    public async Task A_lone_track_is_copied_and_silence_stays_silence()
    {
        var alone = Track("a.wav", 1000, 0.5);
        var dest = Path.Combine(dir, "out.wav");
        WavMixer.Mix([alone], dest, WavMixer.Normalize.Always);
        Assert.Equal(File.ReadAllBytes(alone), File.ReadAllBytes(dest));

        var silent = new[] { Track("s1.wav", 1000, 0), Track("s2.wav", 500, 0) };
        var was = Path.Combine(dir, "was.wav");
        await WholeInMemory(silent, was, WavMixer.Normalize.Always);
        WavMixer.Mix(silent, dest, WavMixer.Normalize.Always);
        Assert.Equal(File.ReadAllBytes(was), File.ReadAllBytes(dest));

        WavMixer.Mix([Track("e1.wav", 0, 0), Track("e2.wav", 0, 0)], dest, WavMixer.Normalize.Always);
        Assert.Equal(44, new FileInfo(dest).Length);
    }

    [Fact]
    public void A_mix_that_fails_leaves_the_destination_as_it_was()
    {
        var dest = Path.Combine(dir, "out.wav");
        File.WriteAllText(dest, "before");
        Assert.Throws<InvalidDataException>(() =>
            WavMixer.Mix([Track("a.wav", 10, 0.5), Track("b.wav", 10, 0.5, rate: 48000)], dest, WavMixer.Normalize.Always));
        Assert.Equal("before", File.ReadAllText(dest));

        // the second pass cannot be written: a folder is where the .tmp would go
        Directory.CreateDirectory(dest + ".tmp");
        Assert.ThrowsAny<Exception>(() =>
            WavMixer.Mix([Track("a.wav", 10, 0.5), Track("c.wav", 10, 0.5)], dest, WavMixer.Normalize.Always));
        Assert.Equal("before", File.ReadAllText(dest));
    }

    [Fact]
    public void A_second_pass_that_fails_removes_its_file_and_keeps_the_destination()
    {
        var dest = Path.Combine(dir, "out.wav");
        File.WriteAllText(dest, "before");
        var inputs = new[] { Track("a.wav", 10, 0.5), Track("b.wav", 10, 0.5) };
        var begun = false;
        WavMixer.Writing = tmp =>
        {
            if (tmp != dest + ".tmp") return; // another test's mix
            begun = File.Exists(tmp);
            throw new IOException("disk full");
        };
        try
        {
            Assert.Throws<IOException>(() => WavMixer.Mix(inputs, dest, WavMixer.Normalize.Always));
        }
        finally
        {
            WavMixer.Writing = null;
        }

        Assert.True(begun);
        Assert.False(File.Exists(dest + ".tmp"));
        Assert.Equal("before", File.ReadAllText(dest));
    }

    [Fact]
    public void An_hour_is_mixed_without_holding_it()
    {
        var inputs = new[] { Track("a.wav", 16000 * 3600, 0.3), Track("b.wav", 16000 * 3600, 0.3, 2) };
        var before = GC.GetAllocatedBytesForCurrentThread();
        WavMixer.Mix(inputs, Path.Combine(dir, "out.wav"), WavMixer.Normalize.Always);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 5_000_000);
    }
}
