using Witnix.App.ViewModels;

namespace Witnix.App.Tests;

public class TurnParagraphTests
{
    [Theory]
    // a minute in, the next pause of a second starts a paragraph
    [InlineData(0, 59.0, 60.5, true)]
    // a minute in, sentences that follow each other do not
    [InlineData(0, 60.0, 60.4, false)]
    // under a minute, even a long pause does not (the minute-long pause rule is elsewhere)
    [InlineData(0, 30.0, 45.0, false)]
    // two minutes in, the next sentence starts one whatever the pause
    [InlineData(0, 119.9, 120.0, true)]
    // the turn's own start counts, not the recording's
    [InlineData(600, 659.0, 661.0, true)]
    [InlineData(600, 640.0, 642.0, false)]
    public void Long_turns_break_into_paragraphs(double turnStart, double previousEnd, double start, bool breaks) =>
        Assert.Equal(breaks, RecordingViewModel.LongTurn(turnStart, previousEnd, start));

    [Fact]
    public void A_sixteen_minute_talk_reads_as_paragraphs_of_one_to_two_minutes()
    {
        // one voice, 8 s sentences with a 0.3 s gap, and a 1.5 s pause every tenth
        var turns = new List<double>();
        double turnStart = 0, previousEnd = 0, t = 0;
        for (var i = 0; t < 16 * 60; i++)
        {
            var start = t;
            if (i == 0 || RecordingViewModel.LongTurn(turnStart, previousEnd, start))
            {
                turns.Add(start);
                turnStart = start;
            }
            previousEnd = start + 8;
            t = previousEnd + (i % 10 == 9 ? 1.5 : 0.3);
        }
        var lengths = turns.Zip(turns.Skip(1), (a, b) => b - a).ToList();
        Assert.InRange(turns.Count, 8, 16);
        Assert.All(lengths, l => Assert.InRange(l, RecordingViewModel.ParagraphAfter, RecordingViewModel.LongestTurn + 10));
    }
}
