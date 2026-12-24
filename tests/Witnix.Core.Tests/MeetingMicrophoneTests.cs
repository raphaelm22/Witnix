using Witnix.Core.Meetings;

namespace Witnix.Core.Tests;

public sealed class TeamsCallBegunTests
{
    static readonly DateTime T0 = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    readonly TeamsCallBegun call = new(TeamsCallBegun.DefaultUnrecognized);

    bool At(double seconds, bool window, bool? stream) => call.Update(window, stream, T0.AddSeconds(seconds));

    [Fact]
    public void The_pre_join_screen_is_never_a_call()
    {
        foreach (var s in new[] { 0, 4, 20, 3600 })
            Assert.False(At(s, window: false, stream: false));
    }

    [Fact]
    public void A_window_with_call_controls_is_a_call_at_once() => Assert.True(At(0, window: true, stream: false));

    [Fact]
    public void Call_audio_open_without_a_recognized_window_is_a_call_after_20_seconds()
    {
        Assert.False(At(0, false, true));
        Assert.False(At(19, false, true));
        Assert.True(At(20, false, true));
    }

    [Fact]
    public void Call_audio_that_closes_starts_the_count_again()
    {
        At(0, false, true);
        At(10, false, false);
        Assert.False(At(12, false, true));
        Assert.False(At(31, false, true));
        Assert.True(At(32, false, true));
    }

    [Fact]
    public void Audio_that_cannot_be_read_does_not_stop_the_count()
    {
        At(31, false, true);
        At(40, false, null);
        Assert.True(At(51, false, null));
    }

    [Fact]
    public void Audio_that_can_never_be_read_still_starts_the_recording_after_20_seconds()
    {
        Assert.False(At(0, false, null));
        Assert.False(At(19, false, null));
        Assert.True(At(20, false, null));
    }

    [Fact]
    public void Audio_that_cannot_be_read_after_none_was_open_does_not_count()
    {
        At(0, false, false);
        At(10, false, null);
        Assert.False(At(40, false, null));
    }
}

public sealed class MeetingMicRuleTests
{
    static readonly DateTime T0 = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    readonly MeetingMicRule rule = new(MeetingMicRule.DefaultHold, MeetingMicRule.DefaultAgain);

    string? At(double seconds, params string[] held) => rule.Update(held, T0.AddSeconds(seconds));

    [Fact]
    public void Nothing_is_opened_while_the_app_has_no_microphone()
    {
        Assert.Null(At(0));
        Assert.Null(At(3600));
    }

    [Fact]
    public void The_apps_microphone_is_opened_once_held_for_3_seconds_in_a_row()
    {
        Assert.Null(At(0, "usb"));
        Assert.Null(At(2.9, "usb"));
        Assert.Equal("usb", At(3, "usb"));
    }

    [Fact]
    public void A_release_closes_at_once_and_a_device_held_before_is_taken_back_after_1_second()
    {
        At(0, "usb");
        At(3, "usb");
        Assert.Null(At(4));
        Assert.Null(At(4.5, "usb"));
        Assert.Null(At(5.4, "usb"));
        Assert.Equal("usb", At(5.5, "usb"));
    }

    [Fact]
    public void A_reading_that_failed_keeps_what_there_was()
    {
        Assert.Null(rule.Update(null, T0));
        At(0, "usb");
        Assert.Equal("usb", At(3, "usb"));
        Assert.Equal("usb", rule.Update(null, T0.AddSeconds(4)));
        Assert.Equal("usb", At(5, "usb"));
    }

    [Fact]
    public void Readings_that_go_on_failing_do_not_keep_the_microphone()
    {
        At(0, "usb");
        Assert.Equal("usb", At(3, "usb"));
        Assert.Equal("usb", rule.Update(null, T0.AddSeconds(4)));
        Assert.Equal("usb", rule.Update(null, T0.AddSeconds(5.5)));
        Assert.Null(rule.Update(null, T0.AddSeconds(6)));
        Assert.False(rule.Waiting);
        Assert.Null(At(7, "usb"));
        Assert.True(rule.Waiting);
        Assert.Equal("usb", At(8, "usb"));
    }

    [Fact]
    public void Another_device_is_followed_after_the_app_has_held_it()
    {
        At(0, "usb");
        At(3, "usb");
        Assert.Null(At(5, "headset"));
        Assert.Equal("headset", At(8, "headset"));
    }

    [Fact]
    public void The_device_in_use_is_kept_while_the_app_still_holds_it()
    {
        At(0, "usb");
        At(3, "usb");
        Assert.Equal("usb", At(10, "headset", "usb"));
        Assert.Equal("usb", At(20, "headset", "usb"));
    }
}

public sealed class MeetingMuteTests
{
    static readonly DateTime T0 = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);

    static MuteButton Button(string? name = null, int? toggle = null) => new(name, toggle, null, null);

    [Theory]
    [InlineData("Mute mic (Ctrl+Shift+M)", null, false)]
    [InlineData("Unmute mic (Ctrl+Shift+M)", null, true)]
    [InlineData("unmute", null, true)]
    [InlineData("Desativar mudo (Ctrl+Shift+M)", null, true)]
    [InlineData("Ativar mudo (Ctrl+Shift+M)", null, false)]
    [InlineData("Ativar o microfone", null, true)]
    [InlineData("Desativar microfone", null, false)]
    [InlineData("Ativar o som", null, true)]
    [InlineData("Desativar o som", null, false)]
    [InlineData("Mudo", null, null)] // the state or the action?
    [InlineData("Microfone", null, null)]
    [InlineData(null, null, null)]
    [InlineData("Micrófono", 0, null)] // what the toggle means is not known
    [InlineData("Micrófono", 1, null)]
    [InlineData("Unmute mic", 1, true)]
    [InlineData("Mute mic", 0, false)]
    public void The_button_says_whether_the_call_is_muted(string? name, int? toggle, bool? muted) =>
        Assert.Equal(muted, MeetingMute.Muted(Button(name, toggle)));

    [Theory]
    [InlineData(new[] { "Unmute mic", "Mute mic" }, false)]
    [InlineData(new[] { "Unmute mic", "Unmute mic" }, true)]
    [InlineData(new[] { "Unmute mic", "Micrófono" }, null)]
    [InlineData(new[] { "Mute mic", "Micrófono" }, false)]
    public void With_several_calls_it_is_muted_only_when_all_say_so(string[] names, bool? muted) =>
        Assert.Equal(muted, MeetingMute.Muted(MeetingMute.Overall(names.Select(n => Button(n)).ToList())!.Value));

    [Fact]
    public void No_button_read_says_nothing() => Assert.Null(MeetingMute.Overall([]));

    [Fact]
    public void The_last_reading_holds_for_10_seconds_then_the_state_is_unknown()
    {
        var mute = new MeetingMute(MeetingMute.DefaultHold);
        Assert.Null(mute.Update(null, T0));
        Assert.True(mute.Update(true, T0.AddSeconds(1)));
        Assert.True(mute.Update(null, T0.AddSeconds(11)));
        Assert.Null(mute.Update(null, T0.AddSeconds(11.1)));
        Assert.False(mute.Update(false, T0.AddSeconds(12)));
    }
}
