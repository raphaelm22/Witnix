using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Deleting only the audio sends the tracks to the Recycle Bin (a fake here) and keeps the rest.
public sealed class DeleteAudioTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("witnix-teste-audio-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly FakeBin bin;
    readonly HostCore core;
    readonly List<string> changed = [];

    public DeleteAudioTests()
    {
        bin = new FakeBin(Path.Combine(home, "bin"));
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { RecycleBin = bin };
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") } });
        core.RecordingChanged += (_, d) => changed.Add(d);
    }

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        Directory.Delete(home, recursive: true);
    }

    /// Keyed by "recording_a/mic_audio.wav".
    sealed class FakeBin(string into) : IRecycleBin
    {
        public readonly HashSet<string> Unfit = [], Refused = [], Failing = [];
        public long Moved;
        public Action<string>? OnCanRecycle, OnRecycle;
#if !MACOS
        public long? Quota;
#endif

        static string Key(string path) => Path.GetFileName(Path.GetDirectoryName(path)!) + "/" + Path.GetFileName(path);

        public bool CanRecycle(IReadOnlyList<string> paths, ref long batch)
        {
            foreach (var path in paths) OnCanRecycle?.Invoke(path);
#if !MACOS
            if (Quota is { } quota) return new WindowsRecycleBin(_ => new BinLimit(quota, false)).CanRecycle(paths, ref batch);
#endif
            return !paths.Any(p => Unfit.Contains(Key(p)));
        }

        public bool Recycle(string path)
        {
            OnRecycle?.Invoke(path);
            if (Failing.Contains(Key(path))) throw new IOException("in use");
            if (Refused.Contains(Key(path))) return false;
            Moved += new FileInfo(path).Length;
            var to = Path.Combine(into, Key(path));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(path, to);
            return true;
        }
    }

    static readonly string[] Audio = ["combined_audio.wav", "mic_audio.wav", "system_audio.wav"];
    static readonly string[] Kept = ["metadata.json", "notes.txt", "shot.png", "speaker_names.json", "transcript.json"];

    string Recording(string name, bool stopped = true)
    {
        var dir = Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_" + name)).FullName;
        var rec = new RecordingFolder(dir);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 12, 10, 0, 0));
        if (stopped) meta.Stop(new DateTime(2026, 10, 12, 11, 0, 0), 3600, Audio.ToDictionary(f => f.Split('_')[0], rec.PathOf));
        rec.WriteMetadata(meta);
        foreach (var file in Audio.Concat(Kept[1..])) File.WriteAllText(rec.PathOf(file), file);
        return dir;
    }

    static string[] Files(string dir) => Directory.GetFiles(dir).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();
    static DateTime? DeletedAt(string dir) => new RecordingFolder(dir).ReadMetadata()!.AudioDeletedAt;
    static string[] Everything => [.. Audio.Concat(Kept).Order(StringComparer.Ordinal)];

    [Fact]
    public void Only_the_audio_goes_and_the_recording_says_when()
    {
        var dir = Recording("a");
        var counted = RecordingStorage.Scan(Path.Combine(home, "recordings")).Single().AudioBytes;

        var result = core.DeleteAudio([dir]);

        Assert.Empty(result.Errors);
        Assert.Empty(result.NeedsConfirmation);
        Assert.Equal(Kept, Files(dir));
        Assert.Equal(Audio, Files(Path.Combine(home, "bin", "recording_a")));
        Assert.Equal(counted, bin.Moved);
        Assert.InRange(DeletedAt(dir)!.Value, DateTime.Now.AddMinutes(-1), DateTime.Now);
        Assert.Equal([dir], changed);
    }

    [Fact]
    public void Deleting_again_changes_nothing()
    {
        var dir = Recording("a");
        core.DeleteAudio([dir]);
        var at = DeletedAt(dir);

        var result = core.DeleteAudio([dir]);

        Assert.Empty(result.Errors);
        Assert.Empty(result.NeedsConfirmation);
        Assert.Equal(at, DeletedAt(dir));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_held_file_leaves_the_recording_as_it_was_and_the_others_go_on(bool forGood)
    {
        var (a, b) = (Recording("a"), Recording("b"));
        DeleteResult result;
        using (new FileStream(Path.Combine(a, "system_audio.wav"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            result = forGood ? core.DeleteAudioPermanently([a, b]) : core.DeleteAudio([a, b]);

        Assert.Contains("recording_a", Assert.Single(result.Errors));
        Assert.Equal(Everything, Files(a));
        Assert.Null(DeletedAt(a));
        Assert.Equal(Kept, Files(b));
    }

    [Fact]
    public void A_failure_before_anything_went_takes_the_mark_back()
    {
        var dir = Recording("a");
        bin.Failing.Add("recording_a/combined_audio.wav");
        bin.Failing.Add("recording_a/mic_audio.wav");
        bin.Failing.Add("recording_a/system_audio.wav");

        Assert.Single(core.DeleteAudio([dir]).Errors);

        Assert.Equal(Everything, Files(dir));
        Assert.Null(DeletedAt(dir));
    }

    [Fact]
    public void A_failure_halfway_keeps_the_mark_and_running_again_finishes()
    {
        var dir = Recording("a");
        bin.Failing.Add("recording_a/system_audio.wav");

        Assert.Single(core.DeleteAudio([dir]).Errors);
        Assert.NotNull(DeletedAt(dir));
        Assert.False(File.Exists(Path.Combine(dir, "mic_audio.wav")));

        bin.Failing.Clear();
        Assert.Empty(core.DeleteAudio([dir]).Errors);
        Assert.Equal(Kept, Files(dir));
    }

    [Fact]
    public async Task Audio_partly_deleted_is_not_transcribed_nor_continued_until_restored()
    {
        var dir = Recording("a");
        var transcript = File.ReadAllText(Path.Combine(dir, "transcript.json"));
        string? first = null;
        bin.OnRecycle = path =>
        {
            first ??= path;
            if (path != first) throw new IOException("in use");
        };
        core.CaptureSources = () => throw new NotSupportedException("capture reached");

        Assert.Single(core.DeleteAudio([dir]).Errors);

        Assert.True(File.Exists(Path.Combine(dir, "combined_audio.wav"))); // the whole meeting's track goes last
        Assert.Throws<InvalidOperationException>(() => core.Enqueue(dir));
        Assert.Empty(core.Queue.Snapshot());
        Assert.Equal(transcript, File.ReadAllText(Path.Combine(dir, "transcript.json")));
        Assert.False(new RecordingFolder(dir).CanBeContinued());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false, ContinueDirectory: dir)));

        // restored from the bin
        File.Move(Path.Combine(home, "bin", "recording_a", Path.GetFileName(first!)), first!);

        Assert.True(new RecordingFolder(dir).CanBeContinued());
        core.Enqueue(dir);
        Assert.Equal([dir], core.Queue.Snapshot());
    }

    [Fact]
    public void A_track_already_missing_before_the_deletion_does_not_block_a_restored_recording()
    {
        var dir = Recording("a");
        File.Delete(Path.Combine(dir, "mic_audio.wav")); // removed by hand, long ago
        Assert.Empty(core.DeleteAudio([dir]).Errors);
        Assert.True(new RecordingFolder(dir).AudioDeleted());

        foreach (var file in Directory.GetFiles(Path.Combine(home, "bin", "recording_a")))
            File.Move(file, Path.Combine(dir, Path.GetFileName(file)));

        Assert.False(new RecordingFolder(dir).AudioDeleted());
        core.Enqueue(dir);
        Assert.Equal([dir], core.Queue.Snapshot());
    }

    [Theory]
    [InlineData(true)] // known beforehand
    [InlineData(false)] // the shell says so
    public void What_cannot_be_recycled_waits_for_the_confirmation(bool beforehand)
    {
        var dir = Recording("a");
        foreach (var f in Audio) (beforehand ? bin.Unfit : bin.Refused).Add("recording_a/" + f);

        var result = core.DeleteAudio([dir]);

        Assert.Equal([dir], result.NeedsConfirmation);
        Assert.Empty(result.Errors);
        Assert.Equal(Everything, Files(dir));
        Assert.Null(DeletedAt(dir));

        File.SetAttributes(Path.Combine(dir, "mic_audio.wav"), FileAttributes.ReadOnly);
        Assert.Empty(core.DeleteAudioPermanently([dir]).Errors);
        Assert.Equal(Kept, Files(dir));
        Assert.NotNull(DeletedAt(dir));
        Assert.False(Directory.Exists(Path.Combine(home, "bin")));
    }

    [Fact]
    public async Task While_its_audio_is_being_deleted_a_recording_is_not_queued_nor_continued()
    {
        var dir = Recording("a");
        core.CaptureSources = () => throw new NotSupportedException("capture reached");
        Exception? queued = null;
        Task? continued = null;
        bin.OnRecycle = _ =>
        {
            queued ??= Record.Exception(() => core.Enqueue(dir));
            continued ??= core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false, ContinueDirectory: dir));
        };

        Assert.Empty(core.DeleteAudio([dir]).Errors);

        Assert.Contains("being deleted", Assert.IsType<InvalidOperationException>(queued).Message);
        Assert.Contains("being deleted", (await Assert.ThrowsAsync<InvalidOperationException>(() => continued!)).Message);
        Assert.Empty(core.Queue.Snapshot());
    }

    [Fact]
    public void Busy_since_it_was_looked_at_keeps_all_its_audio()
    {
        var dir = Recording("a");
        bin.OnCanRecycle = _ => core.Queue.Enqueue(dir);

        Assert.Single(core.DeleteAudio([dir]).Errors);

        Assert.Equal(Everything, Files(dir));
        Assert.Null(DeletedAt(dir));
    }

    [Theory]
    [InlineData("queued")]
    [InlineData("open")]
    [InlineData("no metadata")]
    [InlineData("outside")]
    public void What_still_needs_its_audio_is_refused(string what)
    {
        var dir = Recording("a", stopped: what != "open");
        if (what == "queued") core.Queue.Enqueue(dir);
        if (what == "no metadata") File.Delete(Path.Combine(dir, RecordingFolder.MetadataFile));
        if (what == "outside")
        {
            var moved = Path.Combine(home, "recording_a");
            Directory.Move(dir, moved);
            dir = moved;
        }

        foreach (var result in new[] { core.DeleteAudio([dir]), core.DeleteAudioPermanently([dir]) })
        {
            Assert.Single(result.Errors);
            Assert.Empty(result.NeedsConfirmation);
        }

        Assert.All(Audio, f => Assert.True(File.Exists(Path.Combine(dir, f))));
    }

    [Fact]
    public async Task A_recording_without_audio_is_not_taken_for_a_crash_leftover()
    {
        var dir = Recording("a");
        core.DeleteAudio([dir]);
        var before = File.ReadAllText(Path.Combine(dir, RecordingFolder.MetadataFile));

        await core.RecoverAsync();

        Assert.Equal(before, File.ReadAllText(Path.Combine(dir, RecordingFolder.MetadataFile)));
        Assert.Equal(Kept, Files(dir));
        Assert.Empty(core.Queue.Snapshot());
        Assert.False(new RecordingFolder(dir).CanBeContinued());
    }

    [Theory]
    [InlineData("mic_audio.wav")]
    [InlineData("system_audio.wav")]
    public async Task Without_both_sides_nobody_is_asked_who_me_is(string gone)
    {
        var dir = Recording("a");
        var rec = new RecordingFolder(dir);
        var transcript = Transcript.Create("pt", 10);
        transcript.Add(0, 1, "oi", "SPEAKER_00");
        rec.WriteTranscript(transcript);
        File.Delete(rec.PathOf(gone));
        var before = Files(dir);
        // starting it would fail: there is no such program
        await using var worker = new WorkerSupervisor(Path.Combine(home, "no-worker.exe"));
        core.Worker = worker;

        Assert.Null(await core.GetSelfSpeakerAsync(dir, TestContext.Current.CancellationToken));

        Assert.Equal(before, Files(dir));
    }

    [Fact]
    public async Task A_meeting_whose_audio_was_deleted_is_still_found_by_search()
    {
        var dir = Recording("a");
        var transcript = Transcript.Create("pt", 10);
        transcript.Add(0, 1, "o orçamento fecha na sexta", "SPEAKER_00");
        new RecordingFolder(dir).WriteTranscript(transcript);

        core.DeleteAudio([dir]);

        var hit = Assert.Single(await core.SearchAsync("orçamento", semantic: false, TestContext.Current.CancellationToken));
        Assert.Equal(dir, hit.RecordingDirectory);
    }

