using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class NoteTimesTests
{
    static string[] Found(string notes, double duration = 7200) => [.. NoteTimes.Find(notes, duration).Select(t => t.Text)];

    [Fact]
    public void Finds_minutes_and_hours_in_the_order_written_once_each()
    {
        var found = NoteTimes.Find("[12:05] start\nsee 1:02:03, then 3:07. again 12:05", 7200);

        Assert.Equal(["12:05", "1:02:03", "3:07"], found.Select(t => t.Text));
        Assert.Equal([725, 3723, 187], found.Select(t => t.Seconds));
    }

    [Fact]
    public void A_long_meeting_may_be_written_in_minutes() => Assert.Equal(["75:00"], Found("at 75:00"));

    [Theory]
    [InlineData("12:75")]
    [InlineData("1:2")]
    [InlineData("12:345")]
    [InlineData("v1.2:30:40:50")]
    [InlineData("1:75:00")]
    [InlineData("nothing here")]
    [InlineData("")]
    public void What_is_not_a_time_is_left_alone(string notes) => Assert.Empty(Found(notes));

    [Fact]
    public void Past_the_end_of_the_audio_there_is_nothing_to_play()
    {
        Assert.Equal(["10:00"], Found("10:00 and 14:30", 600));
        Assert.Equal(["14:30"], Found("14:30", 0)); // the length is not known
    }

    // what add_notes and the screenshot button write: the time of day, not a place in the audio
    [Fact]
    public void Headings_of_added_blocks_are_not_places_in_the_audio() =>
        Assert.Equal(["00:10"], Found("── Summary · Claude Code · 2026-12-08 11:40 ──\r\n00:10 hello\r\n  ── Screenshot · Witnix · 2026-12-08 00:05 ──"));
}
