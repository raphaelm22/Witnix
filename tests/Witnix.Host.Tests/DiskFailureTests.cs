using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// What the Host says, and saves, of a recording whose disk stops taking the audio.
public sealed class DiskFailureTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-disk-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;
    readonly Mic mic = new();
    TimeSpan passed; // moved by hand: audio here comes faster than the clock

    public DiskFailureTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) 
        {
            CaptureSources = () => (null, [mic]),
            Clocks = new Clocks(() => DateTime.UtcNow + passed, () => passed),
        };
        core.CloseLimit = TimeSpan.FromMilliseconds(200);
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") }, General = { MinRecordingLength = 0, AutoTranscribe = false } });
    }

    public void Dispose()
    {
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    async Task Until(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20, Ct);
            core.RefreshSilentWarning(); // as the Host does every second
        }
    }

    [Fact]
    public async Task A_track_that_cannot_be_written_is_reported_and_saved_as_long_as_it_is()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "file region locks");
        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
        var dir = core.State.RecordingDirectory!;
        var path = Path.Combine(dir, RecordingCapture.MicFile);
        mic.Emit(1);
        await Until(() => new FileInfo(path).Length > 30_000);

        using var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var at = other.Length + 100_000;
        if (OperatingSystem.IsWindows()) other.Lock(at, 1L << 30);
        mic.Emit(10);
        await Until(() => core.State.DiskWrite == DiskWrite.Retrying);
        passed = TimeSpan.FromMinutes(1); // the recording goes on, by the clock
        await core.StopRecordingAsync();
        if (OperatingSystem.IsWindows()) other.Unlock(at, 1L << 30);

        Assert.Equal(DiskWrite.Lost, core.State.DiskWrite);
        var onDisk = (new FileInfo(path).Length - 44) / 2.0 / AudioFile.SpeechRate;
        Assert.Equal(onDisk, new RecordingFolder(dir).ReadMetadata()!.Duration.GetValueOrDefault(), 2);
        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
        Assert.Equal(DiskWrite.Ok, core.State.DiskWrite);
        await core.StopRecordingAsync();
    }

    /// A recording whose writes are refused from here on, until the handle's region is unlocked.
    async Task<(string Path, FileStream Other, long At)> FailingRecordingAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "file region locks");
        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
        var path = Path.Combine(core.State.RecordingDirectory!, RecordingCapture.MicFile);
        mic.Emit(1);
        await Until(() => new FileInfo(path).Length > 30_000);
        var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var at = other.Length + 100_000;
        if (OperatingSystem.IsWindows()) other.Lock(at, 1L << 30);
        mic.Emit(10);
        await Until(() => core.State.DiskWrite == DiskWrite.Retrying);
        return (path, other, at);
    }

    [Fact]
    public async Task A_stop_waits_for_a_file_about_to_be_free()
    {
        core.CloseLimit = TimeSpan.FromHours(1);
        var (path, other, at) = await FailingRecordingAsync();
        using var _ = other;

        var stopping = core.StopRecordingAsync();
        await Task.Delay(100, Ct);
        Assert.False(stopping.IsCompleted);
        if (OperatingSystem.IsWindows()) other.Unlock(at, 1L << 30);
        await stopping;

        Assert.Equal(DiskWrite.Ok, core.State.DiskWrite);
        Assert.Equal(44 + 11 * 2L * AudioFile.SpeechRate, new FileInfo(path).Length);
    }

    [Fact]
    public async Task Quitting_cuts_short_a_stop_waiting_for_the_disk()
    {
        core.CloseLimit = TimeSpan.FromHours(1);
        core.ShutdownCloseLimit = TimeSpan.FromMilliseconds(100);
        var (_, other, _) = await FailingRecordingAsync();
        using var held = other;

        var stopping = core.StopRecordingAsync();
        await core.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await stopping;

        Assert.True(exit.IsCancellationRequested);
        Assert.Equal(DiskWrite.Lost, core.State.DiskWrite);
    }

    sealed class Mic : ICaptureSource
    {
        public string Name => "fake mic";
        public int SampleRate => AudioFile.SpeechRate;
        public event Action<float[]>? Samples;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public void Emit(int seconds)
        {
            for (var i = 0; i < seconds; i++) Samples?.Invoke(Enumerable.Repeat(0.3f, AudioFile.SpeechRate).ToArray());
        }
    }
}
