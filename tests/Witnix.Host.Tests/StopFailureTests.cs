using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Meetings;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Stopping, or quitting, while the recording cannot be saved: metadata.json held by an antivirus
/// or a sync client, a disk that refuses.
public sealed class StopFailureTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-stopfail-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;

    public StopFailureTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { CaptureSources = () => (null, [new FakeMic()]) };
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            General = { AutoTranscribe = false, MinRecordingLength = 0, NameFromMeeting = true },
        });
    }

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// One second of audio, delivered at Start.
    internal sealed class FakeMic : ICaptureSource
    {
        public string Name => "fake mic";
        public int SampleRate => AudioFile.SpeechRate;
        public event Action<float[]>? Samples;
        public void Start() => Samples?.Invoke(Enumerable.Repeat(0.5f, AudioFile.SpeechRate).ToArray());
        public void Stop() { }
        public void Dispose() { }
    }

    async Task<RecordingFolder> RecordAsync()
    {
        await core.StartRecordingAsync(new StartRecording("mic", null, null, CaptureSystem: false));
        return new RecordingFolder(core.State.RecordingDirectory!);
    }

    static FileStream HoldMetadata(RecordingFolder rec)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        return new(rec.PathOf(RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None);
    }

    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    [Fact]
    public async Task Quitting_ends_the_host_even_when_stop_fails()
    {
        var rec = await RecordAsync();
        using (HoldMetadata(rec))
            await core.ShutdownAsync();

        Assert.True(exit.IsCancellationRequested);
        Assert.True(rec.ReadMetadata()!.IsOpen); // left for the next start

        using var again = new CancellationTokenSource();
        var next = new HostCore(new AppPaths(home), new MemorySecrets(), again);
        await next.RecoverAsync();
        Assert.False(rec.ReadMetadata()!.IsOpen);
        Assert.Equal(1, rec.ReadMetadata()!.Duration!.Value, 1);
    }

    [Fact]
    public async Task A_recording_whose_metadata_was_held_is_saved_without_restarting()
    {
        core.RetryDelays = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(100), 100)];
        var rec = await RecordAsync();
        using (HoldMetadata(rec))
        {
            var e = await Assert.ThrowsAsync<IOException>(core.StopRecordingAsync);
            Assert.Contains("audio is kept", e.Message);
        }
        await Until(() => rec.ReadMetadata() is { IsOpen: false });
    }

    /// The retries are run by hand here, not by the clock.
    void NoScheduledRetries() => core.RetryDelays = [];

    async Task<RecordingFolder> FailStopAsync()
    {
        var rec = await RecordAsync();
        using (HoldMetadata(rec))
        {
            await Assert.ThrowsAsync<IOException>(core.StopRecordingAsync);
            Assert.False(await core.TryFinishPendingAsync(rec.Directory));
        }
        return rec;
    }

    [Fact]
    public async Task A_suspension_between_the_stop_and_its_retry_takes_nothing_from_the_recording()
    {
        NoScheduledRetries();
        var start = DateTime.UtcNow;
        TimeSpan wall = TimeSpan.Zero, awake = TimeSpan.Zero;
        core.Clocks = new Clocks(() => start + wall, () => awake);
        var rec = await RecordAsync();
        wall = awake = TimeSpan.FromMinutes(10);
        using (HoldMetadata(rec))
            await Assert.ThrowsAsync<IOException>(core.StopRecordingAsync);
        wall += TimeSpan.FromMinutes(5);

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        Assert.Equal(600, rec.ReadMetadata()!.Duration!.Value, 1);
        Assert.Single(rec.ReadMetadata()!.Parts);
    }

    [Fact]
    public async Task The_retry_keeps_the_stop_time_the_pauses_and_the_meetings_name()
    {
        NoScheduledRetries();
        var start = DateTime.UtcNow;
        var passed = TimeSpan.Zero;
        core.Clocks = new Clocks(() => start + passed, () => passed);
        var rec = await RecordAsync();
        var call = new TeamsWindow(1, "Weekly sync | me@contoso.com | Microsoft Teams", true);
        await core.CheckMeetingStartAsync(new HashSet<string>(), [call], new HashSet<nint> { 1 }, true);
        await core.SetPausedAsync(true);
        await core.SetPausedAsync(false);
        passed += TimeSpan.FromSeconds(10);
        using (HoldMetadata(rec))
            await Assert.ThrowsAsync<IOException>(core.StopRecordingAsync);
        passed += TimeSpan.FromMinutes(5);

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        var meta = rec.ReadMetadata()!;
        Assert.Equal("Weekly sync", meta.Name);
        Assert.Equal(2, meta.Parts.Count);
        Assert.Equal((start + TimeSpan.FromSeconds(10)).ToLocalTime(), meta.StoppedAt!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(10, meta.Duration!.Value, 1);
        Assert.False(meta.Recovered);
    }

    [Fact]
    public async Task A_disk_that_refuses_the_mix_keeps_the_tracks_and_is_tried_again()
    {
        NoScheduledRetries();
        var rec = await RecordAsync();
        var inTheWay = Directory.CreateDirectory(rec.PathOf(RecordingCapture.CombinedFile + ".tmp"));

        var e = await Record.ExceptionAsync(core.StopRecordingAsync);

        Assert.IsType<IOException>(e);
        Assert.Equal(AudioFile.SpeechRate, WavJoiner.Frames(rec.PathOf(RecordingCapture.MicFile)));
        Assert.False(await core.TryFinishPendingAsync(rec.Directory));
        inTheWay.Delete();
        Assert.True(await core.TryFinishPendingAsync(rec.Directory));
        Assert.False(rec.ReadMetadata()!.IsOpen);
        Assert.Equal(AudioFile.SpeechRate, WavJoiner.Frames(rec.PathOf(RecordingCapture.CombinedFile)));
    }

    [Fact]
    public async Task A_recording_under_the_minimum_is_discarded_when_the_retry_concludes()
    {
        NoScheduledRetries();
        core.SaveSettings(new AppSettings { Output = core.Settings.Output, General = { AutoTranscribe = false, MinRecordingLength = 60 } });
        var rec = await RecordAsync();
        var inTheWay = Directory.CreateDirectory(rec.PathOf(RecordingCapture.CombinedFile + ".tmp"));
        await Assert.ThrowsAsync<IOException>(core.StopRecordingAsync);
        inTheWay.Delete();

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        Assert.False(Directory.Exists(rec.Directory));
    }

    [Fact]
    public async Task A_deleted_pending_recording_ends_the_retries_and_stays_deleted()
    {
        NoScheduledRetries();
        var rec = await FailStopAsync();
        Directory.Delete(rec.Directory, recursive: true);

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        Assert.False(Directory.Exists(rec.Directory));
    }

    [Fact]
    public async Task A_discard_that_cannot_mix_still_discards()
    {
        var rec = await RecordAsync();
        Directory.CreateDirectory(rec.PathOf(RecordingCapture.CombinedFile + ".tmp"));

        await core.DiscardRecordingAsync();

        Assert.False(Directory.Exists(rec.Directory));
    }

    [Fact]
    public async Task A_new_recording_between_retries_is_left_alone()
    {
        NoScheduledRetries();
        var first = await FailStopAsync();
        var second = await RecordAsync();

        Assert.True(await core.TryFinishPendingAsync(first.Directory));

        Assert.False(first.ReadMetadata()!.IsOpen);
        Assert.True(second.ReadMetadata()!.IsOpen);
        Assert.Equal(second.Directory, core.State.RecordingDirectory);
        await core.StopRecordingAsync();
        Assert.False(second.ReadMetadata()!.IsOpen);
    }

    [Fact]
    public async Task A_stop_nobody_asked_for_says_it_failed_until_the_retry_saves()
    {
        NoScheduledRetries();
        var rec = await RecordAsync();
        using (HoldMetadata(rec))
            await core.AnswerMeetingEndAsync(keepRecording: false);
        Assert.Contains("audio is kept", core.State.LastError);

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        Assert.Null(core.State.LastError);
    }

    /// A continued part discarded while metadata.json is held and another program keeps the
    /// part's track from being deleted.
    async Task<(RecordingFolder Recording, FileStream Track)> DiscardAHeldPartAsync()
    {
        var rec = await RecordAsync();
        await core.StopRecordingAsync();
        await core.StartRecordingAsync(new StartRecording("mic", null, null, CaptureSystem: false, ContinueDirectory: rec.Directory));
        var track = new FileStream(Path.Combine(RecordingSession.PartDirectory(rec, 2), RecordingCapture.MicFile),
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using (HoldMetadata(rec))
            await core.DiscardRecordingAsync();
        return (rec, track);
    }

    static void AssertAsBeforeThePart(RecordingFolder rec)
    {
        var meta = rec.ReadMetadata()!;
        Assert.False(meta.IsOpen);
        Assert.Single(meta.Parts);
        Assert.Equal(AudioFile.SpeechRate, WavJoiner.Frames(rec.PathOf(RecordingCapture.CombinedFile)));
    }

    [Fact]
    public async Task A_discarded_part_still_held_does_not_come_back_with_the_retry()
    {
        NoScheduledRetries();
        var (rec, track) = await DiscardAHeldPartAsync();
        using var _ = track;

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        AssertAsBeforeThePart(rec);
    }

    [Fact]
    public async Task A_discarded_part_still_held_does_not_come_back_at_the_next_start()
    {
        NoScheduledRetries();
        var (rec, track) = await DiscardAHeldPartAsync();
        using var _ = track;

        using var again = new CancellationTokenSource();
        await new HostCore(new AppPaths(home), new MemorySecrets(), again).RecoverAsync();

        AssertAsBeforeThePart(rec);
    }

    [Fact]
    public async Task A_folder_taken_by_a_new_part_is_not_removed_by_the_discard_before_it()
    {
        var part = Path.Combine(home, "part_2");
        Directory.CreateDirectory(part);
        File.WriteAllText(Path.Combine(part, "mic_audio.wav"), "discarded");
        var removal = HostCore.RemoveLater(part, [TimeSpan.FromMilliseconds(300)]);

        HostCore.TakeFolder(part);
        Assert.Empty(Directory.GetFiles(part));
        File.WriteAllText(Path.Combine(part, "mic_audio.wav"), "new");
        await removal;

        Assert.Equal("new", File.ReadAllText(Path.Combine(part, "mic_audio.wav")));
    }

    [Fact]
    public async Task A_new_part_after_a_discarded_one_is_recovered_as_any_other()
    {
        NoScheduledRetries();
        var rec = await RecordAsync();
        await core.StopRecordingAsync();
        var more = new StartRecording("mic", null, null, CaptureSystem: false, ContinueDirectory: rec.Directory);
        await core.StartRecordingAsync(more);
        await core.DiscardRecordingAsync();
        await core.StartRecordingAsync(more);
        using (HoldMetadata(rec))
            await core.ShutdownAsync();

        using var again = new CancellationTokenSource();
        await new HostCore(new AppPaths(home), new MemorySecrets(), again).RecoverAsync();

        Assert.False(rec.ReadMetadata()!.IsOpen);
        Assert.Equal(2 * AudioFile.SpeechRate, WavJoiner.Frames(rec.PathOf(RecordingCapture.CombinedFile)));
    }

    [Fact]
    public async Task A_recording_whose_stop_is_pending_is_not_queued_for_transcription()
    {
        NoScheduledRetries();
        core.SaveSettings(new AppSettings { Output = core.Settings.Output, General = { AutoTranscribe = true, MinRecordingLength = 0 }, Transcription = { MinDuration = 0 } });
        var rec = await FailStopAsync();

        var e = Assert.Throws<InvalidOperationException>(() => core.Enqueue(rec.Directory));

        Assert.Contains("not saved yet", e.Message);
        Assert.Empty(core.Queue.Snapshot());
        Assert.True(await core.TryFinishPendingAsync(rec.Directory));
        Assert.Equal([rec.Directory], core.Queue.Snapshot());
    }

    [Fact]
    public async Task A_continued_part_that_cannot_be_saved_is_added_once()
    {
        NoScheduledRetries();
        var rec = await RecordAsync();
        await core.StopRecordingAsync();
        await core.StartRecordingAsync(new StartRecording("mic", null, null, CaptureSystem: false, ContinueDirectory: rec.Directory));
        using (HoldMetadata(rec))
            await Assert.ThrowsAsync<IOException>(core.StopRecordingAsync);

        Assert.True(await core.TryFinishPendingAsync(rec.Directory));

        Assert.False(rec.ReadMetadata()!.IsOpen);
        Assert.Equal(2 * AudioFile.SpeechRate, WavJoiner.Frames(rec.PathOf(RecordingCapture.CombinedFile)));
    }
}
