using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Meetings;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Every writer of metadata.json changes its own keys over what is on disk: what others wrote
/// meanwhile (name, tags, keys this app does not know) stays.
public sealed class MetadataWriteTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-meta-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    sealed class FakeMic : ICaptureSource
    {
        public string Name => "fake mic";
        public int SampleRate => AudioFile.SpeechRate;
        public event Action<float[]>? Samples;
        public void Start() => Samples?.Invoke(Enumerable.Repeat(0.5f, AudioFile.SpeechRate).ToArray());
        public void Stop() { }
        public void Dispose() { }
    }

    static readonly StartRecording MicOnly = new(null, null, null, CaptureSystem: false);

    HostCore Core(int minSeconds = 0, bool nameFromMeeting = false)
    {
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { CaptureSources = () => (null, [new FakeMic()]) };
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            General = { MinRecordingLength = minSeconds, AutoTranscribe = false, NameFromMeeting = nameFromMeeting },
        });
        return core;
    }

    static async Task<string> RecordAsync(HostCore core, string? continued = null)
    {
        await core.StartRecordingAsync(MicOnly with { ContinueDirectory = continued });
        return core.State.RecordingDirectory!;
    }

    static void Organize(HostCore core, string dir)
    {
        core.Rename(dir, "typed name");
        core.SetTags(dir, ["one", "two"]);
        // as the app does: a write of its own would skip the Host's lock and race it
        core.MoveToFolder([dir], "Work");
    }

    static void AssertOrganized(string dir)
    {
        var meta = new RecordingFolder(dir).ReadMetadata()!;
        Assert.Equal("typed name", meta.Name);
        Assert.Equal(["one", "two"], meta.Tags);
        Assert.Equal("Work", (string?)meta.Node["folder"]);
    }

    [Fact]
    public async Task What_is_set_while_a_new_recording_runs_stays_after_stop()
    {
        var core = Core();
        var dir = await RecordAsync(core);
        Organize(core, dir);

        await core.StopRecordingAsync();

        AssertOrganized(dir);
        Assert.False(new RecordingFolder(dir).ReadMetadata()!.IsOpen);
    }

    [Fact]
    public async Task What_is_set_while_a_continued_recording_runs_stays_after_stop()
    {
        var core = Core();
        var dir = await RecordAsync(core);
        await core.StopRecordingAsync();
        await RecordAsync(core, dir);
        Organize(core, dir);

        await core.StopRecordingAsync();

        AssertOrganized(dir);
        var meta = new RecordingFolder(dir).ReadMetadata()!;
        Assert.Equal(2, meta.Parts.Count);
        Assert.False(meta.IsOpen);
    }

    [Fact]
    public async Task What_is_set_while_a_too_short_continuation_runs_stays_after_it_is_dropped()
    {
        var core = Core();
        var dir = await RecordAsync(core);
        await core.StopRecordingAsync();
        core.SaveSettings(new AppSettings { Output = core.Settings.Output, General = { MinRecordingLength = 3600, AutoTranscribe = false } });
        await RecordAsync(core, dir);
        Organize(core, dir);

        await core.StopRecordingAsync();

        AssertOrganized(dir);
        var meta = new RecordingFolder(dir).ReadMetadata()!;
        Assert.Single(meta.Parts);
        Assert.False(meta.IsOpen);
    }

    static async Task Audio10Minutes(string path)
    {
        // long enough that mixing it takes far longer than a rename
        await using var w = new ChunkWriter(path, AudioFile.SpeechRate);
        w.Put(new float[AudioFile.SpeechRate * 600]);
    }

    async Task<RecordingFolder> CrashedAsync(bool continued)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_20261212_100000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 10, 0, 0));
        var audio = rec.Directory;
        if (continued)
        {
            var combined = rec.PathOf(RecordingCapture.CombinedFile);
            await using (var w = new ChunkWriter(combined, AudioFile.SpeechRate)) w.Put(new float[AudioFile.SpeechRate]);
            meta.Stop(new DateTime(2026, 12, 12, 10, 0, 1), 1, new Dictionary<string, string> { ["combined"] = combined });
            meta.BeginPart(new DateTime(2026, 12, 12, 10, 30, 0), 1);
            audio = Directory.CreateDirectory(RecordingSession.PartDirectory(rec, 2)).FullName;
        }
        rec.WriteMetadata(meta);
        await Audio10Minutes(Path.Combine(audio, RecordingCapture.MicFile));
        return rec;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rename_during_recovery_stays(bool continued)
    {
        var rec = await CrashedAsync(continued);
        var core = Core();

        var recovering = core.RecoverAsync();
        core.Rename(rec.Directory, "typed name");
        await recovering;

        var meta = rec.ReadMetadata()!;
        Assert.Equal("typed name", meta.Name);
        Assert.False(meta.IsOpen);
        Assert.True((bool)meta.Node["recovered"]!);
    }

    [Fact]
    public async Task What_is_set_while_a_pending_part_is_recovered_stays()
    {
        var rec = await CrashedAsync(continued: true);
        var core = Core();

        var joining = core.TryJoinPendingPartAsync(rec.Directory);
        Organize(core, rec.Directory);

        Assert.True(await joining);
        AssertOrganized(rec.Directory);
        Assert.False(rec.ReadMetadata()!.IsOpen);
    }

    [Fact]
    public async Task The_meeting_title_does_not_replace_a_name_typed_while_recording()
    {
        var core = Core(nameFromMeeting: true);
        var dir = await RecordAsync(core);
        var call = new TeamsWindow(1, "Weekly sync | Contoso | me@contoso.com | Microsoft Teams", true);
        await core.CheckMeetingStartAsync(new HashSet<string>(), [call], new HashSet<nint> { 1 }, null);
        Assert.NotNull(core.State.MeetingName);
        core.Rename(dir, "typed name");

        await core.StopRecordingAsync();

        Assert.Equal("typed name", new RecordingFolder(dir).ReadMetadata()!.Name);
    }

    // false: only the delete's first step (metadata.json) has run, the folder is still there
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_recording_deleted_while_its_pending_part_joins_does_not_come_back(bool wholeFolder)
    {
        var rec = await CrashedAsync(continued: true);
        var core = Core();
        var combined = rec.PathOf(RecordingCapture.CombinedFile);
        var metadata = rec.PathOf(RecordingFolder.MetadataFile);
        Task<bool>? joining = null;

        // holding the store's lock (through another recording) stops the join right before it
        // saves: the delete lands between its read of the metadata and its write
        RecordingStore.Update(Stopped(), _ =>
        {
            joining = core.TryJoinPendingPartAsync(rec.Directory);
            Assert.True(SpinWait.SpinUntil(() => Joined(combined), TimeSpan.FromSeconds(30)));
            if (wholeFolder) core.DeletePermanently([rec.Directory]);
            else RecordingStore.Delete(rec.Directory);
        });

        Assert.True(await joining!);
        Assert.False(File.Exists(metadata));
        Assert.Empty(core.Queue.Snapshot());

        static bool Joined(string path)
        {
            try { return WavJoiner.Frames(path) > AudioFile.SpeechRate; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Stop_saves_the_recording_when_its_metadata_is_gone_or_corrupt(bool continued, bool corrupt)
    {
        var core = Core();
        var dir = await RecordAsync(core);
        if (continued)
        {
            await core.StopRecordingAsync();
            await RecordAsync(core, dir);
        }
        var metadata = Path.Combine(dir, RecordingFolder.MetadataFile);
        if (corrupt) File.WriteAllText(metadata, "{ not json");
        else File.Delete(metadata);

        await core.StopRecordingAsync();

        var meta = new RecordingFolder(dir).ReadMetadata()!;
        Assert.False(meta.IsOpen);
        Assert.Equal(continued ? 2 : 1, meta.Parts.Count);
        Assert.NotEmpty(meta.AudioFiles);
    }

    [Fact]
    public void The_hosts_reader_lets_the_file_be_replaced_or_deleted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var rec = Stopped();
        var path = rec.PathOf(RecordingFolder.MetadataFile);
        // a handle with delete access: only a reader that shares delete can open beside it
        using var writer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
        Assert.ThrowsAny<IOException>(() => File.ReadAllText(path));

        Assert.NotNull(rec.LoadMetadata());
    }

    [Fact]
    public async Task What_is_set_stays_when_a_pending_part_without_audio_is_dropped()
    {
        var rec = await CrashedAsync(continued: true);
        File.Delete(Path.Combine(RecordingSession.PartDirectory(rec, 2), RecordingCapture.MicFile));
        var core = Core();
        Organize(core, rec.Directory);

        Assert.True(await core.TryJoinPendingPartAsync(rec.Directory));

        AssertOrganized(rec.Directory);
        var meta = rec.ReadMetadata()!;
        Assert.Single(meta.Parts);
        Assert.False(meta.IsOpen);
    }

    [Fact]
    public async Task The_host_waits_for_a_held_transcript_before_changing_it()
    {
        var core = Core();
        var rec = Stopped();
        var transcript = Transcript.Create("pt", 10);
        transcript.Add(0, 2, "bom dia");
        rec.WriteTranscript(transcript);
        var holder = new FileStream(rec.PathOf(RecordingFolder.TranscriptFile), FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Delay(150, TestContext.Current.CancellationToken).ContinueWith(_ => holder.Dispose(), TaskScheduler.Default);

        core.EditSegment(rec.Directory, 0, "boa tarde");

        await release;
        Assert.Equal("boa tarde", rec.ReadTranscript()!.Segments[0].Text);
    }

    RecordingFolder Stopped()
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_20261212_110000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 12, 12, 11, 0, 0));
        meta.Stop(new DateTime(2026, 12, 12, 11, 1, 0), 60, new Dictionary<string, string>());
        rec.WriteMetadata(meta);
        return rec;
    }

    [Fact]
    public async Task Simultaneous_writes_to_one_recording_lose_nothing()
    {
        var core = Core();
        var rec = Stopped();
        var ct = TestContext.Current.CancellationToken;

        for (var round = 0; round < 50; round++)
        {
            var name = "name " + round;
            var tag = "tag" + round;
            await Task.WhenAll(
                Task.Run(() => core.Rename(rec.Directory, name), ct),
                Task.Run(() => core.SetTags(rec.Directory, [tag]), ct));
            var meta = rec.ReadMetadata()!;
            Assert.Equal(name, meta.Name);
            Assert.Equal([tag], meta.Tags);
        }
    }

    [Fact]
    public async Task Writers_of_different_keys_of_one_recording_all_stay()
    {
        var rec = Stopped();
        var keys = Enumerable.Range(0, 32).Select(i => "key" + i).ToList();

        await Task.WhenAll(keys.Select(k => Task.Run(() => RecordingStore.Update(rec, m => m.Node[k] = true), TestContext.Current.CancellationToken)));

        var meta = rec.ReadMetadata()!;
        Assert.All(keys, k => Assert.True(meta.Node.ContainsKey(k), k));
    }

    [Fact]
    public async Task A_write_completes_when_a_reader_lets_go_of_the_file()
    {
        var core = Core();
        var rec = Stopped();
        // as a reader that does not share delete holds it: the swap is refused while open
        var reader = new FileStream(rec.PathOf(RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(150, TestContext.Current.CancellationToken).ContinueWith(_ => reader.Dispose(), TaskScheduler.Default);

        core.Rename(rec.Directory, "typed name");

        await release;
        Assert.Equal("typed name", rec.ReadMetadata()!.Name);
    }

    [Fact]
    public async Task A_recording_whose_metadata_cannot_be_read_is_not_taken_as_without_a_pending_part()
    {
        var rec = await CrashedAsync(continued: true);
        var core = Core();
        using (new FileStream(rec.PathOf(RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(await core.TryJoinPendingPartAsync(rec.Directory));
            await core.RecoverAsync(); // skipped, not a crash
        }
        Assert.True(rec.ReadMetadata()!.IsContinuing);
    }
}
