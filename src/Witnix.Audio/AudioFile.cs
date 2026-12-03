using System.Buffers.Binary;
using NLayer;

namespace Witnix.Audio;

/// Reads recording audio as mono float samples: WAV (PCM 8/16/24/32-bit, float32, extensible)
/// and MP3, since MP3 output replaces the WAVs in a TalkTrack library and there is no WAV to
/// fall back to.
public static class AudioFile
{
    public const int SpeechRate = 16000;

    /// Mono at 16 kHz, what every model here takes.
    public static float[] ReadMono16k(string path)
    {
        var (samples, rate) = ReadMono(path);
        return rate == SpeechRate ? samples : Resampler.Resample(samples, rate, SpeechRate);
    }

    /// Mono at the file's own sample rate.
    public static (float[] Samples, int Rate) ReadMono(string path) =>
        Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? ReadMp3(path) : ReadWav(path);

    /// A WAV that may still be growing: reads up to the frame count in its last flushed header,
    /// or up to the end of the readable data when the header was not updated yet.
    public static (float[] Samples, int Rate) ReadWav(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[fs.Length];
        fs.ReadExactly(bytes);
        return ParseWav(bytes);
    }

    /// The frames of a (possibly growing) WAV from startFrame on, without reading what comes
    /// before: live transcription polls hour-long tracks every few seconds. Returns the frames
    /// and the total the file holds now.
    public static (float[] Samples, int Rate, long TotalFrames) ReadWavFrom(string path, long startFrame)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[(int)Math.Min(fs.Length, 4096)];
        fs.ReadExactly(head);
        var (format, channels, rate, bits, dataOffset) = Header(head);
        var blockAlign = channels * bits / 8;
        var total = (fs.Length - dataOffset) / blockAlign;
        if (startFrame >= total) return ([], rate, total);
        fs.Position = dataOffset + startFrame * blockAlign;
        var bytes = new byte[(total - startFrame) * blockAlign];
        fs.ReadExactly(bytes);
        return (Decode(bytes, format, channels, bits), rate, total);
    }

    internal static (int Format, int Channels, int Rate, int Bits, int DataOffset) Header(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12 || !b[..4].SequenceEqual("RIFF"u8) || !b.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("not a WAV file");
        int format = 0, channels = 0, rate = 0, bits = 0;
        var pos = 12;
        while (pos + 8 <= b.Length)
        {
            var id = b.Slice(pos, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(pos + 4, 4));
            var body = pos + 8;
            if (id.SequenceEqual("fmt "u8))
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 2, 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(body + 4, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 14, 2));
                if (format == 0xFFFE && size >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 24, 2));
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (channels == 0) throw new InvalidDataException("WAV data before fmt");
                return (format, channels, rate, bits, body);
            }
            if (size < 0) break;
            pos = body + size + (size & 1);
        }
        throw new InvalidDataException("WAV has no data chunk in its first 4 KB");
    }

    internal static (float[] Samples, int Rate) ParseWav(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12 || !b[..4].SequenceEqual("RIFF"u8) || !b.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("not a WAV file");
        int format = 0, channels = 0, rate = 0, bits = 0;
        var pos = 12;
        while (pos + 8 <= b.Length)
        {
            var id = b.Slice(pos, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(pos + 4, 4));
            var body = pos + 8;
            if (id.SequenceEqual("fmt "u8))
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 2, 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(body + 4, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 14, 2));
                if (format == 0xFFFE && size >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 24, 2)); // extensible: subformat GUID's first bytes
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (channels == 0) throw new InvalidDataException("WAV data before fmt");
                // a header not yet updated by the writer reads as 0 or past the end: take what is there
                var available = b.Length - body;
                var length = size <= 0 || size > available ? available : size;
                return (Decode(b.Slice(body, length), format, channels, bits), rate);
            }
            if (size < 0) break;
            pos = body + size + (size & 1);
        }
        throw new InvalidDataException("WAV has no data chunk");
    }

    static float[] Decode(ReadOnlySpan<byte> data, int format, int channels, int bits)
    {
        var mono = new float[data.Length / (bits / 8 * channels)];
        Decode(data, format, channels, bits, mono);
        return mono;
    }

    internal static void Decode(ReadOnlySpan<byte> data, int format, int channels, int bits, Span<float> mono)
    {
        var bytesPerSample = bits / 8;
        var frames = data.Length / (bytesPerSample * channels);
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var s = data.Slice((f * channels + c) * bytesPerSample, bytesPerSample);
                sum += (format, bits) switch
                {
                    (1, 16) => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                    (1, 24) => ((s[0] | (s[1] << 8) | ((sbyte)s[2] << 16))) / 8388608f,
                    (1, 32) => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                    (1, 8) => (s[0] - 128) / 128f,
                    (3, 32) => BinaryPrimitives.ReadSingleLittleEndian(s),
                    _ => throw new InvalidDataException($"unsupported WAV format {format}, {bits} bits"),
                };
            }
            mono[f] = sum / channels;
        }
    }

    /// The loudest sample in each of `bins` equal stretches of the audio, and its length in
    /// seconds: the waveform drawn under the player. Read in pieces, never whole.
    public static (float[] Peaks, double Duration) Peaks(string path, int bins)
    {
        using var reader = new AudioReader(path);
        var peaks = new float[bins];
        var frames = reader.Frames;
        if (frames == 0 || bins == 0) return (peaks, 0);
        var buffer = new float[65536];
        long at = 0;
        int n;
        while ((n = reader.Read(buffer)) > 0)
        {
            for (var i = 0; i < n; i++)
            {
                var bin = (int)Math.Min(bins - 1, (at + i) * bins / frames);
                var v = Math.Abs(buffer[i]);
                if (v > peaks[bin]) peaks[bin] = v;
            }
            at += n;
        }
        return (peaks, (double)frames / reader.Rate);
    }

    static (float[] Samples, int Rate) ReadMp3(string path)
    {
        using var mp3 = new MpegFile(path);
        var channels = mp3.Channels;
        var interleaved = new List<float>(capacity: (int)Math.Min(int.MaxValue, mp3.Length / sizeof(float)));
        var buffer = new float[16384 * channels];
        int read;
        while ((read = mp3.ReadSamples(buffer, 0, buffer.Length)) > 0)
            for (var i = 0; i < read; i++) interleaved.Add(buffer[i]);
        var frames = interleaved.Count / channels;
        var mono = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++) sum += interleaved[f * channels + c];
            mono[f] = sum / channels;
        }
        return (mono, mp3.SampleRate);
    }
}
