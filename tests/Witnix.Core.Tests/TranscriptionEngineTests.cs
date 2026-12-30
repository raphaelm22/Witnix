using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Core.Tests;

public class TranscriptionEngineTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-engine-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Theory]
    [InlineData(TranscriptionEngine.Auto, true, "pt", TranscriptionEngine.Whisper)]
    [InlineData(TranscriptionEngine.Auto, false, "pt", TranscriptionEngine.Light)]
    [InlineData(TranscriptionEngine.Auto, false, null, TranscriptionEngine.Light)]
    [InlineData(TranscriptionEngine.Auto, false, "fr", TranscriptionEngine.Light)]
    [InlineData(TranscriptionEngine.Auto, false, "ja", TranscriptionEngine.Whisper)]
    [InlineData(TranscriptionEngine.Light, true, "de", TranscriptionEngine.Light)]
    [InlineData(TranscriptionEngine.Light, false, "ru", TranscriptionEngine.Whisper)]
    [InlineData(TranscriptionEngine.Whisper, false, "pt", TranscriptionEngine.Whisper)]
    public void The_engine_follows_the_choice_the_computer_and_the_language(
        TranscriptionEngine choice, bool hasGpu, string? language, TranscriptionEngine expected) =>
        Assert.Equal(expected, LightEngine.Resolve(choice, hasGpu, language));

    [Fact]
    public void A_new_install_starts_on_automatic() =>
        Assert.Equal(TranscriptionEngine.Auto, AppSettings.Load(Path.Combine(dir, "settings.json")).Transcription.Engine);

    [Fact]
    public void Settings_from_before_the_choice_keep_Whisper()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, """{"transcription": {"model": "small", "device": "cpu"}}""");

        var s = AppSettings.Load(path).Transcription;

        Assert.Equal((TranscriptionEngine.Whisper, "small", ComputeDevice.Cpu), (s.Engine, s.Model, s.Device));
    }

    [Fact]
    public void The_engine_is_written_in_snake_case()
    {
        var path = Path.Combine(dir, "settings.json");
        var s = new AppSettings();
        s.Transcription.Engine = TranscriptionEngine.Light;
        s.Save(path);

        Assert.Contains("\"light\"", File.ReadAllText(path));
        Assert.Equal(TranscriptionEngine.Light, AppSettings.Load(path).Transcription.Engine);
    }

    [Fact]
    public void A_recording_without_the_mark_was_transcribed_by_Whisper()
    {
        var rec = new RecordingFolder(dir);
        var metadata = RecordingMetadata.Start(rec, DateTime.Now);
        Assert.Equal(TranscriptionEngine.Whisper, metadata.TranscribedWith);
        Assert.False(metadata.BestQuality);

        metadata.TranscribedWith = TranscriptionEngine.Light;
        metadata.BestQuality = true;
        Assert.Equal(("light", TranscriptionEngine.Light), ((string)metadata.Node["transcribed_with"]!, metadata.TranscribedWith));
        Assert.True(metadata.BestQuality);

        metadata.BestQuality = false;
        Assert.False(metadata.Node.ContainsKey("best_quality"));
    }
}
