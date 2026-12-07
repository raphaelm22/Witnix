using NAudio.Wave;
using Witnix.Audio;

namespace Witnix.Platform.Windows;

/// A WASAPI capture format, as Downmix needs it.
static class RawSamples
{
    static bool IsFloat(WaveFormat f) => f.Encoding == WaveFormatEncoding.IeeeFloat
        || f is WaveFormatExtensible x && x.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT;

    static bool IsPcm(WaveFormat f) => f.Encoding == WaveFormatEncoding.Pcm
        || f is WaveFormatExtensible x && x.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_PCM;

    public static bool Supports(WaveFormat f) =>
        (IsFloat(f) || IsPcm(f)) && Downmix.Supports(IsFloat(f), f.BitsPerSample, f.Channels);

    public static float[] ToMono(ReadOnlySpan<byte> data, WaveFormat f) =>
        Downmix.ToMono(data, IsFloat(f), f.BitsPerSample, f.Channels);
}
