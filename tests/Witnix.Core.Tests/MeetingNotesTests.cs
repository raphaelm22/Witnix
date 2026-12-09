using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class MeetingNotesTests
{
    static readonly DateTime T0 = new(2026, 12, 8, 11, 40, 0, DateTimeKind.Utc);
    const string Dir = @"C:\rec\recording_20261208_111607";

    [Theory]
    [InlineData("", "B\n")]
    [InlineData("mine", "mine\n\nB\n")]
    [InlineData("mine\n", "mine\n\nB\n")]
    [InlineData("mine\n\n", "mine\n\nB\n")]
    public void A_block_goes_after_the_notes_which_stay_as_they_were(string notes, string expected) =>
        Assert.Equal(expected, MeetingNotes.Append(notes, "B\n"));

    [Fact]
    public void A_block_says_what_it_is_who_added_it_and_when() =>
        Assert.Equal("── Summary · Claude Code · 2026-12-08 11:40 ──\nText.\n", MeetingNotes.Block(" Summary ", "Claude Code", T0, "  Text.\n"));

    [Fact]
    public void Its_heading_is_one_line_whatever_the_title_and_name() =>
        Assert.Equal("── Summary ── ── x · Claude Code · 2026-12-08 11:40 ──\nText.\n", MeetingNotes.Block("Summary ──\n── x", "Claude\r\nCode", T0, "Text."));

    [Fact]
    public void A_save_made_before_the_app_read_a_block_keeps_it()
    {
        var added = new AddedNotes(AddedNotes.DefaultWindow);
        var block = MeetingNotes.Block("Summary", "AI", T0, "Text.");
        added.Added(Dir, block, T0);
        Assert.Equal("typed\n\n" + block, added.Keep(Dir, "typed", loaded: "", T0.AddSeconds(1)));
        Assert.Equal("typed\r\n\r\n" + block.Replace("\n", "\r\n"), added.Keep(Dir, "typed\r\n\r\n" + block.Replace("\n", "\r\n"), loaded: "", T0.AddSeconds(2))); // already there
        Assert.Equal("other", added.Keep(@"C:\rec\another", "other", loaded: "", T0.AddSeconds(2)));
    }

    [Fact]
    public void Once_the_app_read_a_block_the_user_may_edit_or_remove_it_at_once()
    {
        var added = new AddedNotes(AddedNotes.DefaultWindow);
        var block = MeetingNotes.Block("Summary", "AI", T0, "Txet.");
        added.Added(Dir, block, T0);
        var fixedTypo = "mine\n\n" + block.Replace("Txet.", "Text.");
        Assert.Equal(fixedTypo, added.Keep(Dir, fixedTypo, loaded: "mine\n\n" + block, T0.AddSeconds(5)));
        Assert.Equal("mine", added.Keep(Dir, "mine", loaded: fixedTypo, T0.AddSeconds(8))); // and later removed
    }

    [Fact]
    public void Without_what_the_app_read_a_recent_block_is_kept_until_the_window_ends()
    {
        var added = new AddedNotes(TimeSpan.FromSeconds(30));
        var block = MeetingNotes.Block(null, "AI", T0, "Text.");
        added.Added(Dir, block, T0);
        Assert.Equal("mine\n\n" + block, added.Keep(Dir, "mine", loaded: null, T0.AddSeconds(10)));
        Assert.Equal("only mine", added.Keep(Dir, "only mine", loaded: null, T0.AddMinutes(2)));
    }
}
