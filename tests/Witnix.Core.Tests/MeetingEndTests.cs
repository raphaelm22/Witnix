using Witnix.Core.Meetings;

namespace Witnix.Core.Tests;

/// Ported from the Python app's tests/test_meeting_end.py.
public class MeetingEndTests
{
    static readonly DateTime T0 = new(2026, 10, 23, 10, 0, 0, DateTimeKind.Utc);
    static readonly HashSet<string> Teams = ["Microsoft Teams"];
    static readonly HashSet<string> None = [];

    [Theory]
    [InlineData("MSTeams_8wekyb3d8bbwe", true, "Microsoft Teams")]
    [InlineData("C:#Users#a#AppData#Local#Zoom#bin#Zoom.exe", false, "Zoom")]
    [InlineData("C:#Program Files#Google#Chrome#Application#CHROME.EXE", false, "Google Chrome")]
    [InlineData("C:#Program Files#Witnix#Witnix.Host.exe", false, null)]
    [InlineData("com.microsoft.teams2", true, "Microsoft Teams")] // macOS bundle ids
    [InlineData("us.zoom.xos", true, "Zoom")]
    [InlineData("com.google.Chrome.canary", true, null)]
    [InlineData("io.github.raphaelm22.witnix", true, null)]
    [InlineData("Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe", true, null)]
    public void Meeting_apps_by_package_or_executable(string key, bool packaged, string? expected) =>
        Assert.Equal(expected, MeetingApps.Name(key, packaged));

    [Fact]
    public void In_use_means_started_and_not_stopped()
    {
        var apps = MeetingApps.UsingMicrophone([
            new("MSTeams_x", true, 100, 0),
            new("C:#zoom.exe", false, 100, 200),   // stopped
            new("C:#slack.exe", false, 0, 0),      // never used
        ]);
        Assert.Equal(["Microsoft Teams"], apps);
    }

    [Fact]
    public void Fires_after_the_grace_period_once_then_disarms()
    {
        var w = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        Assert.Null(w.Update(Teams, T0));
        Assert.Null(w.Update(None, T0.AddSeconds(1)));
        Assert.Null(w.Update(None, T0.AddSeconds(20)));
        Assert.Equal(["Microsoft Teams"], w.Update(None, T0.AddSeconds(21)));
        Assert.False(w.Armed);
        Assert.Null(w.Update(None, T0.AddSeconds(60)));
    }

    [Fact]
    public void A_grace_changed_mid_meeting_applies_at_once()
    {
        var w = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        w.Update(Teams, T0);
        Assert.Null(w.Update(None, T0.AddSeconds(1)));
        w.Grace = TimeSpan.FromSeconds(5); // the setting changed
        Assert.Equal(["Microsoft Teams"], w.Update(None, T0.AddSeconds(6)));
    }

    [Fact]
    public void A_short_release_is_not_an_ending()
    {
        // Teams drops and retakes the microphone when the device changes
        var w = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        w.Update(Teams, T0);
        w.Update(None, T0.AddSeconds(1));
        w.Update(Teams, T0.AddSeconds(5));
        Assert.Null(w.Update(None, T0.AddSeconds(10)));
        Assert.Null(w.Update(None, T0.AddSeconds(29)));
        Assert.NotNull(w.Update(None, T0.AddSeconds(31)));
    }

    [Fact]
    public void Never_fires_without_a_meeting_app_on_the_microphone()
    {
        var w = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        for (var i = 0; i < 100; i++) Assert.Null(w.Update(None, T0.AddSeconds(i * 2)));
    }

    [Fact]
    public void Waits_for_every_app_that_was_in_the_call()
    {
        var w = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        w.Update(new HashSet<string> { "Microsoft Teams", "Google Chrome" }, T0);
        Assert.Null(w.Update(new HashSet<string> { "Google Chrome" }, T0.AddSeconds(30)));
        Assert.Null(w.Update(None, T0.AddSeconds(31)));
        Assert.Equal(["Google Chrome", "Microsoft Teams"], w.Update(None, T0.AddSeconds(52)));
    }

    [Fact]
    public void Rearms_when_an_app_takes_the_microphone_again()
    {
        var w = new MeetingEndWatcher(TimeSpan.FromSeconds(20));
        w.Update(Teams, T0);
        w.Update(None, T0.AddSeconds(1));
        Assert.NotNull(w.Update(None, T0.AddSeconds(22)));
        w.Update(Teams, T0.AddSeconds(100));
        w.Update(None, T0.AddSeconds(101));
        Assert.NotNull(w.Update(None, T0.AddSeconds(122)));
    }
}
