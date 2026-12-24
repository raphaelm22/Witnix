namespace Witnix.Audio.Tests;

public class StreamHealthTests
{
    TimeSpan now = TimeSpan.FromHours(1);

    StreamHealth Health(bool loopback) => new(loopback, () => now);

    void Pass(double seconds) => now += TimeSpan.FromSeconds(seconds);

    [Fact]
    public void A_loopback_with_nothing_playing_is_left_alone()
    {
        var h = Health(loopback: true);
        Pass(3600);
        Assert.False(h.Stalled);
        Assert.False(h.TakeReopen());
    }

    [Fact]
    public void A_loopback_that_ended_is_reopened_every_two_seconds_until_it_works()
    {
        var h = Health(loopback: true);
        h.Ended();
        Assert.True(h.Stalled);
        Assert.True(h.TakeReopen());
        h.Opening();
        h.Ended(); // it failed
        Assert.True(h.Stalled);
        Pass(1.9);
        Assert.False(h.TakeReopen());
        Pass(0.1);
        Assert.True(h.TakeReopen());
        h.Opening(); // it worked
        Assert.False(h.Stalled);
        Pass(60);
        Assert.False(h.TakeReopen());
    }

    [Fact]
    public void A_microphone_that_goes_quiet_is_reopened()
    {
        var h = Health(loopback: false);
        Pass(3);
        Assert.False(h.TakeReopen());
        Pass(0.1);
        Assert.True(h.TakeReopen());
        h.Opening();
        Assert.False(h.Stalled);
        h.Packet();
        Assert.Equal(TimeSpan.Zero, h.Quiet);
    }
}

public class SilenceTests
{
    [Fact]
    public void A_long_gap_comes_in_blocks_of_at_most_a_second()
    {
        var blocks = new List<int>();
        Silence.Emit(48000 * 3 + 10, 48000, b => blocks.Add(b.Length));
        Assert.Equal([48000, 48000, 48000, 10], blocks);
        Silence.Emit(-5, 48000, _ => Assert.Fail("no gap"));
    }
}

public class SuspendDetectorTests
{
    DateTime wall = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    TimeSpan awake = TimeSpan.FromHours(5);

    [Fact]
    public void Only_time_the_computer_was_not_awake_counts()
    {
        var d = new SuspendDetector(() => wall, () => awake);
        wall += TimeSpan.FromMinutes(1);
        awake += TimeSpan.FromMinutes(1); // a busy machine, a late timer
        Assert.Equal(TimeSpan.Zero, d.Check());
        wall += TimeSpan.FromHours(8) + TimeSpan.FromSeconds(1);
        awake += TimeSpan.FromSeconds(1);
        Assert.Equal(TimeSpan.FromHours(8), d.Check());
        Assert.Equal(TimeSpan.Zero, d.Check());
        wall -= TimeSpan.FromHours(1); // the clock was set back
        Assert.Equal(TimeSpan.Zero, d.Check());
    }

    [Fact]
    public void The_awake_clock_goes_on()
    {
        var a = AwakeClock.Now;
        Assert.True(a > TimeSpan.Zero);
        Assert.True(AwakeClock.Now >= a);
    }
}
