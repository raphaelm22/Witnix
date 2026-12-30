using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Inference.Tiny;
using Witnix.Worker;

namespace Witnix.Host.Tests;

/// When a job that was to be done by the light engine is Whisper's after all.
public sealed class LightSwitchTests
{
    static TranscriptionResult Text(TranscriptionEngine engine, string? failed = null) => new([], 60, "CPU", 1, engine, "pt", failed);

    static async Task<(TranscriptionResult Result, List<bool> Whisper)> Run(TranscriptionEngine due, Func<TranscriptionResult?> light,
        string? unavailable = null)
    {
        var asked = new List<bool>();
        var result = await InferenceEngine.LightThenWhisperAsync(due, unavailable, light, (switched, failed) =>
        {
            asked.Add(switched);
            return Task.FromResult(Text(TranscriptionEngine.Whisper, failed));
        }, _ => { });
        return (result, asked);
    }

    [Fact]
    public async Task A_light_engine_that_fails_is_followed_by_Whisper_which_says_why()
    {
        var (result, whisper) = await Run(TranscriptionEngine.Light, () => throw new TinyAsrException("blocked"));

        Assert.Equal((TranscriptionEngine.Whisper, "blocked"), (result.Engine, result.LightFailed));
        Assert.True(Assert.Single(whisper)); // its model is still to be downloaded
    }

    [Fact]
    public async Task A_language_nobody_is_sure_of_is_followed_by_Whisper()
    {
        var (result, whisper) = await Run(TranscriptionEngine.Light, () => null);

        Assert.Equal((TranscriptionEngine.Whisper, null), (result.Engine, result.LightFailed));
        Assert.True(Assert.Single(whisper));
    }

    [Fact]
    public async Task A_light_engine_that_works_leaves_Whisper_alone()
    {
        var (result, whisper) = await Run(TranscriptionEngine.Light, () => Text(TranscriptionEngine.Light));

        Assert.Equal(TranscriptionEngine.Light, result.Engine);
        Assert.Empty(whisper);
    }

    [Theory]
    [InlineData(null, false)] // the Host downloaded for Whisper already
    [InlineData("blocked", true)]
    public async Task Whisper_due_from_the_start_never_tries_the_light_engine(string? unavailable, bool switched)
    {
        var (_, whisper) = await Run(TranscriptionEngine.Whisper, () => throw new InvalidOperationException(), unavailable);

        Assert.Equal(switched, Assert.Single(whisper));
    }
}
