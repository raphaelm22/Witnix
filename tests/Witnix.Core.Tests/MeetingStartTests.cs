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

    [Theory]
    [InlineData("Weekly sync | Microsoft Teams", "Weekly sync")]
    [InlineData("Sprint review | Microsoft Teams (work or school)", "Sprint review")]
    [InlineData("Meeting with Ana Souza | Microsoft Teams", "Ana Souza")]
    [InlineData("“Design review” | Microsoft Teams", "Design review")]
    [InlineData("Chat | Ana Souza | Contoso | me@contoso.com | Microsoft Teams", null)]
    [InlineData("Calendar | Calendar | Contoso | me@contoso.com | Microsoft Teams", null)]
    [InlineData("Microsoft Teams", null)]
    [InlineData("Meeting compact view | Microsoft Teams", null)]
    [InlineData("Sharing control bar | Microsoft Teams", null)]
    [InlineData("", null)]
    public void Meeting_name_from_one_Teams_window_title(string title, string? expected) =>
        Assert.Equal(expected, MeetingTitle.FromTeamsWindow(title));

    // new Teams, in the shape of a real listen-only session (names replaced)
    const string Main = "Chat | Ana Souza (You) | CONTOSO | me@example.com | Microsoft Teams";
    const string Session = "Inside Contoso | Policy Awareness | Session 04 - Travel Policy | CONTOSO | me@example.com | Microsoft Teams";

    [Fact]
    public void The_organization_is_learned_from_the_main_window_and_cut_from_the_meeting()
    {
        Assert.Equal(["Inside Contoso | Policy Awareness | Session 04 - Travel Policy"],
            MeetingTitle.Meetings([Main, Session]));
    }

    [Fact]
    public void The_main_window_alone_is_no_meeting() => Assert.Empty(MeetingTitle.Meetings([Main]));

    [Fact]
    public void Without_the_main_window_only_the_account_is_cut() =>
        Assert.Equal(["Weekly sync | Contoso"], MeetingTitle.Meetings(["Weekly sync | Contoso | me@contoso.com | Microsoft Teams"]));

    [Fact]
    public void The_name_seen_most_wins()
    {
        var t = new MeetingTitleTracker();
        Assert.Null(t.Best);
        t.Sample([Main, "Weekly sync | CONTOSO | me@example.com | Microsoft Teams"]);
        t.Sample([Main, "Weekly sync | CONTOSO | me@example.com | Microsoft Teams", "Ana Souza | CONTOSO | me@example.com | Microsoft Teams"]);
        t.Sample([Main, "Weekly sync | CONTOSO | me@example.com | Microsoft Teams"]);
        Assert.Equal("Weekly sync", t.Best);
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
