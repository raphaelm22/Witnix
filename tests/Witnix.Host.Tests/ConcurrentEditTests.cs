using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Corrections and names saved at the same time as each other, or as a job, are all kept.
public class ConcurrentEditTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-edits-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    HostCore Core() => new(new AppPaths(home), new MemorySecrets(), exit);

    RecordingFolder Recording(string name, int segments)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now));
        var t = Transcript.Create("pt", segments);
        for (var i = 0; i < segments; i++) t.Add(i, i + 1, "old " + i, "SPEAKER_00");
        rec.WriteTranscript(t);
        return rec;
    }

    [Fact]
    public async Task Edits_to_many_segments_at_once_are_all_kept()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 100);

        await Task.WhenAll(Enumerable.Range(0, 100).Select(i => Task.Run(() => core.EditSegment(rec.Directory, i, "new " + i))));

        Assert.Equal(100, rec.ReadTranscript()!.Segments.Count(s => s.Text.StartsWith("new", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Two_edits_of_a_long_transcript_at_once_are_both_kept()
    {
        var core = Core();
        for (var round = 0; round < 20; round++)
        {
            var rec = Recording($"recording_20261224_{round:000000}", 600);

            await Task.WhenAll(new[] { 1, 2 }.Select(i => Task.Run(() => core.EditSegment(rec.Directory, i, "new"))));

            Assert.Equal(2, rec.ReadTranscript()!.Segments.Count(s => s.Text == "new"));
        }
    }

    [Fact]
    public void Corrections_made_while_a_new_part_is_transcribed_are_kept()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 3);
        var earlier = rec.ReadTranscript()!; // what the job read before transcribing
        core.EditSegment(rec.Directory, 1, "corrected meanwhile");

        var (_, kept) = JobRunner.SaveText(rec, earlier, from: 3, "pt", 10, [new(3, 4, "the new part")]);

        Assert.Equal(3, kept);
        Assert.Equal(["old 0", "corrected meanwhile", "old 2", "the new part"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
    }

    [Fact]
    public void Speakers_go_over_the_corrected_text_and_a_typed_name_wins()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 2);
        var transcribed = rec.ReadTranscript()!;
        core.EditSegment(rec.Directory, 0, "corrected meanwhile");
        core.VoiceProfiles.SetRecording("recording_other", new Dictionary<string, (string, double[])> { ["SPEAKER_00"] = ("Ana", [1, 0]) });
        core.SaveSpeakerNames(rec.Directory, new Dictionary<string, string> { ["SPEAKER_01"] = "Typed" });

        var note = JobRunner.SaveSpeakers(rec, transcribed, ["SPEAKER_01", "SPEAKER_01"], 0,
            new Dictionary<string, double[]> { ["SPEAKER_01"] = [1, 0] }, core.VoiceProfiles);

        Assert.Null(note);
        var segments = rec.ReadTranscript()!.Segments;
        Assert.Equal("corrected meanwhile", segments[0].Text);
        Assert.All(segments, s => Assert.Equal("SPEAKER_01", s.Speaker));
        Assert.Equal("Typed", rec.ReadSpeakerNames()["SPEAKER_01"]);
    }

    /// Starts `change` on another thread in the middle of a step, and gives it time to get in: with
    /// the lock it waits for the step to end, without it the step writes over what it did.
    sealed class Meanwhile(Action change)
    {
        Thread? thread;
        Exception? failed;

        public void Start()
        {
            thread = new Thread(() =>
            {
                try { change(); }
                catch (Exception e) { failed = e; }
            });
            thread.Start();
            thread.Join(TimeSpan.FromMilliseconds(500));
        }

        public void Finish()
        {
            Assert.NotNull(thread); // the step got to the middle
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "the change never got in");
            Assert.Null(failed);
        }
    }

    [Fact]
    public void A_correction_made_as_the_job_saves_the_new_text_is_kept()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 2);
        var edit = new Meanwhile(() => core.EditSegment(rec.Directory, 0, "corrected"));

        JobRunner.SaveText(rec, rec.ReadTranscript(), from: 2, "pt", 10, [new(2, 3, "new")], edit.Start);
        edit.Finish();

        Assert.Equal(["corrected", "old 1", "new"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
    }

    [Fact]
    public void A_correction_made_as_the_job_saves_the_speakers_is_kept()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 2);
        var edit = new Meanwhile(() => core.EditSegment(rec.Directory, 0, "corrected"));

        JobRunner.SaveSpeakers(rec, rec.ReadTranscript()!, ["SPEAKER_01", "SPEAKER_01"], 0, null, core.VoiceProfiles, edit.Start);
        edit.Finish();

        var segments = rec.ReadTranscript()!.Segments;
        Assert.Equal("corrected", segments[0].Text);
        Assert.All(segments, s => Assert.Equal("SPEAKER_01", s.Speaker));
    }

    [Fact]
    public void A_correction_made_as_speaker_names_are_saved_is_kept()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 2);
        var edit = new Meanwhile(() => core.EditSegment(rec.Directory, 0, "corrected"));
        core.SavingNames = edit.Start;

        core.SaveSpeakerNames(rec.Directory, new Dictionary<string, string> { ["SPEAKER_00"] = "Ana" });
        edit.Finish();

        Assert.Equal("corrected", rec.ReadTranscript()!.Segments[0].Text);
    }

    [Fact]
    public void A_name_typed_as_the_job_applies_the_voice_profiles_wins()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 1);
        var typed = new Meanwhile(() => core.SaveSpeakerNames(rec.Directory, new Dictionary<string, string> { ["SPEAKER_00"] = "Typed" }));

        Assert.Null(JobRunner.ApplyVoices(rec, new Dictionary<string, double[]> { ["SPEAKER_00"] = [1, 0] }, core.VoiceProfiles, typed.Start));
        typed.Finish();

        Assert.Equal("Typed", rec.ReadSpeakerNames()["SPEAKER_00"]);
    }

    [Fact]
    public void A_voice_profile_deleted_as_a_job_ends_does_not_come_back()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 1);
        core.VoiceProfiles.SetRecording("recording_other", new Dictionary<string, (string, double[])> { ["SPEAKER_00"] = ("Ana", [1, 0]) });
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Bruno" });
        var delete = new Meanwhile(() => core.DeleteVoiceProfile("Ana"));
        core.VoiceProfiles.Saving = delete.Start;

        Assert.Null(JobRunner.ApplyVoices(rec, new Dictionary<string, double[]> { ["SPEAKER_00"] = [0, 1] }, core.VoiceProfiles));
        delete.Finish();

        Assert.Equal(["Bruno"], core.VoiceProfiles.Summary().Select(p => p.Name));
    }

    [Fact]
    public void Many_edits_are_saved_once_or_not_at_all()
    {
        var core = Core();
        var rec = Recording("recording_20261224_100000", 500);
        var saves = 0;
        core.RecordingChanged += (_, _) => saves++;

        Assert.Throws<ArgumentOutOfRangeException>(() => core.EditSegments(rec.Directory, [new(0, "x"), new(500, "y")]));
        Assert.Equal("old 0", rec.ReadTranscript()!.Segments[0].Text);

        core.EditSegments(rec.Directory, Enumerable.Range(0, 500).Select(i => new SegmentEdit(i, "new " + i)).ToList());

        Assert.Equal(1, saves);
        var last = rec.ReadTranscript()!.Segments[499];
        Assert.Equal(("new 499", "old 499"), (last.Text, last.OriginalText));
    }

    [Fact]
    public async Task Many_edits_cross_the_pipe_in_one_call()
    {
        var ct = TestContext.Current.CancellationToken;
        var core = Core();
        var rec = Recording("recording_20261224_100000", 3);
        var pipe = Ipc.NewWorkerPipeName();
        _ = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);
        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), ct);
        using var rpc = Ipc.Attach(stream);
        var api = rpc.Attach<IHostApi>();
        rpc.StartListening();
        await api.HelloAsync(Ipc.ContractVersion, ClientKind.App, ct);

        await api.EditSegmentsAsync(rec.Directory, [new(0, "um"), new(2, "três")], ct);

        Assert.Equal(["um", "old 1", "três"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
    }

    [Fact]
    public void Nothing_is_recreated_for_a_recording_deleted_meanwhile()
    {
        var rec = Recording("recording_20261224_100000", 1);
        var transcribed = rec.ReadTranscript()!;
        Directory.Delete(rec.Directory, true);

        Assert.ThrowsAny<IOException>(() => JobRunner.SaveSpeakers(rec, transcribed, ["You"], 0, null, Core().VoiceProfiles));

        Assert.False(Directory.Exists(rec.Directory));
    }

    /// The lock only helps when nothing writes around it.
    [Fact]
    public void Transcripts_and_speaker_names_are_only_written_through_the_store()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Witnix.slnx"))) root = root.Parent;
        Assert.SkipWhen(root is null, "the sources are not here");
        var direct = new System.Text.RegularExpressions.Regex(@"(?<!RecordingStore)\.(SaveTranscript|WriteSpeakerNames|WriteTranscript)\(");

        var found = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) is not ("RecordingStore.cs" or "RecordingFolder.cs"))
            .Where(f => direct.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName);

        Assert.Empty(found);
    }

    [Fact]
    public async Task Voice_profiles_saved_at_once_are_all_kept()
    {
        var core = Core();

        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Task.Run(() => core.VoiceProfiles.SetRecording("recording_" + i,
            new Dictionary<string, (string, double[])> { ["SPEAKER_00"] = ("Ana " + i, [1, 0, i]) }))));

        Assert.Equal(30, core.VoiceProfiles.Summary().Count);
    }
}
