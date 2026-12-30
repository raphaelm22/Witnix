using Witnix.Core.Settings;

namespace Witnix.Core.Tests;

/// Which engine writes the text while a meeting is recorded, and whether it stays after Stop.
public sealed class LiveDraftTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-live-draft-").FullName;

    public void Dispose() => Directory.Delete(home, true);

    [Theory]
    [InlineData(TranscriptionEngine.Whisper, LiveEngine.Light, TranscriptionEngine.Light, false)]
    [InlineData(TranscriptionEngine.Whisper, LiveEngine.Whisper, TranscriptionEngine.Whisper, true)]
    [InlineData(TranscriptionEngine.Light, LiveEngine.Light, TranscriptionEngine.Light, true)]
    [InlineData(TranscriptionEngine.Light, LiveEngine.Whisper, TranscriptionEngine.Light, true)]
    public void The_final_engine_and_the_live_choice_say_who_writes_live_and_what_stays(TranscriptionEngine final, LiveEngine choice,
        TranscriptionEngine writes, bool stays)
    {
        Assert.Equal(writes, LiveDraft.Writes(choice, final, mac: false));
        Assert.Equal(stays, LiveDraft.Keeps(writes, final));
    }

    [Theory]
    [InlineData(LiveEngine.Light)]
    [InlineData(LiveEngine.Whisper)]
    public void A_Mac_writes_live_with_Whisper(LiveEngine choice) =>
        Assert.Equal(TranscriptionEngine.Whisper, LiveDraft.Writes(choice, TranscriptionEngine.Auto, mac: true));

    [Fact]
    public void Settings_from_before_keep_Whisper_live_and_a_new_install_starts_on_the_draft()
    {
        var path = Path.Combine(home, "settings.json");
        Assert.Equal(LiveEngine.Light, AppSettings.Load(path).Transcription.LiveEngine);

        File.WriteAllText(path, """{"transcription": {"model": "small"}}""");
        Assert.Equal(LiveEngine.Whisper, AppSettings.Load(path).Transcription.LiveEngine);

        var chosen = AppSettings.Load(path);
        chosen.Transcription.LiveEngine = LiveEngine.Light;
        chosen.Save(path);
        Assert.Contains("\"live_engine\": \"light\"", File.ReadAllText(path));
        Assert.Equal(LiveEngine.Light, chosen.Clone().Transcription.LiveEngine);
    }

    [Theory]
    [InlineData(new[] { "es", "pt" }, "en-US", "es")]
    [InlineData(new[] { "", "ja", "fr" }, "en-US", "fr")]
    [InlineData(new string[0], "pt-BR", "pt")]
    [InlineData(new[] { "ja" }, "zh-CN", "en")]
    public void Detecting_starts_from_the_newest_text_else_the_app_language(string[] newestFirst, string app, string expected) =>
        Assert.Equal(expected, LightEngine.FirstGuess(newestFirst, app));
}
