using System.Buffers.Binary;

namespace Witnix.Audio;

/// Interleaved PCM or float frames to mono float32 (the average of the channels), for a capture
/// stream that arrives in the device's own format.
public static class Downmix
{
    public static bool Supports(bool isFloat, int bitsPerSample, int channels) =>
        channels >= 1 && (isFloat ? bitsPerSample == 32 : bitsPerSample is 16 or 24 or 32);

    public static float[] ToMono(ReadOnlySpan<byte> data, bool isFloat, int bitsPerSample, int channels)
    {
        if (!Supports(isFloat, bitsPerSample, channels))
            throw new NotSupportedException($"{(isFloat ? "float" : "PCM")} {bitsPerSample}-bit, {channels} channels");
        var bytes = bitsPerSample / 8;
        var frames = data.Length / (bytes * channels);
        var mono = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++)
                sum += Sample(data.Slice((f * channels + c) * bytes, bytes), isFloat, bitsPerSample);
            mono[f] = sum / channels;
        }
        return mono;
    }

    static float Sample(ReadOnlySpan<byte> s, bool isFloat, int bits) => (isFloat, bits) switch
    {
        (true, _) => BinaryPrimitives.ReadSingleLittleEndian(s),
        (false, 16) => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
        (false, 24) => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
        _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
    };
}
