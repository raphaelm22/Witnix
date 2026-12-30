using Witnix.Worker;

namespace Witnix.Host.Tests;

/// The language checks of a live draft while nobody has said the recording's language.
public sealed class LiveLanguageTests
{
    const int Second = 16000;

    // one minute of audio per stretch, all speech, after 5 s of silence
    static (float[] Mix, List<(int Start, int End)> Regions) Speech(int seconds) =>
        (new float[(seconds + 15) * Second], seconds == 0 ? [] : [(5 * Second, (5 + seconds) * Second)]);

    static (string? Sure, int Checks, List<int> Heard) Check(int seconds, int done, params (string, float)[] answers)
    {
        var (mix, regions) = Speech(seconds);
        var heard = new List<int>();
        var told = InferenceEngine.CheckLanguage(mix, regions, done, speech =>
        {
            heard.Add(speech.Length / Second);
            return answers.Length >= heard.Count ? answers[heard.Count - 1] : ("pt", 0.3f);
        });
        return (told.Language, told.Checks, heard);
    }

    [Theory]
    [InlineData(4, 0, new int[0])]
    [InlineData(5, 1, new[] { 5 })]
    [InlineData(12, 2, new[] { 5, 10 })]
    [InlineData(59, 3, new[] { 5, 10, 20 })]
    [InlineData(600, 6, new[] { 5, 10, 20, 60, 120, 180 })]
    public void Unsure_it_is_checked_again_as_more_speech_is_heard(int seconds, int checks, int[] heard)
    {
        var told = Check(seconds, 0);

        Assert.Null(told.Sure);
        Assert.Equal(checks, told.Checks);
        Assert.Equal(heard, told.Heard);
    }

    [Fact]
    public void Checks_already_made_are_not_made_again_and_a_sure_one_ends_them()
    {
        var told = Check(200, 2, ("es", 0.6f));

        Assert.Equal(("es", 3), (told.Sure, told.Checks));
        Assert.Equal([20], told.Heard);
    }
}
