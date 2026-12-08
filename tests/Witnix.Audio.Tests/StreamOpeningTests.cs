using System.Runtime.InteropServices;
using Witnix.Audio;
using Xunit;

namespace Witnix.Audio.Tests;

public class StreamOpeningTests
{
    const int InvalidArgument = unchecked((int)0x80070057), FormatNotSupported = unchecked((int)0x88890008);

    static StreamAttempt<string> Opens(string format) => new(format, () => format);
    static StreamAttempt<string> Fails(int hresult) => new("x", () => throw new COMException("refused", hresult));

    [Fact]
    public void Mono_float_is_enough_when_it_opens() =>
        Assert.Equal("mono", StreamOpening.Open("mic", Opens("mono"), () => throw new InvalidOperationException("not asked")));

    [Fact]
    public void The_devices_own_format_is_tried_when_mono_float_is_refused() =>
        Assert.Equal("mix", StreamOpening.Open("mic", Fails(InvalidArgument), () => Opens("mix")));

    [Fact]
    public void Invalid_argument_in_both_formats_is_a_refusal()
    {
        var e = Assert.Throws<AudioRefusedException>(() => StreamOpening.Open("mic", Fails(InvalidArgument), () => Fails(InvalidArgument)));
        Assert.Equal(InvalidArgument, e.GetBaseException().HResult);
    }

    [Theory]
    [InlineData(InvalidArgument, FormatNotSupported)]
    [InlineData(FormatNotSupported, InvalidArgument)]
    public void Other_errors_stay_as_they_are(int first, int second)
    {
        var e = Assert.Throws<COMException>(() => StreamOpening.Open("mic", Fails(first), () => Fails(second)));
        Assert.Equal(second, e.HResult);
    }

    [Fact]
    public void Without_a_usable_own_format_nothing_is_concluded()
    {
        var e = Assert.Throws<COMException>(() => StreamOpening.Open("mic", Fails(InvalidArgument), () => null));
        Assert.Equal(InvalidArgument, e.HResult);
    }
}
