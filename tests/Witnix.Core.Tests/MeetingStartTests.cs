using Witnix.Core.Meetings;

namespace Witnix.Core.Tests;

public class MeetingStartTests
{
    static readonly DateTime T0 = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
    static readonly HashSet<string> Teams = ["Microsoft Teams"];
    static readonly HashSet<string> Zoom = ["Zoom"];
    static readonly HashSet<string> None = [];
    static readonly List<string> Chosen = ["Microsoft Teams"];

    static MeetingStartWatcher Watcher() => new(TimeSpan.FromSeconds(4));

    [Fact]
    public void Fires_once_the_app_has_held_the_microphone()
    {
        var w = Watcher();
        Assert.Null(w.Update(Teams, Chosen, T0));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(2)));
        Assert.Equal("Microsoft Teams", w.Update(Teams, Chosen, T0.AddSeconds(4)));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(6)));
    }

    [Fact]
    public void A_moment_on_the_microphone_is_not_a_meeting()
    {
        // a device test, a notification sound check
        var w = Watcher();
        w.Update(Teams, Chosen, T0);
        w.Update(None, Chosen, T0.AddSeconds(2));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(4)));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(7)));
        Assert.NotNull(w.Update(Teams, Chosen, T0.AddSeconds(8)));
    }

    [Fact]
    public void Apps_not_chosen_never_start_a_recording()
    {
        var w = Watcher();
        w.Update(Zoom, Chosen, T0);
        Assert.Null(w.Update(Zoom, Chosen, T0.AddSeconds(30)));
    }

    [Fact]
    public void Stopping_by_hand_mid_meeting_does_not_start_again_until_the_meeting_ends()
    {
        var w = Watcher();
        w.Update(Teams, Chosen, T0);
        Assert.NotNull(w.Update(Teams, Chosen, T0.AddSeconds(4)));
        w.Recording();
        // stopped by hand; the call goes on
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(60)));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(120)));
        // the call ends, a new one starts
        w.Update(None, Chosen, T0.AddSeconds(130));
        w.Update(None, Chosen, T0.AddSeconds(134));
        w.Update(Teams, Chosen, T0.AddSeconds(200));
        Assert.Equal("Microsoft Teams", w.Update(Teams, Chosen, T0.AddSeconds(204)));
    }

    [Fact]
    public void A_manual_recording_covers_the_meeting_it_is_in()
    {
        var w = Watcher();
        w.Recording();
        Assert.Null(w.Update(Teams, Chosen, T0));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(10)));
    }

    [Fact]
    public void A_short_release_mid_meeting_does_not_rearm()
    {
        // Teams drops and retakes the microphone when the device changes
        var w = Watcher();
        w.Update(Teams, Chosen, T0);
        w.Update(Teams, Chosen, T0.AddSeconds(4));
        w.Update(None, Chosen, T0.AddSeconds(10));
        w.Update(Teams, Chosen, T0.AddSeconds(12));
        Assert.Null(w.Update(Teams, Chosen, T0.AddSeconds(20)));
    }

    static TeamsWindow W(nint h, string title, bool call = false) => new(h, title, call);
    static IReadOnlySet<nint> Calls(params TeamsWindow[] w) => w.Where(x => x.CallControls).Select(x => x.Handle).ToHashSet();

    [Theory]
    [InlineData("Weekly sync | Microsoft Teams", "Weekly sync")]
    [InlineData("Sprint review | Microsoft Teams (work or school)", "Sprint review")]
    [InlineData("Meeting with Ana Souza | Microsoft Teams", "Ana Souza")]
    [InlineData("Reunião com Ana Souza | Microsoft Teams", "Reunião com Ana Souza")]
    [InlineData("“Design review” | Microsoft Teams", "Design review")]
    [InlineData("Microsoft Teams", null)]
    [InlineData("", null)]
    public void Meeting_name_from_a_call_window_title(string title, string? expected)
    {
        var call = W(1, title, call: true);
        Assert.Equal(expected, MeetingTitle.Meetings([call], Calls(call)).SingleOrDefault());
    }

    // new Teams, in the shape of a real listen-only session (names replaced)
    const string Main = "Chat | Ana Souza (You) | CONTOSO | me@example.com | Microsoft Teams";
    const string Session = "Inside Contoso | Policy Awareness | Session 04 - Travel Policy | CONTOSO | me@example.com | Microsoft Teams";

    [Fact]
    public void The_organization_is_learned_from_the_other_windows_and_cut_from_the_meeting()
    {
        TeamsWindow[] w = [W(1, Main), W(2, Session, call: true)];
        Assert.Equal(["Inside Contoso | Policy Awareness | Session 04 - Travel Policy"], MeetingTitle.Meetings(w, Calls(w)));
    }

    [Theory]
    [InlineData("Chat | Ana Souza (You) | CONTOSO | me@example.com | Microsoft Teams")]
    [InlineData("Calendário | CONTOSO | me@example.com | Microsoft Teams")]
    [InlineData("Kalender | CONTOSO | me@example.com | Microsoft Teams")]
    public void A_window_without_call_controls_is_no_meeting_in_any_language(string title) =>
        Assert.Empty(MeetingTitle.Meetings([W(1, title)], new HashSet<nint>()));

    [Fact]
    public void Without_another_window_only_the_account_is_cut()
    {
        var call = W(1, "Weekly sync | Contoso | me@contoso.com | Microsoft Teams", call: true);
        Assert.Equal(["Weekly sync | Contoso"], MeetingTitle.Meetings([call], Calls(call)));
    }

    [Fact]
    public void The_name_seen_most_wins()
    {
        var t = new MeetingTitleTracker();
        Assert.Null(t.Best);
        var main = W(1, Main);
        var sync = W(2, "Weekly sync | CONTOSO | me@example.com | Microsoft Teams", call: true);
        var chat = W(3, "Ana Souza | CONTOSO | me@example.com | Microsoft Teams", call: true);
        t.Sample([main, sync], Calls(sync));
        t.Sample([main, sync, chat], Calls(sync, chat));
        t.Sample([main, sync], Calls(sync));
        Assert.Equal("Weekly sync", t.Best);
    }

    [Fact]
    public void A_call_window_outlasts_a_dialog_but_not_its_call()
    {
        var calls = new TeamsCallWindows();
        var main = W(1, Main);
        Assert.Single(calls.Update([main, W(2, Session, call: true)], true));
        Assert.Single(calls.Update([main, W(2, Session)], true));   // a dialog hides the controls
        Assert.Empty(calls.Update([main, W(2, Session)], false));   // left: the call audio closed
        Assert.Empty(calls.Update([main, W(2, Session)], true));    // a notification afterwards
    }

    [Fact]
    public void A_call_left_for_another_one_no_longer_counts()
    {
        var calls = new TeamsCallWindows();
        calls.Update([W(2, Session, call: true)], true);
        Assert.Equal([3], calls.Update([W(2, Session), W(3, "Next | Contoso | me@contoso.com | Microsoft Teams", call: true)], true).Select(w => w.Handle));
    }

    [Fact]
    public void A_call_in_another_window_splits_the_recording()
    {
        var w = new MeetingSwitchWatcher(2, TimeSpan.FromSeconds(4));
        var next = W(3, "Next", call: true);
        Assert.False(w.Update([W(2, Session, call: true)], true, T0));
        Assert.False(w.Update([W(2, Session, call: true), W(4, "Sharing", call: true)], true, T0.AddSeconds(2))); // sharing the screen
        Assert.False(w.Update([W(2, Session), next], true, T0.AddSeconds(4)));
        Assert.True(w.Update([W(2, Session), next], true, T0.AddSeconds(8)));
    }

    // Teams' compact view: a new window each time the meeting window is minimized, closed when
    // it is restored (titles as seen, names replaced)
    const string Compact = "Meeting compact view | " + Session;

    [Fact]
    public void The_compact_view_is_the_same_meeting_both_ways()
    {
        var w = new MeetingSwitchWatcher(2, TimeSpan.FromSeconds(4), Session);
        Assert.False(w.Update([W(1, Main), W(2, Session), W(5, Compact, call: true)], true, T0));      // minimized: compact view
        Assert.False(w.Update([W(1, Main), W(2, Session), W(5, Compact, call: true)], true, T0.AddSeconds(10)));
        Assert.False(w.Update([W(1, Main), W(2, Session, call: true)], true, T0.AddSeconds(12)));     // restored
        var started = new MeetingSwitchWatcher(5, TimeSpan.FromSeconds(4), Compact);                   // started in compact view
        Assert.False(started.Update([W(1, Main), W(2, Session, call: true)], true, T0));               // restored: the compact window closed
        Assert.False(started.Update([W(1, Main), W(2, Session, call: true)], true, T0.AddSeconds(10)));
        TeamsWindow next = W(3, "Next | CONTOSO | me@example.com | Microsoft Teams", call: true);       // a real next meeting still splits
        Assert.False(started.Update([W(1, Main), W(2, Session), next], true, T0.AddSeconds(12)));
        Assert.True(started.Update([W(1, Main), W(2, Session), next], true, T0.AddSeconds(16)));
    }

    [Fact]
    public void A_call_the_recording_stopped_in_does_not_record_again_until_it_is_left()
    {
        var held = new StoppedCall(TimeSpan.FromSeconds(4));
        Assert.False(held.Holds([W(1, Main)], true, T0));                                          // nothing recorded yet
        held.Recording([W(1, Main), W(2, Session, call: true)], Calls(W(2, Session, call: true)));   // stopped by hand here
        Assert.True(held.Holds([W(1, Main), W(2, Session, call: true)], true, T0));
        Assert.True(held.Holds([W(1, Main), W(2, Session)], true, T0.AddSeconds(30)));              // quiet, or a dialog
        Assert.True(held.Holds([W(1, Main), W(5, Compact, call: true)], true, T0.AddSeconds(40)));  // minimized: compact view
        Assert.True(held.Holds([W(1, Main), W(2, Session)], false, T0.AddSeconds(41)));             // a moment's gap in the audio
        Assert.True(held.Holds([W(1, Main), W(2, Session, call: true)], true, T0.AddSeconds(42)));
        Assert.True(held.Holds([W(1, Main), W(2, Session)], false, T0.AddSeconds(50)));             // left...
        Assert.False(held.Holds([W(1, Main), W(2, Session)], false, T0.AddSeconds(54)));            // ...for good
        Assert.False(held.Holds([W(1, Main), W(2, Session, call: true)], true, T0.AddSeconds(60))); // the next call records
    }

    [Fact]
    public void Another_meeting_or_closing_the_call_ends_the_hold()
    {
        var held = new StoppedCall(TimeSpan.FromSeconds(4));
        held.Recording([W(2, Session, call: true)], Calls(W(2, Session, call: true)));
        Assert.False(held.Holds([W(2, Session), W(3, "Next | CONTOSO | me@example.com | Microsoft Teams", call: true)], true, T0));
        held.Recording([W(2, Session, call: true)], Calls(W(2, Session, call: true)));
        Assert.False(held.Holds([W(1, Main)], true, T0)); // its window closed
        held.Recording([W(1, Main)], new HashSet<nint>());  // stopped outside a call
        Assert.False(held.Holds([W(1, Main), W(2, Session, call: true)], true, T0));
    }

    [Theory]
    [InlineData(Session, Session, true)]
    [InlineData(Compact, Session, true)]
    [InlineData(Session, Compact, true)]
    [InlineData(Main, Session, false)]
    [InlineData("Chat | CONTOSO | me@example.com | Microsoft Teams", "CONTOSO | me@example.com | Microsoft Teams", false)] // nothing named: no match
    public void Same_meeting_by_title(string a, string b, bool same) => Assert.Equal(same, MeetingTitle.SameMeeting(a, b));

    [Fact]
    public void The_compact_view_names_the_meeting_without_its_prefix()
    {
        TeamsWindow[] w = [W(1, Main), W(2, Session), W(5, Compact, call: true)];
        Assert.Equal(["Inside Contoso | Policy Awareness | Session 04 - Travel Policy"], MeetingTitle.Meetings(w, Calls(w[2])));
    }

    [Fact]
    public void A_call_joined_in_the_same_window_after_leaving_splits_the_recording()
    {
        var w = new MeetingSwitchWatcher(2, TimeSpan.FromSeconds(4));
        Assert.False(w.Update([W(2, Session, call: true)], true, T0));
        Assert.False(w.Update([W(2, Session)], true, T0.AddSeconds(2)));   // a dialog: not a switch
        Assert.False(w.Update([W(2, Session, call: true)], true, T0.AddSeconds(8)));
        Assert.False(w.Update([W(2, Session)], false, T0.AddSeconds(9)));  // a moment's gap: not a switch
        Assert.False(w.Update([W(2, Session, call: true)], true, T0.AddSeconds(11)));
        Assert.False(w.Update([W(2, Session, call: true)], true, T0.AddSeconds(16)));
        Assert.False(w.Update([W(2, Session)], false, T0.AddSeconds(20))); // left
        Assert.False(w.Update([W(2, Session)], false, T0.AddSeconds(24)));
        Assert.False(w.Update([W(2, "Next", call: true)], true, T0.AddSeconds(30)));
        Assert.True(w.Update([W(2, "Next", call: true)], true, T0.AddSeconds(34)));
    }
}

