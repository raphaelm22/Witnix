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

public class SlowOpeningTests
{
    [Fact]
    public void A_device_still_opening_is_not_opened_again_and_then_has_time_to_deliver()
    {
        var now = TimeSpan.FromHours(1);
        var h = new StreamHealth(loopback: false, () => now);
        now += TimeSpan.FromSeconds(4);
        Assert.True(h.TakeReopen());
        h.Opening();
        now += TimeSpan.FromSeconds(10); // a slow driver
        Assert.False(h.TakeReopen());
        h.Opened();
        Assert.False(h.Stalled);
        now += TimeSpan.FromSeconds(3.1);
        Assert.True(h.TakeReopen());
    }
}

public class OutputChoiceTests
{
    [Fact]
    public void A_chosen_output_that_is_away_gives_way_to_the_default_of_the_moment()
    {
        var active = true;
        var def = "speakers";
        string? Want() => DeviceChoice.Output("headset", _ => active, () => def);
        Assert.Equal("headset", Want());
        active = false;
        Assert.Equal("speakers", Want());
        def = "monitor";
        Assert.Equal("monitor", Want());
        active = true;
        Assert.Equal("headset", Want());
    }
}

public class KeptStreamsTests
{
    TimeSpan now = TimeSpan.FromHours(1);

    sealed class Stream(Action ended) : IDisposable
    {
        public Action End => ended;
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void A_stream_that_ended_is_opened_again_until_it_works()
    {
        var opened = new List<Stream>();
        var refuse = false;
        using var streams = new KeptStreams<Stream>(() => now, (_, ended) =>
        {
            if (refuse) throw new InvalidOperationException("not yet");
            opened.Add(new Stream(ended));
            return opened[^1];
        });
        streams.Add(1);
        streams.Add(2);
        now += TimeSpan.FromHours(1); // nothing playing is normal
        streams.Check();
        Assert.False(streams.Stalled);
        Assert.Equal(2, opened.Count);

        refuse = true;
        opened[0].End();
        Assert.True(streams.Stalled);
        streams.Check();
        Assert.True(opened[0].Disposed);
        Assert.True(streams.Stalled);

        refuse = false;
        now += TimeSpan.FromSeconds(2);
        streams.Check();
        Assert.False(streams.Stalled);
        Assert.Equal(3, opened.Count);
        opened[0].End(); // the old stream's end says nothing about the new one
        Assert.False(streams.Stalled);
        Assert.False(opened[1].Disposed);
    }

    [Fact]
    public void Nothing_is_opened_once_stopped()
    {
        var opened = new List<Stream>();
        var streams = new KeptStreams<Stream>(() => now, (_, ended) =>
        {
            opened.Add(new Stream(ended));
            return opened[^1];
        });
        streams.Add(1);
        var stopped = 0;
        streams.Stop(_ => stopped++);
        opened[0].End();
        now += TimeSpan.FromSeconds(5);
        streams.Check();
        Assert.Single(opened);
        Assert.Equal(1, stopped);
        streams.Dispose();
        Assert.True(opened[0].Disposed);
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
