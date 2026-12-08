using Witnix.App.ViewModels;

namespace Witnix.App.Tests;

public class TurnParagraphTests
{
    const string Ends = "That is the plan.";
    const string Goes = "and then we";

    const string Said = "We shipped the release on Friday."; // 33 characters, about 2.4 s

    [Theory]
    // a minute in, the next sentence starts a paragraph
    [InlineData(0, Ends, 60.5, 63.0, Said, true)]
    // under a minute it does not
    [InlineData(0, Ends, 45.0, 47.5, Said, false)]
    // a minute in, not one stretched over the pause before it: the paragraph would open on silence
    [InlineData(0, Ends, 60.5, 66.5, Said, false)]
    // two minutes in, the next sentence whatever its timing
    [InlineData(0, Ends, 120.0, 126.0, Said, true)]
    // never in the middle of a sentence
    [InlineData(0, Goes, 65.0, 67.5, Said, false)]
    [InlineData(0, Goes, 150.0, 152.5, Said, false)]
    // unless the speech never ends a sentence at all
    [InlineData(0, Goes, 240.0, 242.5, Said, true)]
    // questions and quoted ends count
    [InlineData(0, "Is that right?", 60.5, 63.0, Said, true)]
    [InlineData(0, "He said “done.”", 60.5, 63.0, Said, true)]
    // the turn's own start counts, not the recording's
    [InlineData(600, Ends, 661.0, 663.5, Said, true)]
    [InlineData(600, Ends, 642.0, 644.5, Said, false)]
    public void Long_turns_break_into_paragraphs_at_sentence_starts(double turnStart, string previousText, double start, double end, string text, bool breaks) =>
        Assert.Equal(breaks, RecordingViewModel.LongTurn(turnStart, previousText, start, end, text));

    [Theory]
    // a short sentence stretched over 27 s of silence: its words are at the end
    [InlineData(73.7, 100.9, "Can you see my screen? Okay.", 94.7)]
    // a sentence timed as long as it takes to say keeps its start
    [InlineData(9.5, 14.0, "Do meu lado, terminei a integração do checkout.", 9.5)]
    public void Speech_starts_after_the_silence_a_segment_was_stretched_over(double start, double end, string text, double speech) =>
        Assert.Equal(speech, RecordingViewModel.SpeechStart(start, end, text), 1);

    [Fact]
    public void A_sixteen_minute_talk_reads_as_paragraphs_that_start_sentences()
    {
        // one voice, 8 s segments with a 0.3 s gap, a 1.5 s pause every tenth; only every third
        // segment ends a sentence, and every fourth is stretched over a pause (a few words in 8 s)
        var turns = new List<int>();
        double turnStart = 0, previousEnd = 0, t = 0;
        var previousText = "";
        for (var i = 0; t < 16 * 60; i++)
        {
            var start = t;
            var text = i % 4 == 3 ? "So." // stretched
                : i % 3 == 2 ? "and so it ends, after all of these words, as it should, at last now."
                : "and it goes on and on with more and more words that follow each other here";
            if (i == 0 || RecordingViewModel.LongTurn(turnStart, previousText, start, start + 8, text))
            {
                Assert.False(i > 0 && start - turnStart < RecordingViewModel.LongestTurn && RecordingViewModel.Stretched(start, start + 8, text));
                turns.Add(i);
                turnStart = start;
            }
            previousEnd = start + 8;
            previousText = text;
            t = previousEnd + (i % 10 == 9 ? 1.5 : 0.3);
        }
        Assert.InRange(turns.Count, 6, 16);
        // each right after a sentence ended: the stretched "So." ends one too
        Assert.All(turns.Skip(1), i => Assert.True(i % 3 == 0 || i % 4 == 0));
    }
}