public class MeetingPresenceTests
{
    static readonly DateTime T0 = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
    static readonly HashSet<string> None = [];
    static MeetingPresence Presence() => new(TimeSpan.FromSeconds(10));

    [Fact]
    public void A_listen_only_call_is_a_meeting_window_with_Teams_sound()
    {
        var (started, inProgress) = Presence().Update(None, teamsMeetingWindow: true, teamsSound: true, teamsStream: true, T0);
        Assert.Equal(["Microsoft Teams"], started);
        Assert.Equal(["Microsoft Teams"], inProgress);
    }

    [Fact]
    public void A_meeting_window_without_sound_has_not_started_but_is_not_over()
    {
        // the pre-join screen, or a call where nobody speaks yet
        var (started, inProgress) = Presence().Update(None, true, false, true, T0);
        Assert.Empty(started);
        Assert.Equal(["Microsoft Teams"], inProgress);
    }

    [Fact]
    public void Teams_sound_without_a_meeting_window_is_no_meeting()
    {
        // a notification, a video in a chat
        var (started, inProgress) = Presence().Update(None, false, true, false, T0);
        Assert.Empty(started);
        Assert.Empty(inProgress);
    }

    [Fact]
    public void A_pause_in_the_talk_keeps_the_meeting_started()
    {
        var p = Presence();
        p.Update(None, true, true, true, T0);
        Assert.NotEmpty(p.Update(None, true, false, true, T0.AddSeconds(8)).Started);
        Assert.Empty(p.Update(None, true, false, true, T0.AddSeconds(12)).Started);
    }

