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

    [Theory]
    // the light engine where there is a GPU; the best quality where there is none
    [InlineData(TranscriptionEngine.Light, true, "pt", "large-v3-turbo", QualityWarning.LightWithGpu)]
    [InlineData(TranscriptionEngine.Light, false, "pt", "large-v3-turbo", QualityWarning.None)]
    [InlineData(TranscriptionEngine.Whisper, false, "en", "large-v3-turbo", QualityWarning.WhisperWithoutGpu)]
    [InlineData(TranscriptionEngine.Whisper, true, "pt", "large-v3-turbo", QualityWarning.None)]
    [InlineData(TranscriptionEngine.Whisper, false, null, "medium", QualityWarning.WhisperWithoutGpu)]
    // a small multilingual model in Portuguese: the light engine beats it without a GPU, the default model with one
    [InlineData(TranscriptionEngine.Whisper, true, "pt", "tiny", QualityWarning.SmallModelWithGpu)]
    [InlineData(TranscriptionEngine.Whisper, true, "pt", "base", QualityWarning.SmallModelWithGpu)]
    [InlineData(TranscriptionEngine.Whisper, false, "pt", "small", QualityWarning.SmallModelInPortuguese)]
    [InlineData(TranscriptionEngine.Whisper, true, "en", "small", QualityWarning.None)]
    [InlineData(TranscriptionEngine.Whisper, true, null, "small", QualityWarning.None)]
    // Automatic is the recommendation itself, but it runs the model chosen
    [InlineData(TranscriptionEngine.Auto, true, "pt", "small", QualityWarning.SmallModelWithGpu)]
    [InlineData(TranscriptionEngine.Auto, true, "pt", "medium", QualityWarning.None)]
    [InlineData(TranscriptionEngine.Auto, false, "pt", "small", QualityWarning.None)]
    // a language the light engine does not speak is Whisper's whatever was chosen
    [InlineData(TranscriptionEngine.Light, true, "ja", "large-v3-turbo", QualityWarning.None)]
    public void A_choice_off_the_recommendation_is_warned_about(
        TranscriptionEngine choice, bool hasGpu, string? language, string model, QualityWarning expected) =>
        Assert.Equal(expected, LightEngine.Warning(choice, hasGpu, language, model));

    [Theory]
    [InlineData("pt", 32_201_841)]
    [InlineData("en", 32_201_841)]
    [InlineData("fr", 32_274_593)]
    [InlineData("de", 32_274_593)]
    [InlineData(null, 68_354_430)]
    public void The_light_download_is_the_language_pack_or_both_with_the_detector(string? language, long bytes) =>
        Assert.Equal(bytes, LightEngine.DownloadBytes(language));
}

public sealed class BestQualityModelTests
{
    [Theory]
    [InlineData("tiny", "large-v3-turbo")]
    [InlineData("tiny.en", "large-v3-turbo")]
    [InlineData("base", "large-v3-turbo")]
    [InlineData("base.en", "large-v3-turbo")]
    [InlineData("small", "large-v3-turbo")]
    [InlineData("small.en", "large-v3-turbo")]
    [InlineData("medium", "medium")]
    [InlineData("medium.en", "medium.en")]
    [InlineData("large-v3", "large-v3")]
    [InlineData(null, "large-v3-turbo")]
    public void The_best_quality_never_uses_a_small_model(string? configured, string used) =>
        Assert.Equal(used, WhisperModels.ForBestQuality(configured));
}

public sealed class UsableGpuTests
{
    [Theory]
    [InlineData(ComputeDevice.Auto, "rtx", "arc", "rtx")]
    [InlineData(ComputeDevice.Auto, null, "arc", "arc")]
    [InlineData(ComputeDevice.Nvidia, "rtx", "arc", "rtx")]
    [InlineData(ComputeDevice.Nvidia, null, "arc", "arc")] // not there: as Automatic
    [InlineData(ComputeDevice.Gpu, "rtx", "arc", "arc")]
    [InlineData(ComputeDevice.Gpu, "rtx", null, null)] // Whisper would run on the CPU
    [InlineData(ComputeDevice.Cpu, "rtx", "arc", null)]
    [InlineData(ComputeDevice.Auto, null, null, null)]
    public void A_GPU_counts_only_when_the_device_chosen_would_use_it(ComputeDevice device, string? nvidia, string? intel, string? used) =>
        Assert.Equal(used, new Gpus(nvidia, intel).For(device));

    [Theory]
    [InlineData(ComputeDevice.Gpu, "m3")]
    [InlineData(ComputeDevice.Nvidia, "m3")]
    [InlineData(ComputeDevice.Cpu, null)]
    public void The_Mac_has_one_GPU_whatever_the_settings_brought(ComputeDevice device, string? used) =>
        Assert.Equal(used, new Gpus(null, null, "m3").For(device));
}
