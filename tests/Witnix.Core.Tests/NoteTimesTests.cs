using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class NoteTimesTests
{
    static string[] Found(string notes, double duration = 7200) => [.. NoteTimes.Find(notes, duration).Select(t => t.Text)];

    [Fact]
    public void Finds_minutes_and_hours_where_they_are_written()
    {
        var found = NoteTimes.Find("[12:05] start\nsee 1:02:03, then 3:07. again 12:05", 7200);

        Assert.Equal(["12:05", "1:02:03", "3:07", "12:05"], found.Select(t => t.Text));
        Assert.Equal([725, 3723, 187, 725], found.Select(t => t.Seconds));
        Assert.Equal([1, 18, 32, 44], found.Select(t => t.Index));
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

    static DateTime At(int hour, int minute, int second = 0, int day = 1) => new(2026, 9, day, hour, minute, second);

    static string[] Found(string notes, params (DateTime, DateTime)[] spans) => [.. NoteTimes.Find(notes, 0, spans).Select(t => t.Text)];

    [Fact]
    public void A_time_of_day_of_the_meeting_is_not_a_place_in_its_audio() =>
        Assert.Equal(["02:30", "8:58", "9:32", "75:00", "1:09:15"],
            Found("02:30 [09:15] 9:00 08:59 09:31 8:58 9:32 75:00 1:09:15 09:15:40", (At(9, 0), At(9, 30))));

    [Fact]
    public void Each_part_of_a_continued_meeting_counts_and_what_is_between_does_not() =>
        Assert.Equal(["12:00"], Found("09:10 12:00 14:10", (At(9, 0), At(9, 30)), (At(14, 0), At(14, 20))));

    [Fact]
    public void A_meeting_over_midnight() =>
        Assert.Equal(["23:40", "00:32"], Found("23:40 23:50 00:00 0:05:00 00:30 00:32", (At(23, 45), At(0, 30, day: 2))));

    [Fact]
    public void The_parts_come_from_the_metadata()
    {
        var folder = new RecordingFolder(Directory.CreateTempSubdirectory("tt-spans-").FullName);
        try
        {
            var meta = RecordingMetadata.Start(folder, At(9, 0));
            Assert.Empty(NoteTimes.Spans(meta));
            Assert.Equal([(At(9, 0), At(12, 0))], NoteTimes.Spans(meta, At(12, 0))); // still recording

            meta.Stop(At(9, 30), 1800, new Dictionary<string, string>());
            meta.BeginPart(At(14, 0), 1800);
            Assert.Equal([(At(9, 0), At(9, 30)), (At(14, 0), At(15, 0))], NoteTimes.Spans(meta, At(15, 0)));
            Assert.Empty(NoteTimes.Spans(null, At(15, 0)));
        }
        finally
        {
            Directory.Delete(folder.Directory, recursive: true);
        }
    }

    [Fact]
    public void The_time_inserted_is_always_one_that_can_be_played()
    {
        (DateTime, DateTime)[] spans = [(At(9, 0), At(9, 30))];

        Assert.Equal("02:05", NoteTimes.Stamp(125, spans));
        Assert.Equal("0:09:15", NoteTimes.Stamp(555, spans)); // 09:15 would read as the time of day
        Assert.Equal("1:00:05", NoteTimes.Stamp(3605, spans));
        // recorded around midnight and at one: both ways of writing hours would read as the time
        Assert.Equal("009:15", NoteTimes.Stamp(555, [(At(0, 0), At(0, 30)), (At(9, 0), At(9, 30))]));
        foreach (var position in (double[])[125, 555, 3605])
            Assert.Equal(position, Assert.Single(NoteTimes.Find(NoteTimes.Stamp(position, spans), 0, spans)).Seconds);
    }

    // what add_notes and the screenshot button write: the time of day, not a place in the audio
    [Fact]
    public void Headings_of_added_blocks_are_not_places_in_the_audio() =>
        Assert.Equal(["00:10"], Found("── Summary · Claude Code · 2026-12-08 11:40 ──\r\n00:10 hello\r\n  ── Screenshot · Witnix · 2026-12-08 00:05 ──"));
}