    [Fact]
    public void The_microphone_counts_on_its_own()
    {
        var (started, inProgress) = Presence().Update(new HashSet<string> { "Zoom" }, false, false, false, T0);
        Assert.Equal(["Zoom"], started);
        Assert.Equal(["Zoom"], inProgress);
    }

    [Fact]
    public void Closing_the_meeting_window_ends_a_listen_only_meeting()
    {
        var p = Presence();
        var end = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        Assert.Null(end.Update(p.Update(None, true, true, true, T0).InProgress, T0));
        Assert.Null(end.Update(p.Update(None, false, false, false, T0.AddSeconds(2)).InProgress, T0.AddSeconds(2)));
        Assert.Equal(["Microsoft Teams"], end.Update(p.Update(None, false, false, false, T0.AddSeconds(23)).InProgress, T0.AddSeconds(23)));
    }

    [Fact]
    public void Leaving_ends_a_listen_only_meeting_even_when_Teams_keeps_its_window()
    {
        var p = Presence();
        var end = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        Assert.Null(end.Update(p.Update(None, true, true, true, T0).InProgress, T0));
        // left: the window stays (the call's end screen), its audio stream closes
        Assert.NotEmpty(p.Update(None, true, false, false, T0.AddSeconds(4)).InProgress); // a moment's gap is not the end
        Assert.Empty(p.Update(None, true, false, false, T0.AddSeconds(12)).InProgress);
        Assert.Null(end.Update(p.Update(None, true, false, false, T0.AddSeconds(14)).InProgress, T0.AddSeconds(14)));
        Assert.Equal(["Microsoft Teams"], end.Update(p.Update(None, true, false, false, T0.AddSeconds(35)).InProgress, T0.AddSeconds(35)));
    }

    [Fact]
    public void A_silent_call_and_an_unreadable_stream_go_on()
    {
        var p = Presence();
        p.Update(None, true, true, true, T0);
        Assert.NotEmpty(p.Update(None, true, false, true, T0.AddMinutes(5)).InProgress); // nobody talks for minutes
        Assert.NotEmpty(p.Update(None, true, false, null, T0.AddMinutes(10)).InProgress); // the sessions could not be read
    }
}
