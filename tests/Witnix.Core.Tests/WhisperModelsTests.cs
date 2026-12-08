using Witnix.Core.Settings;

namespace Witnix.Core.Tests;

public class WhisperModelsTests
{
    [Fact]
    public void The_default_is_the_model_the_app_shipped_with()
    {
        var m = WhisperModels.Get(null);
        Assert.Equal("large-v3-turbo", m.Id);
        // the same pinned files as before the choice existed: nothing is downloaded again
        Assert.Equal("OpenVINO/whisper-large-v3-turbo-int8-ov", m.OpenVinoRepo);
        Assert.Equal("b568445dd5dc8c695bde596f8acbb4694fd6ba64", m.OpenVinoRevision);
        Assert.Equal("ggml-large-v3-turbo.bin", m.GgmlFile);
        Assert.Equal("1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69", m.GgmlSha256);
        Assert.Equal(new TranscriptionSettings().Model, m.Id);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("")]
    public void An_unknown_id_falls_back_to_the_default(string id) =>
        Assert.Equal(WhisperModels.DefaultId, WhisperModels.Get(id).Id);

    [Fact]
    public void Ids_are_unique_and_english_only_models_end_in_en()
    {
        Assert.Equal(WhisperModels.All.Count, WhisperModels.All.Select(m => m.Id).Distinct().Count());
        foreach (var m in WhisperModels.All)
        {
            Assert.Equal(m.Id.EndsWith(".en", StringComparison.Ordinal), m.EnglishOnly);
            Assert.Equal(64, m.GgmlSha256.Length);
            Assert.Equal(40, m.OpenVinoRevision.Length);
        }
    }

    [Fact]
    public void Settings_without_a_model_read_as_the_default()
    {
        var path = Path.Combine(Path.GetTempPath(), $"witnix-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{"transcription": {"device": "cpu"}}""");
            Assert.Equal(WhisperModels.DefaultId, AppSettings.Load(path).Transcription.Model);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