#if !MACOS
    // each file counts as its length plus 1 MB of margin
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tracks_that_fit_alone_but_not_together_wait_for_the_confirmation(bool wholeMeeting)
    {
        var (a, b) = (Recording("a"), Recording("b"));
        bin.Quota = 3L << 20; // any two tracks, not three
        Assert.Equal([a], wholeMeeting ? core.Delete([a]).NeedsConfirmation : core.DeleteAudio([a]).NeedsConfirmation);
        Assert.Equal(Everything, Files(a));

        bin.Quota = (wholeMeeting ? 12L : 5L) << 20; // one of the two recordings, not both
        var result = wholeMeeting ? core.Delete([a, b]) : core.DeleteAudio([a, b]);

        Assert.Equal([b], result.NeedsConfirmation);
        Assert.Equal(Everything, Files(b));
    }

    [Fact]
    public void A_single_file_fits_the_bin_and_the_shell_takes_it()
    {
        var file = Path.Combine(Recording("a"), "mic_audio.wav");
        Assert.True(new WindowsRecycleBin(_ => new BinLimit(long.MaxValue, false)).CanRecycle(file));
        Assert.False(new WindowsRecycleBin(_ => new BinLimit(1 << 20, false)).CanRecycle(file));
        uint? seen = null;

        Assert.False(WindowsRecycleBin.Shell(file, flags => { seen = flags; return false; }));

        Assert.NotNull(seen);
        Assert.True(File.Exists(file));
    }
#endif
}
