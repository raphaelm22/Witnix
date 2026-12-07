using Witnix.Audio;
using Xunit;

namespace Witnix.Audio.Tests;

public class DownmixTests
{
    [Fact]
    public void Stereo_float_becomes_the_average_of_the_channels()
    {
        var frames = new float[] { 0.5f, -0.5f, 1f, 0f, -1f, -0.5f };
        var mono = Downmix.ToMono(System.Runtime.InteropServices.MemoryMarshal.AsBytes(frames.AsSpan()), true, 32, 2);
        Assert.Equal([0f, 0.5f, -0.75f], mono);
    }

    [Fact]
    public void Pcm16_is_scaled_to_minus_one_one()
    {
        var frames = new short[] { short.MinValue, 16384, 0 };
        var mono = Downmix.ToMono(System.Runtime.InteropServices.MemoryMarshal.AsBytes(frames.AsSpan()), false, 16, 1);
        Assert.Equal([-1f, 0.5f, 0f], mono);
    }

    [Fact]
    public void Pcm24_keeps_the_sign()
    {
        byte[] data = [0x00, 0x00, 0x80, 0x00, 0x00, 0x40, 0xFF, 0xFF, 0xFF];
        var mono = Downmix.ToMono(data, false, 24, 1);
        Assert.Equal(-1f, mono[0]);
        Assert.Equal(0.5f, mono[1]);
        Assert.True(mono[2] < 0 && mono[2] > -1e-6f);
    }

    [Fact]
    public void Unsupported_formats_are_reported()
    {
        Assert.False(Downmix.Supports(false, 8, 2));
        Assert.False(Downmix.Supports(true, 64, 2));
        Assert.True(Downmix.Supports(true, 32, 6));
    }
}
