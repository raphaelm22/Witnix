using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using static Witnix.Host.Tests.WorkerLossTests;

namespace Witnix.Host.Tests;

/// What becomes of the live draft after Stop.
public sealed class LiveDraftJobTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-draft-job-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    HostCore Core(TranscriptionEngine engine, string? language = "pt", bool autoTranscribe = true, int minDuration = 10)
    {
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            Diarization = { Enabled = false },
            General = { AutoTranscribe = autoTranscribe },
            Transcription = { Engine = engine, LiveEngine = LiveEngine.Light, Language = language, MinDuration = minDuration },
        });
        return core;
    }

    RecordingFolder Recording(double seconds = 60)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_20261230_100000")).FullName);
        var metadata = RecordingMetadata.Start(rec, DateTime.Now);
        metadata.Stop(DateTime.Now, seconds, new Dictionary<string, string>());
        rec.WriteMetadata(metadata);
        File.WriteAllText(rec.PathOf("combined_audio.wav"), "");
        return rec;
    }

    static async Task Until(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "the job did not end");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    // live writes 3 s of draft, "live 0" to "live 2"
    static Script Script(TranscriptionEngine final) => new()
    {
        LiveSeconds = 3,
        Status = e => new([new("whisper", true, 1, false), new("vad", true, 1, false)], e == TranscriptionEngine.Auto ? final : e),
    };

    /// A recording stopped with the live text of one run, as the Host holds it.
    async Task<LiveTranscription> Live(HostCore core, WorkerSupervisor worker, RecordingFolder rec,
        TranscriptionEngine engine = TranscriptionEngine.Light, string? language = "pt", double offset = 0, LiveTranscription.Progress? resume = null)
    {
        var live = new LiveTranscription(rec.Directory, rec.Directory, offset, ct => worker.AcquireAsync(ct), language, Device.Auto, resume,
            poll: TimeSpan.FromMilliseconds(10), engine: engine, guess: () => "pt");
        await Until(() => live.Result.DoneUntil >= 3 * 16000);
        live.Stop();
        await live.Running;
        core.AddLive(rec.Directory, live);
        return live;
    }

    static WorkerSupervisor Supervisor(Script script) => new("stand-in") { StandIn = () => new FakeWorker(script) };

    JobRunner Start(HostCore core, WorkerSupervisor worker)
    {
        var runner = new JobRunner(core, worker);
        core.Runner = runner;
        _ = runner.RunAsync(exit.Token);
        return runner;
    }

    static Task Done(HostCore core) => Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);

    static string[] Texts(RecordingFolder rec) => rec.ReadTranscript()!.Segments.Select(s => s.Text).ToArray();

    [Fact]
    public async Task A_final_text_in_Whisper_starts_from_the_beginning_with_nothing_of_the_draft()
    {
        var core = Core(TranscriptionEngine.Auto);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec);
        var finish = new TaskCompletionSource();
        script.Transcribing = _ => finish.Task;
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);

        await Until(() => script.Jobs.Count == 1);
        // until the final text is there, the draft can be read
        Assert.Equal(["live 0", "live 1", "live 2"], core.Draft(rec.Directory)!.Segments.Select(s => s.Text));
        finish.SetResult();
        await Done(core);

        Assert.Equal((TranscriptionEngine.Whisper, 0d), (script.Jobs[0].Engine, script.Jobs[0].OffsetSeconds));
        Assert.Equal(["job"], Texts(rec));
        Assert.Null(rec.LoadMetadata()!.DraftFrom);
        Assert.Null(core.Draft(rec.Directory));
    }

    [Fact]
    public async Task A_final_text_in_the_light_engine_is_the_draft_and_only_the_tail_is_done()
    {
        var core = Core(TranscriptionEngine.Auto, language: null);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Light);
        script.LiveAnswer = r => r.DoneUntil < 3 * 16000
            ? new([new(r.DoneUntil / 16000, r.DoneUntil / 16000 + 1, "live")], r.DoneUntil + 16000, r.Peak, "es", 1, LanguageConfirmed: true)
            : null;
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, language: null);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        // in the language the draft was confirmed in, so that both ends of the text agree
        Assert.Equal((3d, "es"), (Assert.Single(script.Jobs).OffsetSeconds, script.Jobs[0].Language));
        Assert.Equal(["live", "live", "live", "job"], Texts(rec));
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
    }

    [Fact]
    public async Task A_draft_whose_language_was_never_sure_is_left_out_and_the_job_decides()
    {
        var core = Core(TranscriptionEngine.Auto, language: null);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Light);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, language: null);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal((0d, (string?)null), (Assert.Single(script.Jobs).OffsetSeconds, script.Jobs[0].Language));
        Assert.Equal(["job"], Texts(rec));
    }

    [Fact]
    public async Task Whisper_live_text_is_the_start_of_the_final_one_as_before()
    {
        var core = Core(TranscriptionEngine.Auto);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, TranscriptionEngine.Auto);
        Assert.Null(core.Draft(rec.Directory));
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal(3, Assert.Single(script.Jobs).OffsetSeconds);
        Assert.Equal(["live 0", "live 1", "live 2", "job"], Texts(rec));
    }

    /// The language saved with the text is where the next meeting's draft starts.
    [Fact]
    public async Task The_language_Whisper_heard_is_saved_with_its_text()
    {
        var core = Core(TranscriptionEngine.Auto, language: null);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        script.Result = r => r with { Language = "pt" };
        await using var worker = Supervisor(script);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal("pt", rec.ReadFinalTranscript()!.Language);
    }

    /// OpenVINO's Whisper does not say what it heard.
    [Theory]
    [InlineData(true, "es")]
    [InlineData(false, "")]
    public async Task Where_Whisper_does_not_say_the_language_a_draft_that_was_sure_of_it_does(bool sure, string saved)
    {
        var core = Core(TranscriptionEngine.Auto, language: null);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        script.LiveAnswer = r => r.DoneUntil < 3 * 16000
            ? new([new(r.DoneUntil / 16000, r.DoneUntil / 16000 + 1, "live")], r.DoneUntil + 16000, r.Peak, "es", 1, LanguageConfirmed: sure)
            : null;
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, language: null);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal(["job"], Texts(rec));
        Assert.Equal(saved, rec.ReadFinalTranscript()!.Language);
    }

    /// The live text is 3 s of the recording; the last words, misheard, are not to name it.
    [Theory]
    [InlineData(1, "")]
    [InlineData(10, "en")]
    public async Task A_language_heard_only_in_a_short_end_is_not_the_recording_s(int seconds, string saved)
    {
        var core = Core(TranscriptionEngine.Auto, language: null);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        script.Result = r => r with { Language = "en", Segments = [new(3, 3 + seconds, "job")] };
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, TranscriptionEngine.Auto, language: null);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal(["live 0", "live 1", "live 2", "job"], Texts(rec));
        Assert.Equal(saved, rec.ReadFinalTranscript()!.Language);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_engine_that_takes_over_from_the_light_one_redoes_the_draft_too(bool workerLost)
    {
        var core = Core(TranscriptionEngine.Auto);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Light);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec);
        if (workerLost) script.Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask;
        else script.Result = r => r.Engine == TranscriptionEngine.Light ? r with { Engine = TranscriptionEngine.Whisper, LightFailed = "blocked" } : r;
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal([(TranscriptionEngine.Light, 3d), (TranscriptionEngine.Whisper, 0d)], script.Jobs.Select(j => (j.Engine, j.OffsetSeconds)));
        Assert.Equal(["job"], Texts(rec));
        Assert.Equal(TranscriptionEngine.Whisper, rec.LoadMetadata()!.TranscribedWith);
        Assert.Equal(JobErrors.LightEngine, core.State.JobProblem?.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_final_job_cancelled_or_failed_leaves_the_draft_marked_and_asking_again_replaces_it(bool cancelled)
    {
        var core = Core(TranscriptionEngine.Auto);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec);
        script.Transcribing = call => call > 1 ? Task.CompletedTask
            : cancelled ? new TaskCompletionSource().Task : throw new RemoteInvocationException("driver", -32000, errorData: null);
        core.Queue.Enqueue(rec.Directory);
        var runner = Start(core, worker);
        await Until(() => script.Jobs.Count == 1);
        if (cancelled) runner.CancelByUser();
        await Done(core);

        // as the app finds it when opened again: nothing held in memory
        Assert.Equal(["live 0", "live 1", "live 2"], Texts(rec));
        Assert.Equal((0d, "pt"), (rec.LoadMetadata()!.DraftFrom, rec.ReadTranscript()!.Language));
        Assert.Null(rec.ReadFinalTranscript());
        Assert.True(HostCore.BringsNewText(rec));
        Assert.Throws<InvalidOperationException>(() => core.EditSegment(rec.Directory, 0, "x"));

        core.Enqueue(rec.Directory);
        await Done(core);

        Assert.Equal(0, script.Jobs[1].OffsetSeconds);
        Assert.Equal(["job"], Texts(rec));
        Assert.Null(rec.LoadMetadata()!.DraftFrom);
    }

    [Fact]
    public async Task A_job_stopped_to_delete_and_put_back_keeps_the_draft_for_later()
    {
        var core = Core(TranscriptionEngine.Auto);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec);
        script.Transcribing = _ => new TaskCompletionSource().Task;
        core.Queue.Enqueue(rec.Directory);
        var runner = Start(core, worker);
        await Until(() => script.Jobs.Count == 1);

        runner.CancelCurrent();
        await Until(() => core.State.CurrentJob is null);

        Assert.Null(rec.ReadTranscript());
        Assert.NotNull(core.Draft(rec.Directory));
    }

    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 120)]
    public async Task Without_a_job_the_draft_is_saved_and_marked(bool autoTranscribe, int minDuration)
    {
        var core = Core(TranscriptionEngine.Auto, autoTranscribe: autoTranscribe, minDuration: minDuration);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec);

        core.Concluded(rec, kept: true);

        Assert.Empty(core.Queue.Snapshot());
        Assert.Equal(["live 0", "live 1", "live 2"], Texts(rec));
        Assert.Equal(0, rec.LoadMetadata()!.DraftFrom);
    }

    [Fact]
    public async Task Whisper_live_text_without_a_job_is_not_saved()
    {
        var core = Core(TranscriptionEngine.Auto, autoTranscribe: false);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, TranscriptionEngine.Auto);

        core.Concluded(rec, kept: true);

        Assert.Null(rec.ReadTranscript());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_continued_meeting_keeps_the_final_text_and_only_its_new_part_is_a_draft(bool job)
    {
        var core = Core(TranscriptionEngine.Auto, autoTranscribe: job);
        var rec = Recording();
        var text = Transcript.Create("pt", 30);
        text.Add(0, 1, "corrected");
        rec.SaveTranscript(text);
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, offset: 30);
        if (job) script.Transcribing = _ => throw new RemoteInvocationException("driver", -32000, errorData: null);

        core.Concluded(rec, kept: true);
        if (job)
        {
            Start(core, worker);
            await Done(core);
        }

        Assert.Equal(["corrected", "live 0", "live 1", "live 2"], Texts(rec));
        Assert.Equal(30, rec.LoadMetadata()!.DraftFrom);
        Assert.Equal(["corrected"], rec.ReadFinalTranscript()!.Segments.Select(s => s.Text));
        core.EditSegment(rec.Directory, 0, "corrected again");

        script.Transcribing = null;
        core.Enqueue(rec.Directory);
        if (!job) Start(core, worker);
        await Done(core);

        Assert.Equal(30, script.Jobs[^1].OffsetSeconds);
        Assert.Equal(["corrected again", "job"], Texts(rec));
        Assert.Null(rec.LoadMetadata()!.DraftFrom);
    }

    [Fact]
    public async Task A_part_transcribed_after_a_draft_nobody_replaced_redoes_the_draft_too()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var text = Transcript.Create("pt", 30);
        text.Add(0, 1, "draft");
        rec.SaveTranscript(text);
        var metadata = rec.LoadMetadata()!;
        metadata.DraftFrom = 0;
        metadata.TranscribeFrom = 30; // continued since
        rec.WriteMetadata(metadata);
        var script = Script(final: TranscriptionEngine.Light);
        await using var worker = Supervisor(script);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal(0, Assert.Single(script.Jobs).OffsetSeconds);
        Assert.Equal(["job"], Texts(rec));
        // nothing is left to transcribe: the next part must not begin where this one did
        var after = rec.LoadMetadata()!;
        Assert.Equal((null, null), (after.TranscribeFrom, after.DraftFrom));
    }

    [Fact]
    public async Task A_prompt_set_to_always_does_not_run_on_a_draft()
    {
        var core = Core(TranscriptionEngine.Auto, autoTranscribe: false);
        var settings = core.Settings.Clone();
        settings.Ai.When = AiWhen.Always;
        settings.Ai.Prompts = [new AiPrompt { Id = "1", Name = "Summary", Text = "Sum it up." }];
        settings.Ai.DefaultPrompt = "1";
        core.SaveSettings(settings);
        core.AiSearchDirectories = () => [];
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec);
        core.Concluded(rec, kept: true);

        core.MeetingTranscribed(rec.Directory);

        Assert.Empty(core.State.PromptRuns ?? []);
    }

    [Fact]
    public async Task A_part_never_transcribed_before_the_one_followed_live_is_not_left_out()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribeFrom = 30; // continued, and nothing was ever written of what came before
        rec.WriteMetadata(metadata);
        var script = Script(final: TranscriptionEngine.Light);
        await using var worker = Supervisor(script);
        await Live(core, worker, rec, offset: 30);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await Done(core);

        Assert.Equal(0, Assert.Single(script.Jobs).OffsetSeconds);
        Assert.Equal(["job"], Texts(rec));
    }

    [Fact]
    public async Task A_download_of_the_live_drafts_model_is_not_the_jobs_progress()
    {
        var core = Core(TranscriptionEngine.Auto);
        var rec = Recording();
        var script = Script(final: TranscriptionEngine.Whisper);
        script.Heard = _ => [new WorkerProgress(WorkerStage.Download, 1, 2, "TinyASR")];
        var transcribing = new TaskCompletionSource();
        var finish = new TaskCompletionSource();
        script.Transcribing = _ =>
        {
            transcribing.SetResult();
            return finish.Task;
        };
        await using var worker = Supervisor(script);
        core.Queue.Enqueue(rec.Directory);
        Start(core, worker);
        await transcribing.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var job = core.State.CurrentJob!;
        finish.SetResult();
        await Done(core);

        Assert.Equal((JobStages.Transcribing, 0L, 0L), (job.Stage, (long)job.Done, (long)job.Total));
    }

    /// Recording the microphone, with a stand-in Worker for what is followed live.
    HostCore Recorder(WorkerSupervisor worker)
    {
        var core = Core(TranscriptionEngine.Auto, autoTranscribe: false);
        var settings = core.Settings.Clone();
        settings.General.MinRecordingLength = 0;
        core.SaveSettings(settings);
        core.Worker = worker;
        core.LivePoll = TimeSpan.FromMilliseconds(10);
        core.CaptureSources = () => (null, [new StopFailureTests.FakeMic()]);
        return core;
    }

    static readonly StartRecording Mic = new("mic", null, null, CaptureSystem: false);

    /// What an earlier part's live transcription left, its tracks in the recording's own folder.
    static LiveTranscription Earlier(string dir, WorkerSupervisor worker)
    {
        var run = new LiveTranscription(dir, dir, 0, ct => worker.AcquireAsync(ct), "pt", Device.Auto,
            new LiveTranscription.Progress([new(0, 1, "earlier")], 16000, 0.5f), poll: TimeSpan.FromMinutes(1));
        run.Stop();
        return run;
    }

    [Fact]
    public async Task A_new_part_lets_go_of_what_was_live_in_the_one_before()
    {
        await using var worker = Supervisor(Script(final: TranscriptionEngine.Whisper));
        var core = Recorder(worker);
        await core.StartRecordingAsync(Mic);
        var dir = (await core.StopRecordingAsync())!;
        core.AddLive(dir, Earlier(dir, worker));

        await core.StartRecordingAsync(Mic with { ContinueDirectory = dir });

        Assert.Null(core.FindLive(dir));
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task A_run_on_other_tracks_is_not_carried_on_from()
    {
        var script = Script(final: TranscriptionEngine.Whisper);
        await using var worker = Supervisor(script);
        var core = Recorder(worker);
        await core.StartRecordingAsync(Mic);
        var dir = (await core.StopRecordingAsync())!;
        await core.StartRecordingAsync(Mic with { ContinueDirectory = dir });
        core.AddLive(dir, Earlier(dir, worker));

        await core.SetLiveTranscriptionAsync(true);
        await Until(() => core.CurrentLiveTranscript()?.Segments.Count >= 3);

        Assert.Equal(0, script.Live[0].DoneUntil);
        Assert.DoesNotContain(core.CurrentLiveTranscript()!.Segments, s => s.Text == "earlier");
        await core.StopRecordingAsync();
    }

    [Fact]
    public void Settings_taken_from_the_Python_app_start_with_the_light_draft()
    {
        var paths = new AppPaths(home);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.PythonSettings)!);
        File.WriteAllText(paths.PythonSettings, """{"general": {"min_recording_length": 42}}""");

        var core = new HostCore(paths, new MemorySecrets(), exit);

        Assert.Equal((42, LiveEngine.Light), (core.Settings.General.MinRecordingLength, core.Settings.Transcription.LiveEngine));
    }

    [Theory]
    [InlineData(true)] // offline from the start
    [InlineData(false)]
    public async Task A_live_transcription_that_gave_up_says_whether_it_was_the_download(bool download)
    {
        var script = Script(final: TranscriptionEngine.Whisper);
        if (download)
        {
            script.Status = e => new([new("light", false, 1, false)], TranscriptionEngine.Light);
            script.Ensure = (_, _) => throw new InvalidDataException("no network");
        }
        else script.StatusFails = _ => new InvalidDataException("broken");
        await using var worker = Supervisor(script);
        var core = Recorder(worker);
        await core.StartRecordingAsync(Mic);

        await core.SetLiveTranscriptionAsync(true);
        await Until(() => core.State.LiveProblem is not null);

        Assert.Equal(download, core.State.LiveDownloadFailed);
        await core.StopRecordingAsync();
    }

    [Fact]
    public async Task A_meeting_followed_live_fetches_the_model_drafts_on_the_CPU_and_is_redone_after_Stop()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "on macOS Whisper always writes the live text: there is no draft");
        var core = Core(TranscriptionEngine.Auto, language: null, minDuration: 0);
        var settings = core.Settings.Clone();
        settings.General.MinRecordingLength = 0;
        core.SaveSettings(settings);
        var earlier = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", "recording_20261201_100000")).FullName);
        earlier.SaveTranscript(Transcript.Create("fr", 1));
        var there = false;
        var fetched = new List<(TranscriptionEngine, string?)>();
        var script = Script(final: TranscriptionEngine.Whisper);
        script.Status = e => new([new("light", there || e != TranscriptionEngine.Light, 1, false)],
            e == TranscriptionEngine.Auto ? TranscriptionEngine.Whisper : e);
        script.Ensure = (e, language) =>
        {
            fetched.Add((e, language));
            there = true;
        };
        await using var worker = Supervisor(script);
        core.Worker = worker;
        core.LivePoll = TimeSpan.FromMilliseconds(10);
        core.CaptureSources = () => (null, [new StopFailureTests.FakeMic()]);
        await core.StartRecordingAsync(new StartRecording("mic", null, null, CaptureSystem: false));

        await core.SetLiveTranscriptionAsync(true);
        await Until(() => core.CurrentLiveTranscript()?.Segments.Count == 3);
        Assert.True(core.State.LiveDraft);
        Assert.True(core.CurrentLiveTranscript()!.Draft);
        var dir = (await core.StopRecordingAsync())!;
        Start(core, worker);
        await Done(core);

        Assert.Equal([(TranscriptionEngine.Light, (string?)null)], fetched);
        Assert.All(script.Live, r => Assert.Equal((TranscriptionEngine.Light, "fr"), (r.Engine, r.Language)));
        Assert.Equal((TranscriptionEngine.Whisper, 0d), (Assert.Single(script.Jobs).Engine, script.Jobs[0].OffsetSeconds));
        Assert.Equal(["job"], Texts(new RecordingFolder(dir)));
        Assert.False(core.State.LiveDraft);
    }
}
