using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Help > System status says what transcribes here, not what the app ships by default.
public sealed class TranscriptionCheckTests
{
    static ModelsStatus Status(TranscriptionEngine engine, bool present, string? unavailable = null) => new(engine == TranscriptionEngine.Light
        ? [new("light", present, 32_201_841, false), new("vad", true, 1, false), new("search", false, 9, false)]
        : [new("whisper", present, 828_000_000, false), new("vad", true, 1, false), new("search", false, 9, false)], engine, unavailable);

    static (CheckLevel, string, string) Check(ModelsStatus status, string? model = "small")
    {
        var c = ModelsAndDiagnostics.TranscriptionCheck(status, model);
        Assert.Equal("check.whisper", c.Key);
        return (c.Level, c.Detail, string.Join('|', c.Args));
    }

    [Fact]
    public void Whisper_is_named_with_the_model_in_use()
    {
        Assert.Equal((CheckLevel.Ok, "check.whisper.ok", "small"), Check(Status(TranscriptionEngine.Whisper, present: true)));
        Assert.Equal((CheckLevel.Ok, "check.whisper.ok", WhisperModels.DefaultId), Check(Status(TranscriptionEngine.Whisper, present: true), model: null));
        var (level, detail, args) = Check(Status(TranscriptionEngine.Whisper, present: false));
        Assert.Equal((CheckLevel.Warning, "check.whisper.download", "small|828 MB"), (level, detail, args));
    }

    [Fact]
    public void The_light_mode_is_said_when_it_is_what_transcribes()
    {
        Assert.Equal((CheckLevel.Ok, "check.whisper.light.ok", ""), Check(Status(TranscriptionEngine.Light, present: true)));
        Assert.Equal((CheckLevel.Warning, "check.whisper.light.download", "32 MB"), Check(Status(TranscriptionEngine.Light, present: false)));
    }

    [Fact]
    public void A_light_mode_that_cannot_run_is_warned_with_why() =>
        Assert.Equal((CheckLevel.Warning, "check.whisper.no_light", "small|tinyasr.dll is missing"),
            Check(Status(TranscriptionEngine.Whisper, present: true, "tinyasr.dll is missing")));
}
