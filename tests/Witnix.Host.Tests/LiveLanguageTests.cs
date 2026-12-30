using Witnix.Worker;

namespace Witnix.Host.Tests;

/// What a live step of the light engine does while nobody has said the recording's language.
public sealed class LiveLanguageTests
{
    const int Second = 16000;

    // stretches of one minute of speech, the last one of `lastSeconds`, after 5 s of silence
    static (float[] Mix, List<(int Start, int End)> Regions) Speech(int stretches, int lastSeconds = 60)
    {
        var regions = new List<(int, int)>();
        var at = 5 * Second;
        for (var i = 0; i < stretches; i++)
        {
            var length = (i == stretches - 1 ? lastSeconds : 60) * Second;
            regions.Add((at, at + length));
            at += length;
        }
        return (new float[at + 10 * Second], regions);
    }

    [Theory]
    [InlineData(1, 60, false)]
    [InlineData(2, 60, false)]
    [InlineData(3, 5, false)] // the third one is only starting
    [InlineData(3, 60, true)]
    [InlineData(4, 5, true)]
    public void Unsure_after_the_three_stretches_were_heard_is_for_Whisper(int stretches, int lastSeconds, bool unsure)
    {
        var (mix, regions) = Speech(stretches, lastSeconds);

        var told = InferenceEngine.TellLive(mix, regions, _ => ("pt", 0.3f));

        Assert.Equal((null, unsure, 5 * Second), told);
    }

    [Fact]
    public void A_stretch_that_is_sure_tells_the_language()
    {
        var (mix, regions) = Speech(1);

        Assert.Equal(("es", false, 5 * Second), InferenceEngine.TellLive(mix, regions, _ => ("es", 0.9f)));
    }

    [Fact]
    public void Audio_without_speech_is_consumed_and_not_scanned_again()
    {
        var mix = new float[40 * Second];

        var told = InferenceEngine.TellLive(mix, [], _ => throw new InvalidOperationException("nothing to hear"));

        Assert.Equal((null, false, 37 * Second), told);
    }
}
