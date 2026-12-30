using Witnix.Core.Settings;
using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// The real Worker with a Whisper model other than the default: it downloads that model alone
/// into an empty profile and transcribes with it. Local only (network):
///   WITNIX_SPEECH_WAV   a short WAV of English speech
///   WITNIX_SPEECH_TEXT  a word that must be in its transcript
public class WhisperModelChoiceTests
{
    [Theory]
    [InlineData("tiny.en", 40_000_000, 60_000_000)] // English only: no task or language token
    [InlineData("base", 70_000_000, 100_000_000)]   // multilingual, with the language given
    public async Task Worker_downloads_and_transcribes_with_the_chosen_model(string model, long minBytes, long maxBytes)
    {
        var wav = Environment.GetEnvironmentVariable("WITNIX_SPEECH_WAV");
        var word = Environment.GetEnvironmentVariable("WITNIX_SPEECH_TEXT");
        if (wav is null || word is null) Assert.Skip("set WITNIX_SPEECH_WAV and WITNIX_SPEECH_TEXT");
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("tt-home-").FullName;
        try
        {
            await using var sup = new WorkerSupervisor(Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker")), "--home", home);
            await sup.StartAsync(ct);
            var api = sup.Api!;

            var before = await api.GetModelsStatusAsync(Device.Cpu, model, TranscriptionEngine.Whisper, null, ct);
            var whisper = before.Models.Single(m => m.Name == "whisper");
            Assert.False(whisper.Present);
            Assert.InRange(whisper.Bytes, minBytes, maxBytes);

            var after = await api.EnsureModelsAsync(diarization: false, huggingFaceToken: null, Device.Cpu, model, TranscriptionEngine.Whisper, null, ct);
            Assert.True(after.TranscriptionReady);
            Assert.True(Directory.Exists(Path.Combine(home, ".witnix", "models", $"whisper-{model}-int8-ov")));
            // the default model was not downloaded alongside
            Assert.False(Directory.Exists(Path.Combine(home, ".witnix", "models", "whisper-large-v3-turbo-int8-ov")));

            var t = await api.TranscribeAsync(new TranscribeRequest(wav, 0, "en", Device.Cpu, model), ct);
            var text = string.Join(" ", t.Segments.Select(s => s.Text));
            TestContext.Current.TestOutputHelper?.WriteLine($"{model} on {t.DeviceUsed} in {t.Seconds:F1}s: {text}");
            Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(home, recursive: true);
        }
    }
}
