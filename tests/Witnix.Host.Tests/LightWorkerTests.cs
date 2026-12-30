using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Worker;
using Witnix.Worker.Models;

namespace Witnix.Host.Tests;

/// The Worker's light path. Silence needs only the DLL; real speech also needs, locally:
///   WITNIX_TINYASR_MODELS   folder with en-es-it-pt.tzf, fr-de.tzf or not, and tinylid.bin
///   WITNIX_TINYASR_WAV      a WAV of Portuguese speech
public sealed class LightWorkerTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-light-worker-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    ModelStore Store() => new(Path.Combine(home, "models"), Path.Combine(home, "runtimes"), Path.Combine(home, "hf"), new HttpClient());

    static void WriteSilence(string path, int seconds)
    {
        using var w = new BinaryWriter(File.Create(path));
        var data = seconds * 16000 * 2;
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(data);
        w.Write(new byte[data]);
    }

    static void NeedsTheLibrary()
    {
        if (!OperatingSystem.IsWindows() || Inference.Tiny.TinyAsr.Unavailable() is not null) Assert.Skip("needs build/build-tinyasr.ps1");
    }

    [Fact]
    public async Task Silence_gives_no_text_and_asks_for_no_Whisper_model()
    {
        NeedsTheLibrary();
        var wav = Path.Combine(home, "silence.wav");
        WriteSilence(wav, seconds: 5);
        using var engine = new InferenceEngine(Store(), Path.Combine(home, "cache"));

        var result = await engine.TranscribeAsync(new TranscribeRequest(wav, 0, null, Device.Cpu, null, TranscriptionEngine.Auto),
            _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal((TranscriptionEngine.Light, 0, (string?)null), (result.Engine, result.Segments.Count, result.LightFailed));
    }

    [Fact]
    public async Task A_light_live_step_needs_no_Whisper_model_and_no_GPU()
    {
        NeedsTheLibrary();
        var wav = Path.Combine(home, "silence.wav");
        WriteSilence(wav, seconds: 30);
        using var engine = new InferenceEngine(Store(), Path.Combine(home, "cache"));
        var progress = new List<WorkerProgress>();

        // detecting, on a computer left on Automatic: nothing of Whisper's is there to load
        var result = await engine.LiveTranscribeAsync(new LiveRequest([wav], null, 0, 0, "en", Device.Auto, null, TranscriptionEngine.Light, 0),
            progress.Add, TestContext.Current.CancellationToken);

        Assert.Equal((0, "en", 0, false), (result.Segments.Count, result.Language, result.LanguageChecks, result.LanguageConfirmed));
        Assert.Equal(27 * 16000, result.DoneUntil);
        Assert.Empty(progress);
    }

    [Fact]
    public async Task A_recording_is_transcribed_in_the_language_it_is_in()
    {
        NeedsTheLibrary();
        var models = Environment.GetEnvironmentVariable("WITNIX_TINYASR_MODELS");
        var wav = Environment.GetEnvironmentVariable("WITNIX_TINYASR_WAV");
        if (models is null || wav is null) Assert.Skip("needs WITNIX_TINYASR_MODELS and WITNIX_TINYASR_WAV");
        var store = Store();
        Directory.CreateDirectory(store.TinyDir);
        foreach (var file in Directory.GetFiles(models)) File.Copy(file, Path.Combine(store.TinyDir, Path.GetFileName(file)));
        using var engine = new InferenceEngine(store, Path.Combine(home, "cache"));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var result = await engine.TranscribeAsync(new TranscribeRequest(wav, 0, null, Device.Cpu, "small.en", TranscriptionEngine.Auto),
            _ => { }, TestContext.Current.CancellationToken);

        Assert.Equal((TranscriptionEngine.Light, "pt", "CPU"), (result.Engine, result.Language, result.DeviceUsed));
        Assert.NotEmpty(result.Segments);
        TestContext.Current.TestOutputHelper!.WriteLine($"{result.DurationSeconds:0} s of audio in {clock.Elapsed.TotalSeconds:0.0} s");
    }
}
