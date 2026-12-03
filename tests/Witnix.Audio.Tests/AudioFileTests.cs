using System.Buffers.Binary;

namespace Witnix.Audio.Tests;

public class AudioFileTests
{
    static byte[] Wav(int rate, int channels, int bits, int format, byte[] data, int? declaredDataSize = null)
    {
        var b = new byte[44 + data.Length];
        "RIFF"u8.CopyTo(b);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), 36 + data.Length);
        "WAVEfmt "u8.CopyTo(b.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(20), (short)format);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(22), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(28), rate * channels * bits / 8);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(32), (short)(channels * bits / 8));
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(34), (short)bits);
        "data"u8.CopyTo(b.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(40), declaredDataSize ?? data.Length);
        data.CopyTo(b, 44);
        return b;
    }

    [Fact]
    public void Pcm16_stereo_is_mixed_to_mono()
    {
        var data = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(data, 16384);   // L = 0.5
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(2), 0); // R = 0
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(4), -32768);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(6), -32768);
        var (samples, rate) = AudioFile.ParseWav(Wav(48000, 2, 16, 1, data));
        Assert.Equal(48000, rate);
        Assert.Equal([0.25f, -1f], samples);
    }

    [Fact]
    public void Float32_and_pcm24_are_read()
    {
        var f = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(f, -0.75f);
        Assert.Equal([-0.75f], AudioFile.ParseWav(Wav(16000, 1, 32, 3, f)).Samples);

        byte[] p24 = [0x00, 0x00, 0x40]; // 0x400000 = 0.5
        Assert.Equal([0.5f], AudioFile.ParseWav(Wav(16000, 1, 24, 1, p24)).Samples);
    }

    [Fact]
    public void A_wav_still_being_written_reads_what_is_there()
    {
        // the writer has not updated the header yet: declared size 0, data present
        var data = new byte[6];
        BinaryPrimitives.WriteInt16LittleEndian(data, 16384);
        var (samples, _) = AudioFile.ParseWav(Wav(16000, 1, 16, 1, data, declaredDataSize: 0));
        Assert.Equal(3, samples.Length);
        Assert.Equal(0.5f, samples[0]);
    }

    [Fact]
    public void Resampling_keeps_a_tone_and_its_duration()
    {
        const int from = 48000, to = 16000;
        var tone = Enumerable.Range(0, from).Select(i => (float)Math.Sin(2 * Math.PI * 440 * i / from)).ToArray();
        var output = Resampler.Resample(tone, from, to);
        Assert.Equal(to, output.Length);
        // compare away from the edges with the ideal 440 Hz tone at 16 kHz
        for (var i = 1000; i < to - 1000; i += 97)
            Assert.Equal(Math.Sin(2 * Math.PI * 440 * i / to), output[i], 2);
    }

    [Fact]
    public void Downsampling_removes_what_the_new_rate_cannot_carry()
    {
        const int from = 48000, to = 16000;
        // 12 kHz is above the 8 kHz Nyquist of 16 kHz: it must not alias back in
        var tone = Enumerable.Range(0, from).Select(i => (float)Math.Sin(2 * Math.PI * 12000 * i / from)).ToArray();
        var output = Resampler.Resample(tone, from, to);
        var rms = Math.Sqrt(output.Skip(1000).Take(to - 2000).Average(x => x * (double)x));
        Assert.True(rms < 0.01, $"aliased energy {rms}");
    }

    [Fact]
    public void Not_a_wav_is_refused() =>
        Assert.Throws<InvalidDataException>(() => AudioFile.ParseWav("hello world, not audio"u8));
}
