using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// What the Host's state says of a recording as it starts, mutes and stops.
public sealed class RecordingStateTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-state-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;
    readonly List<HostState> published = [];

    public RecordingStateTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { CaptureSources = () => (null, [new FakeMic()]) };
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") } });
        core.StateChanged += (_, s) => published.Add(s);
    }

    public void Dispose()
    {
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    static readonly StartRecording MicOnly = new(null, null, null, CaptureSystem: false);

    [Fact]
    public async Task Muting_belongs_to_the_recording()
    {
        await core.StartRecordingAsync(MicOnly);
        Assert.False(core.State.MicMuted);
        core.SetMicMuted(true);
        Assert.True(published[^1].MicMuted);
        await core.StopRecordingAsync();
        Assert.False(core.State.MicMuted);
        await core.StartRecordingAsync(MicOnly);
        Assert.False(core.State.MicMuted);
        await core.StopRecordingAsync();
    }

    [Fact]
    public void A_change_made_while_one_is_published_arrives_after_it()
    {
        // two subscribers: the first changes the state again while being told of a change
        var seen = new List<string?>();
        core.StateChanged += (_, s) => { if (s.LastError == "first") core.SetError("second"); };
        core.StateChanged += (_, s) => seen.Add(s.LastError);
        core.SetError("first");
        Assert.Equal(["first", "second"], seen);
    }

    [Fact]
    public async Task A_recording_that_starts_muted_says_so()
    {
        var settings = core.Settings.Clone();
        settings.Audio.MicMuteOnStart = true;
        core.SaveSettings(settings);
        await core.StartRecordingAsync(MicOnly);
        Assert.True(published[^1].MicMuted);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task An_automatic_recording_says_who_started_it_from_the_first_state()
    {
        core.MicTick = Timeout.InfiniteTimeSpan; // no device is asked about
        await core.AutoStartAsync("Microsoft Teams", [], new HashSet<nint>());
        var first = published.First(s => s.Recording == RecordingStatus.Recording);
        Assert.Equal("Microsoft Teams", first.AutoStartedBy);
        await core.StopRecordingAsync();
    }

    internal sealed class FakeMic : ICaptureSource
    {
        public string Name => "fake mic";
        public int SampleRate => AudioFile.SpeechRate;
        public event Action<float[]>? Samples;
        public void Start() => Samples?.Invoke(Enumerable.Repeat(0.5f, AudioFile.SpeechRate).ToArray());
        public void Stop() { }
        public void Dispose() { }
    }
}
