using Witnix.App.ViewModels;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// When the floating recording bar shows.
public class FloatingBarStateTests
{
    readonly FloatingBarState state = new();
    readonly LiveSession live = new("recording_1");

    [Fact]
    public void It_shows_while_recording_with_the_window_away()
    {
        Assert.True(state.Shows(enabled: true, live, windowAway: true, noticeShown: false));
    }

    [Theory]
    [InlineData(false, true, false)] // turned off in the settings
    [InlineData(true, false, false)] // the window is on screen
    [InlineData(true, true, true)] // "recording started" is still up
    public void It_stays_away_otherwise(bool enabled, bool windowAway, bool noticeShown) =>
        Assert.False(state.Shows(enabled, live, windowAway, noticeShown));

    [Fact]
    public void It_goes_when_the_recording_stops()
    {
        Assert.False(state.Shows(true, null, true, false));
        live.Stopping = true;
        Assert.False(state.Shows(true, live, true, false));
        live.Stopping = false;
        live.IsRecording = false;
        Assert.False(state.Shows(true, live, true, false));
    }

    [Fact]
    public void Hiding_it_lasts_for_that_recording_only()
    {
        state.Hide(live);
        Assert.True(state.IsHidden(live));
        Assert.False(state.Shows(true, live, true, false));
        Assert.True(state.Shows(true, new LiveSession("recording_1"), true, false)); // continued later
        state.Unhide();
        Assert.True(state.Shows(true, live, true, false));
        Assert.False(state.IsHidden(null));
    }

    [Fact]
    public void It_is_on_unless_turned_off() => Assert.True(new UiSettings().FloatingBar);
}
