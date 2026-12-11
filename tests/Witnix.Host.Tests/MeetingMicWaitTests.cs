using Witnix.Host;
using Xunit;

namespace Witnix.Host.Tests;

public sealed class MeetingMicWaitTests
{
    static readonly DateTime T0 = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Recording_waits_for_the_app_to_take_the_microphone()
    {
        var wait = new MeetingMicWait(TimeSpan.FromSeconds(20));
        Assert.False(wait.Ready(false, T0));
        Assert.False(wait.Ready(false, T0.AddSeconds(10)));
        Assert.True(wait.Ready(true, T0.AddSeconds(12)));
    }

    [Fact]
    public void A_meeting_that_never_takes_the_microphone_is_recorded_after_the_limit()
    {
        var wait = new MeetingMicWait(TimeSpan.FromSeconds(20));
        Assert.False(wait.Ready(false, T0));
        Assert.False(wait.Ready(false, T0.AddSeconds(19)));
        Assert.True(wait.Ready(false, T0.AddSeconds(20)));
    }

    [Fact]
    public void An_app_already_on_the_microphone_starts_at_once()
        => Assert.True(new MeetingMicWait(TimeSpan.FromSeconds(20)).Ready(true, T0));
}
