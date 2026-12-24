namespace Witnix.Audio.Tests;

/// A disk that stops taking a track's audio. Another handle's lock over a region of the file
/// refuses writes there, as a full disk does (Windows only).
public sealed class WriteFailureTests : IDisposable
{
    const int Rate = 16000, Header = 44, Block = Rate * 2;
    static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(20);

    readonly string dir = Directory.CreateTempSubdirectory("tt-full-").FullName;
    string Track => Path.Combine(dir, "mic.wav");

    public void Dispose() => Directory.Delete(dir, recursive: true);

    static float[] Second(float value) => Enumerable.Repeat(value, Rate).ToArray();

    ChunkWriter Writer(double backlogSeconds = 300)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "file region locks");
        return new ChunkWriter(Track, Rate, keepTrying: true) { RetryDelay = Retry, MaxBacklog = TimeSpan.FromSeconds(backlogSeconds) };
    }

    static async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    /// Refuses writes in the region until disposed.
    sealed class Refusal : IDisposable
    {
        readonly FileStream file;
        readonly long from, length;

        public Refusal(string path, long from, long length)
        {
            (this.from, this.length) = (from, length);
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (OperatingSystem.IsWindows()) file.Lock(from, length);
        }

        public void Dispose()
        {
            if (OperatingSystem.IsWindows()) file.Unlock(from, length);
            file.Dispose();
        }
    }

    async Task<ChunkWriter> FailingAfterOneSecond(ChunkWriter w, List<IDisposable> locks)
    {
        w.Put(Second(0.25f));
        await Until(() => w.FramesWritten == Rate);
        locks.Add(new Refusal(Track, Header + Block + 1000, 1L << 30)); // the next block is written by halves at most
        w.Put(Second(0.5f));
        await Until(() => w.Failing);
        return w;
    }

    float[] OnDisk() => AudioFile.ReadWav(Track).Samples;

    [Fact]
    public async Task Audio_waits_for_the_disk_and_none_of_it_is_lost()
    {
        var locks = new List<IDisposable>();
        var w = await FailingAfterOneSecond(Writer(), locks);
        w.Put(Second(0.75f));
        locks[0].Dispose();
        await Until(() => w.FramesWritten == 3 * Rate);
        Assert.False(w.Failing);
        Assert.False(w.Lost);
        await w.DisposeAsync();
        var samples = OnDisk();
        Assert.Equal(3 * Rate, samples.Length);
        Assert.Equal([0.25f, 0.5f, 0.75f], new[] { samples[0], samples[Rate], samples[2 * Rate] }.Select(x => MathF.Round(x, 2)));
    }

    [Fact]
    public async Task Past_the_backlog_the_track_is_given_up_and_stays_valid()
    {
        var locks = new List<IDisposable>();
        var w = await FailingAfterOneSecond(Writer(backlogSeconds: 3), locks);
        for (var i = 0; i < 10; i++) w.Put(Second(0.75f));
        await Until(() => w.Lost);
        Assert.False(w.Failing);
        locks[0].Dispose(); // the disk is back, too late
        w.Put(Second(0.75f));
        await w.DisposeAsync();
        Assert.Equal(Rate, OnDisk().Length);
        Assert.Equal(Header + Block, new FileInfo(Track).Length);
        Assert.Equal(13 * Rate, w.FramesCaptured);
    }

    [Fact]
    public async Task Closing_while_it_fails_keeps_what_is_on_disk_and_closes_the_file()
    {
        var locks = new List<IDisposable>();
        var w = await FailingAfterOneSecond(Writer(), locks);
        using var giveUp = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await w.CloseAsync(giveUp.Token);
        locks[0].Dispose();
        Assert.True(w.Lost);
        Assert.Equal(Rate, OnDisk().Length);
        using var alone = new FileStream(Track, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task A_header_that_cannot_be_updated_is_tried_again()
    {
        var w = Writer();
        using (new Refusal(Track, 0, Header))
        {
            w.Put(Second(0.25f));
            await Until(() => w.FramesWritten == Rate);
            await Task.Delay(ChunkWriter.FlushInterval + TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
            w.Put(Second(0.25f)); // wakes the writer, which sees the header is due
            await Until(() => w.Failing);
        }
        await Until(() => !w.Failing);
        await w.DisposeAsync();
        Assert.False(w.Lost);
        Assert.Equal(2 * Rate, OnDisk().Length);
    }

    [Fact]
    public async Task Closing_while_it_fails_waits_for_the_file_to_be_free_again()
    {
        var locks = new List<IDisposable>();
        var w = await FailingAfterOneSecond(Writer(), locks);
        w.Put(Second(0.75f));
        var closing = w.DisposeAsync().AsTask();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted);
        locks[0].Dispose();
        await closing;
        Assert.False(w.Lost);
        Assert.Equal(3 * Rate, OnDisk().Length);
    }

    [Fact]
    public async Task A_refused_final_header_loses_no_audio()
    {
        var w = Writer();
        w.Put(Second(0.25f));
        await Until(() => w.FramesWritten == Rate);
        using (new Refusal(Track, 0, Header))
        {
            using var giveUp = new CancellationTokenSource();
            await giveUp.CancelAsync();
            await w.CloseAsync(giveUp.Token);
        }
        Assert.False(w.Lost);
        Assert.Equal(Header + Block, new FileInfo(Track).Length);
    }

    /// As a drive that drops and comes back: the writer's handle goes on refusing (it is left on
    /// the old file, locked), and `put` leaves at the path what there is to open.
    async Task<(ChunkWriter Writer, IDisposable Lock)> HandleGoneStale(Action<string> put)
    {
        var locks = new List<IDisposable>();
        var w = Writer();
        w.Put(Second(0.25f));
        await Until(() => w.FramesWritten == Rate);
        var bytes = new byte[Header + Block];
        using (var reading = new FileStream(Track, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) reading.ReadExactly(bytes);
        locks.Add(new Refusal(Track, Header + Block, 1L << 30));
        File.Move(Track, Track + ".old");
        File.WriteAllBytes(Track + ".copy", bytes);
        w.Put(Second(0.5f));
        await Until(() => w.Failing);
        put(Track + ".copy");
        return (w, locks[0]);
    }

    [Fact]
    public async Task A_handle_that_went_bad_is_opened_again_and_nothing_is_lost()
    {
        var (w, held) = await HandleGoneStale(copy => File.Move(copy, Track));
        using var _ = held;
        await Until(() => w.FramesWritten == 2 * Rate);
        await w.DisposeAsync();
        Assert.False(w.Lost);
        var samples = OnDisk();
        Assert.Equal(2 * Rate, samples.Length);
        Assert.Equal([0.25f, 0.5f], new[] { samples[0], samples[Rate] }.Select(x => MathF.Round(x, 2)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Header + 10)]
    public async Task A_file_that_is_gone_or_shorter_is_not_written_over(int? length)
    {
        var (w, held) = await HandleGoneStale(copy =>
        {
            if (length is { } n) File.WriteAllBytes(Track, File.ReadAllBytes(copy)[..n]);
        });
        using var _ = held;
        await Task.Delay(Retry * 15, TestContext.Current.CancellationToken);
        Assert.True(w.Failing);
        using var giveUp = new CancellationTokenSource();
        await giveUp.CancelAsync();
        await w.CloseAsync(giveUp.Token);
        Assert.True(w.Lost);
        Assert.Equal(length, File.Exists(Track) ? (int)new FileInfo(Track).Length : null);
    }

    sealed class Source : ICaptureSource
    {
        public volatile bool Stopped;
        public string Name => "fake";
        public int SampleRate => Rate;
        public event Action<float[]>? Samples;
        public void Start() => Samples?.Invoke(Second(0.25f));
        public void Play() => Samples?.Invoke(Second(0.5f));
        public void Stop() => Stopped = true;
        public void Dispose() { }
    }

    [Fact]
    public async Task The_tracks_close_together_so_their_waits_do_not_add_up()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "file region locks");
        var (system, mic) = (new Source(), new Source());
        var capture = new RecordingCapture(dir);
        capture.Start(system, [mic]);
        await Until(() => capture.Tracks.All(t => t.Writer.FramesWritten >= Rate));
        var locks = capture.Tracks.Select(t => new Refusal(t.Writer.Path, new FileInfo(t.Writer.Path).Length, 1L << 30)).ToList();
        system.Play();
        mic.Play();
        using var giveUp = new CancellationTokenSource();

        capture.GiveUp = giveUp.Token;

        var stopping = capture.StopAsync();

        Assert.True(system.Stopped);
        Assert.True(mic.Stopped);
        Assert.False(stopping.IsCompleted);
        foreach (var l in locks) l.Dispose();
        await stopping;
        Assert.False(capture.AudioLost);
    }
}
