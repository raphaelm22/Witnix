using Witnix.Inference.Transcription;

namespace Witnix.Inference.Tests;

/// The language a recording is in, from what Whisper heard batch by batch.
public class SpokenLanguageTests
{
    sealed class Engine(params WhisperChunk[] chunks) : IWhisperEngine
    {
        public string Device => "CPU";
        public List<WhisperChunk> Generate(float[] speech, string? language) => [.. chunks];
        public void Dispose() { }
    }

    static WhisperTranscriber.Segment Said(double start, double end, string? language) => new(start, end, "x", language);

    [Fact]
    public void Each_segment_keeps_the_language_its_batch_was_heard_in()
    {
        using var t = new WhisperTranscriber(_ => new Engine(new WhisperChunk(0, 1, "olá", "pt"), new WhisperChunk(1, 2, "sim")), vad: null!, new PriorityGate());

        var segments = t.DecodeBatch(new float[2 * WhisperTranscriber.SampleRate], [(0, 2 * WhisperTranscriber.SampleRate)], null, priority: false, null, TestContext.Current.CancellationToken);

        Assert.Equal(["pt", null], segments.Select(s => s.Language));
    }

    [Fact]
    public void The_language_of_a_recording_is_the_one_spoken_for_longest()
    {
        Assert.Equal("pt", WhisperTranscriber.SpokenLanguage([Said(0, 2, "en"), Said(2, 3, "en"), Said(3, 30, "pt"), Said(30, 90, null)]));
    }

    [Fact]
    public void An_engine_that_says_no_language_leaves_it_unknown()
    {
        Assert.Null(WhisperTranscriber.SpokenLanguage([Said(0, 2, null), Said(2, 3, "")]));
        Assert.Null(WhisperTranscriber.SpokenLanguage([]));
    }
}
