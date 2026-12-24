using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// What the Host does when the computer is suspended or the system audio stops while recording.
public sealed class CaptureRecoveryTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-capture-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;
    readonly Source mic = new(), system = new();
    DateTime wall = DateTime.UtcNow;
    TimeSpan awake = TimeSpan.FromHours(1);

    public CaptureRecoveryTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit)
        {
            CaptureSources = () => (system, [mic]),
            Clocks = new Clocks(() => wall, () => awake),
        };
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") }, General = { MinRecordingLength = 0, AutoTranscribe = false } });
    }

    public void Dispose()
    {
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    static readonly StartRecording Both = new(null, null, null, CaptureSystem: true);

    void Record(double seconds)
    {
        wall += TimeSpan.FromSeconds(seconds);
        awake += TimeSpan.FromSeconds(seconds);
    }

    void Suspend(TimeSpan time) => wall += time;

    async Task<RecordingMetadata> Stop()
    {
        var dir = core.State.RecordingDirectory!;
        await core.StopRecordingAsync();
        return new RecordingFolder(dir).ReadMetadata()!;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(480)]
    public async Task A_suspension_is_not_part_of_the_recording(int minutes)
    {
        await core.StartRecordingAsync(Both);
        Record(60);
        Suspend(TimeSpan.FromMinutes(minutes));
        Record(1);
        core.RefreshSilentWarning();
        Assert.Equal(minutes * 60, core.State.PausedSeconds, 1);
        Record(29);
        var meta = await Stop();
        Assert.Equal(90, meta.Duration.GetValueOrDefault(), 1);
        Assert.Equal(2, meta.Parts.Count);
    }

    [Fact]
    public async Task A_suspension_not_yet_seen_is_left_out_at_Stop()
    {
        await core.StartRecordingAsync(Both);
        Record(60);
        Suspend(TimeSpan.FromHours(1));
        Assert.Equal(60, (await Stop()).Duration.GetValueOrDefault(), 1);
    }

    [Fact]
    public async Task A_suspension_while_paused_is_one_pause()
    {
        await core.StartRecordingAsync(Both);
        Record(60);
        await core.SetPausedAsync(true);
        Suspend(TimeSpan.FromHours(1));
        core.RefreshSilentWarning();
        Record(10);
        await core.SetPausedAsync(false);
        Assert.Equal(3610, core.State.PausedSeconds, 1);
        Record(30);
        var meta = await Stop();
        Assert.Equal(90, meta.Duration.GetValueOrDefault(), 1);
        Assert.Equal(2, meta.Parts.Count);
    }

    [Fact]
    public async Task The_system_audio_stopping_and_returning_is_told()
    {
        await core.StartRecordingAsync(Both);
        system.Stalled = true;
        core.RefreshSilentWarning();
        Assert.True(core.State.SystemStalled);
        Assert.False(core.State.MicStalled);
        system.Stalled = false;
        core.RefreshSilentWarning();
        Assert.False(core.State.SystemStalled);
        system.Stalled = true;
        core.RefreshSilentWarning();
        await core.StopRecordingAsync();
        Assert.False(core.State.SystemStalled);
    }

    sealed class Source : ICaptureSource
    {
        public string Name => "fake";
        public int SampleRate => AudioFile.SpeechRate;
        public bool Stalled { get; set; }
        public event Action<float[]>? Samples;
        public void Start() => Samples?.Invoke(Enumerable.Repeat(0.5f, AudioFile.SpeechRate).ToArray());
        public void Stop() { }
        public void Dispose() { }
    }
}
