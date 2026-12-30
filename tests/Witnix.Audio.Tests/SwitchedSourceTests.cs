namespace Witnix.Audio.Tests;

public sealed class SwitchedSourceTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("switched_").FullName;
    TimeSpan now = TimeSpan.FromHours(1);
    readonly List<float> heard = [];
    readonly SwitchedSource source;

    public SwitchedSourceTests()
    {
        source = new SwitchedSource(() => now);
        source.Samples += heard.AddRange;
    }

    public void Dispose() => Directory.Delete(dir, recursive: true);

    sealed class Device(int rate, Func<TimeSpan> now) : ICaptureSource
    {
        TimeSpan last;
        public string Name => "device";
        public string? DeviceId => "id";
        public int SampleRate => rate;
        public bool Stalled { get; set; }
        public bool Stopped, Disposed, Refuses;
        public event Action<float[]>? Samples;
        public void Start()
        {
            if (Refuses) throw new InvalidOperationException("no");
            last = now();
        }
        /// Everything since the start, or since the last packet.
        public void Deliver()
        {
            var frames = (int)Math.Round((now() - last).TotalSeconds * rate);
            last = now();
            Samples?.Invoke(Enumerable.Repeat(0.5f, frames).ToArray());
        }
        public void Stop() => Stopped = true;
        public void Dispose() => Disposed = true;
    }

    void Pass(double seconds) => now += TimeSpan.FromSeconds(seconds);
    double Seconds => heard.Count / (double)source.SampleRate;

    [Fact]
    public void Closed_it_delivers_silence_by_the_clock_and_is_not_stalled()
    {
        source.Start();
        Pass(10);
        source.Tick();
        Assert.Equal(9.8, Seconds, 3);
        Assert.All(heard, x => Assert.Equal(0, x));
        Assert.False(source.Stalled);
        Assert.Null(source.DeviceId);
        source.Stop();
        Assert.Equal(10, Seconds, 3);
    }

    [Fact]
    public void Opened_and_closed_three_times_the_track_keeps_the_time()
    {
        source.Start();
        for (var i = 0; i < 3; i++)
        {
            Pass(2.03);
            source.Tick();
            var device = new Device(i == 1 ? 16000 : 44100, () => now);
            source.Open(() => device);
            Assert.Equal("id", source.DeviceId);
            for (var p = 0; p < 40; p++) { Pass(0.05); device.Deliver(); }
            Assert.InRange(Seconds - (now - TimeSpan.FromHours(1)).TotalSeconds, -0.1, 0.1);
            source.Close();
            Assert.True(device.Stopped && device.Disposed);
        }
        Pass(1);
        source.Stop();
        Assert.InRange(Seconds - (now - TimeSpan.FromHours(1)).TotalSeconds, -0.1, 0.1);
    }

    [Fact]
    public void What_a_closed_device_still_delivers_is_dropped()
    {
        source.Start();
        var device = new Device(48000, () => now);
        source.Open(() => device);
        source.Close();
        Pass(1);
        device.Deliver();
        Assert.Empty(heard);
    }

    [Fact]
    public void A_device_that_does_not_open_is_stalled_and_leaves_silence()
    {
        source.Start();
        Assert.False(source.Open(() => new Device(48000, () => now) { Refuses = true }));
        Assert.True(source.Stalled);
        Pass(1);
        source.Tick();
        Assert.Equal(0.8, Seconds, 3);
        source.Close();
        Assert.False(source.Stalled);
    }

    [Fact]
    public void Nothing_is_opened_after_it_stopped()
    {
        source.Start();
        source.Stop();
        Assert.False(source.Open(() => throw new Xunit.Sdk.XunitException("opened")));
    }

    [Fact]
    public async Task A_stop_does_not_wait_for_a_device_that_is_slow_to_open()
    {
        using ManualResetEventSlim opening = new(), letGo = new();
        var device = new Device(48000, () => now);
        var ct = TestContext.Current.CancellationToken;
        source.Start();
        var open = Task.Run(() => source.Open(() =>
        {
            opening.Set();
            letGo.Wait(TimeSpan.FromSeconds(30), ct);
            return device;
        }), ct);
        Assert.True(opening.Wait(TimeSpan.FromSeconds(10), ct));

        await Task.Run(source.Stop, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);

        letGo.Set();
        Assert.False(await open);
        Assert.True(device.Stopped && device.Disposed);
        Assert.Null(source.DeviceId);
    }

    [Fact]
    public async Task A_recording_keeps_its_tracks_aligned_with_the_microphone_closed()
    {
        var system = new Device(48000, () => now);
        var capture = new RecordingCapture(dir);
        capture.Start(system, [source]);
        for (var i = 0; i < 3; i++)
        {
            var device = new Device(16000, () => now);
            Pass(1);
            system.Deliver();
            source.Open(() => device);
            Pass(1);
            system.Deliver();
            device.Deliver();
            source.Close();
        }

        var files = await capture.StopAsync();

        var mic = WavJoiner.Frames(files["mic"]);
        Assert.InRange((mic - WavJoiner.Frames(files["system"])) / (double)AudioFile.SpeechRate, -0.1, 0.1);
    }

    [Fact]
    public async Task Pauses_and_a_suspension_with_the_microphone_closing_and_opening_leave_the_tracks_aligned()
    {
        var system = new Device(48000, () => now);
        var capture = new RecordingCapture(dir);
        capture.Start(system, [source]);
        void Run(double seconds)
        {
            Pass(seconds);
            source.Tick();
            system.Deliver();
        }
        for (var i = 0; i < 3; i++)
        {
            var device = new Device(16000, () => now);
            source.Open(() => device);
            Run(1);
            device.Deliver();
            capture.SetPaused(true);
            source.Close(); // closes in the pause
            Run(1);
            Pass(0.24); // the next tick is about to come
            system.Deliver();
            capture.SetPaused(false);
            Run(1);
        }
        // the computer suspended with it closed: the awake clock stood still
        Run(1);

        var files = await capture.StopAsync();

        var difference = (WavJoiner.Frames(files["mic"]) - WavJoiner.Frames(files["system"])) / (double)AudioFile.SpeechRate;
        Assert.InRange(difference, -0.1, 0.1);
    }

    [Fact]
    public void What_the_open_device_delivers_is_told_apart_from_nothing_and_from_zeros()
    {
        source.Start();
        Assert.Null(source.Delivered);
        ManualDevice device = new();
        Assert.True(source.Open(() => device));
        Pass(1);
        Assert.Equal(new Delivered(TimeSpan.FromSeconds(1), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 0), source.Delivered);
        device.Send(0);
        Pass(1);
        Assert.Equal(new Delivered(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 0), source.Delivered);
        device.Send(-0.25f);
        Assert.Equal(new Delivered(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.Zero, TimeSpan.Zero, 0.25f), source.Delivered);

        Assert.True(source.Open(() => new ManualDevice())); // another one starts from nothing
        Assert.Equal(new Delivered(TimeSpan.Zero, null, TimeSpan.Zero, TimeSpan.Zero, 0), source.Delivered);
        source.Close();
        Assert.Null(source.Delivered);
    }

    sealed class ManualDevice : ICaptureSource
    {
        public string Name => "manual";
        public string? DeviceId => "manual";
        public int SampleRate => 48000;
        public bool Stalled => false;
        public event Action<float[]>? Samples;
        public void Send(float value) => Samples?.Invoke([value, 0, 0]);
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
