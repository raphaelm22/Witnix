using Witnix.Inference.Tiny;
using Witnix.Inference.Transcription;

namespace Witnix.Inference.Tests;

/// The light engine. The grouping and the choice of stretches are pure; the native calls need
/// the DLL (build/build-tinyasr.ps1), and real speech needs the models, which are local only:
///   WITNIX_TINYASR_MODELS   folder with en-es-it-pt.tzf and tinylid.bin, unpacked
///   WITNIX_TINYASR_WAV      a WAV of Portuguese speech
public sealed class TinyAsrTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-tiny-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static TinyAsr.Word Word(string text, double start, double end) => new(text, start, end);

    [Fact]
    public void Words_are_grouped_at_the_end_of_a_sentence_and_at_a_pause()
    {
        var chunks = TinyAsr.Group([
            Word("Olá,", 0, 0.4), Word(" tudo", 0.5, 0.8), Word("bem?", 0.9, 1.2), Word("Sim.", 1.3, 1.5),
            Word("então", 1.6, 1.9), Word("vamos", 3.0, 3.4),
        ]);

        Assert.Equal([new(0, 1.2, "Olá, tudo bem?"), new(1.3, 1.5, "Sim."), new(1.6, 1.9, "então"), new WhisperChunk(3.0, 3.4, "vamos")], chunks);
    }

    [Fact]
    public void Speech_without_punctuation_or_pause_is_still_cut()
    {
        var chunks = TinyAsr.Group(Enumerable.Range(0, 100).Select(i => Word("e", i * 0.3, i * 0.3 + 0.3)).ToList());

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.True(c.End - c.Start <= TinyAsr.MaxChunkSeconds));
        Assert.Equal(100, chunks.Sum(c => c.Text.Split(' ').Length));
    }

    static List<(int, int)> Minutes(int count) =>
        Enumerable.Range(0, count).Select(i => (i * 60 * 16000, (i + 1) * 60 * 16000)).ToList();

    [Fact]
    public void The_first_stretch_the_detection_is_sure_of_names_the_language()
    {
        var answers = new Queue<(string?, float)>([("es", 0.5f), ("pt", 0.6f), ("en", 0.99f)]);
        var heard = 0;

        var language = TinyLid.Pick(new float[4 * 60 * 16000], Minutes(4), s => { heard++; Assert.Equal(60 * 16000, s.Length); return answers.Dequeue(); });

        Assert.Equal(("pt", 2), (language, heard));
    }

    [Fact]
    public void Three_unsure_stretches_give_no_language()
    {
        var heard = 0;

        var language = TinyLid.Pick(new float[5 * 60 * 16000], Minutes(5), _ => { heard++; return ("pt", 0.59f); });

        Assert.Equal((null, 3), (language, heard));
    }

    [Fact]
    public void Without_speech_there_is_no_language() =>
        Assert.Null(TinyLid.Pick(new float[16000], [], _ => ("pt", 1f)));

    [Fact]
    public void A_folder_without_the_library_says_it_cannot_be_used() =>
        Assert.Contains("tinyasr.dll", TinyAsr.Unavailable(dir));

    static void NeedsTheLibrary()
    {
        if (!File.Exists(Path.Combine(TinyAsr.DefaultDirectory, "tinyasr.dll"))) Assert.Skip("needs build/build-tinyasr.ps1");
    }

    [Fact]
    public void The_library_loads_and_refuses_a_file_that_is_no_model()
    {
        NeedsTheLibrary();
        Assert.Null(TinyAsr.Unavailable());
        File.WriteAllText(Path.Combine(dir, TinyAsr.LatinPack), "not a model");
        File.WriteAllText(Path.Combine(dir, TinyLid.Model), "not a model");
        var vad = Path.Combine(dir, "vad.onnx");
        File.WriteAllText(vad, "not a model");

        using var engine = new TinyAsr(dir, vad);
        var refused = Assert.Throws<TinyAsrException>(() => engine.Generate(new float[16000], "pt"));
        Assert.Contains(TinyAsr.LatinPack, refused.Message);
        Assert.Throws<TinyAsrException>(() => new TinyLid(Path.Combine(dir, TinyLid.Model), vad));
    }

    [Fact]
    public void Real_speech_is_transcribed_and_its_language_told()
    {
        NeedsTheLibrary();
        var models = Environment.GetEnvironmentVariable("WITNIX_TINYASR_MODELS");
        var wav = Environment.GetEnvironmentVariable("WITNIX_TINYASR_WAV");
        if (models is null || wav is null) Assert.Skip("needs WITNIX_TINYASR_MODELS and WITNIX_TINYASR_WAV");
        var vadPath = Path.Combine(AppContext.BaseDirectory, "silero_vad_v6.onnx");
        var tinyVad = Path.Combine(AppContext.BaseDirectory, "silero_vad_tinyasr.onnx");
        var audio = Witnix.Audio.AudioFile.ReadMono16k(wav);
        using var vad = new SileroVad(vadPath);
        using var lid = new TinyLid(Path.Combine(models, TinyLid.Model), tinyVad);
        using var transcriber = new WhisperTranscriber(_ => new TinyAsr(models, tinyVad), vad, new PriorityGate());
        transcriber.Load("CPU");

        var language = TinyLid.Pick(audio, vad.SpeechRegions(audio, 60), lid.Detect);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var segments = transcriber.Transcribe(audio, 0, language, ct: TestContext.Current.CancellationToken);

        Assert.Equal("pt", language);
        Assert.True(segments.Count > 5);
        Assert.All(segments, s => Assert.True(s.End >= s.Start && s.Text.Length > 0));
        Assert.Equal(segments.Select(s => s.Start).Order(), segments.Select(s => s.Start));
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"{audio.Length / 16000} s of audio in {clock.Elapsed.TotalSeconds:0.0} s, {segments.Count} segments, {segments.Sum(s => s.Text.Length)} characters");
    }
}
