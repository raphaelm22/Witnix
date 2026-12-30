using Witnix.Inference.Transcription;

namespace Witnix.Host.Tests;

/// When a live step writes what was said, with the limits of each engine and the pace of the Host.
public sealed class LiveStepTests
{
    const int Second = 16000;

    // unbroken speech: the VAD cuts it at the longest stretch it is allowed
    static List<(int Start, int End)> Speech(int length, int maxStretch) =>
        Enumerable.Range(0, (length + maxStretch * Second - 1) / (maxStretch * Second))
            .Select(i => (i * maxStretch * Second, Math.Min(length, (i + 1) * maxStretch * Second))).ToList();

    /// The longest a stretch of speech waited, from its first word to the step that wrote it.
    static double LongestWait(LiveStep.Limits limits, int meetingSeconds)
    {
        var done = 0;
        var worst = 0.0;
        var poll = (int)LiveTranscription.Poll.TotalSeconds;
        for (var now = poll; now <= meetingSeconds; now += poll)
        {
            var (batches, consumed) = LiveStep.Plan(now * Second - done, Speech(now * Second - done, limits.MaxStretchSeconds), limits);
            foreach (var batch in batches) worst = Math.Max(worst, now - (done + batch[0].Start) / (double)Second);
            done += consumed;
        }
        Assert.True(done > (meetingSeconds - 70) * Second, $"only {done / Second} s written");
        return worst;
    }

    [Fact]
    public void With_the_light_engine_each_stretch_of_unbroken_speech_shows_within_35_seconds()
    {
        Assert.Equal((5.0, 20), (LiveStep.Light.MinBatchSeconds, LiveStep.Light.MaxStretchSeconds));
        Assert.InRange(LongestWait(LiveStep.Light, 600), 1, 35);
    }

    [Fact]
    public void Whisper_keeps_its_batches_of_30_to_60_seconds()
    {
        Assert.Equal((30.0, 60), (LiveStep.Whisper.MinBatchSeconds, LiveStep.Whisper.MaxStretchSeconds));
        Assert.Empty(LiveStep.Plan(32 * Second, Speech(32 * Second, 60), LiveStep.Whisper).Batches);
        Assert.InRange(LongestWait(LiveStep.Whisper, 600), 60, 80);
    }

    [Fact]
    public void A_few_words_wait_for_more_speech_and_silence_before_them_is_consumed()
    {
        var (batches, consumed) = LiveStep.Plan(60 * Second, [(40 * Second, 44 * Second)], LiveStep.Light);

        Assert.Empty(batches);
        Assert.Equal(40 * Second, consumed);
    }
}
