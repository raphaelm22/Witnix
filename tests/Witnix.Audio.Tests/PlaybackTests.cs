using System.Buffers.Binary;

namespace Witnix.Audio.Tests;

public class PlaybackTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-audio-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    string WriteWav(float[] samples, int rate)
    {
        var path = Path.Combine(dir, "a.wav");
        var b = new byte[44 + samples.Length * 2];
        "RIFF"u8.CopyTo(b);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), 36 + samples.Length * 2);
        "WAVEfmt "u8.CopyTo(b.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(28), rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(34), 16);
        "data"u8.CopyTo(b.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(40), samples.Length * 2);
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(44 + i * 2), (short)Math.Round(samples[i] * 32767));
        File.WriteAllBytes(path, b);
        return path;
    }

    static float[] Tone(double hz, double seconds, int rate) =>
        Enumerable.Range(0, (int)(seconds * rate)).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();

    static float[] Stretch(float[] input, double speed, int rate)
    {
        var ts = new TimeStretch(rate) { Speed = speed };
        var output = new List<float>();
        var buffer = new float[4096];
        for (var at = 0; at < input.Length; at += 1000)
        {
            var n = ts.Process(input.AsSpan(at, Math.Min(1000, input.Length - at)), buffer);
            output.AddRange(buffer.Take(n));
            while ((n = ts.Process([], buffer)) > 0) output.AddRange(buffer.Take(n));
        }
        int m;
        while ((m = ts.Flush(buffer)) > 0) output.AddRange(buffer.Take(m));
        return output.ToArray();
    }

    // zero crossings per second / 2 = the tone's frequency
    static double Frequency(ReadOnlySpan<float> s, int rate)
    {
        var crossings = 0;
        for (var i = 1; i < s.Length; i++)
            if ((s[i - 1] < 0) != (s[i] < 0)) crossings++;
        return crossings / 2.0 / ((double)s.Length / rate);
    }

    [Fact]
    public void At_normal_speed_the_audio_comes_out_unchanged()
    {
        var input = Tone(220, 1, 16000).Select((v, i) => v + 0.2f * MathF.Sin(i * 0.013f)).ToArray();
        var output = Stretch(input, 1, 16000);
        // the first half frame fades in; from there on it is the input itself
        for (var i = 240; i < input.Length - 1000; i++) Assert.Equal(input[i], output[i], 1e-4f);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(0.75)]
    public void Faster_is_shorter_with_the_same_pitch(double speed)
    {
        var input = Tone(300, 4, 16000);
        var output = Stretch(input, speed, 16000);
        Assert.InRange(output.Length, input.Length / speed - 1600, input.Length / speed + 1600);
        Assert.InRange(Frequency(output.AsSpan(2000, 16000), 16000), 290, 310);
    }

    [Fact]
    public void The_reader_seeks_and_reads_what_parsing_the_whole_file_gives()
    {
        var input = Tone(440, 2, 16000);
        var path = WriteWav(input, 16000);
        var (all, _) = AudioFile.ReadMono(path);
        using var reader = new AudioReader(path);
        Assert.Equal(16000, reader.Rate);
        Assert.Equal(input.Length, reader.Frames);
        Assert.Equal(2.0, reader.Duration, 3);
        reader.Position = 12345;
        var part = new float[500];
        Assert.Equal(500, reader.Read(part));
        Assert.Equal(all.AsSpan(12345, 500).ToArray(), part);
        reader.Position = input.Length - 10;
        Assert.Equal(10, reader.Read(part));
        Assert.Equal(0, reader.Read(part));
    }

    [Fact]
    public void Peaks_follow_the_loudness_in_order()
    {
        // one quiet second, then one loud second
        var input = Tone(440, 2, 8000).Select((v, i) => i < 8000 ? v * 0.1f : v).ToArray();
        var (peaks, duration) = AudioFile.Peaks(WriteWav(input, 8000), 10);
        Assert.Equal(2.0, duration, 3);
        Assert.All(peaks.Take(5), p => Assert.InRange(p, 0.04f, 0.06f));
        Assert.All(peaks.Skip(5), p => Assert.InRange(p, 0.45f, 0.55f));
    }
}
