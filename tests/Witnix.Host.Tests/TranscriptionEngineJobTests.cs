using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using static Witnix.Host.Tests.WorkerLossTests;

namespace Witnix.Host.Tests;

/// Which engine a job runs with, what it leaves in the recording and what the user is told.
public sealed class TranscriptionEngineJobTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-engine-job-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    HostCore Core(TranscriptionEngine engine = TranscriptionEngine.Auto, string? language = "pt", string model = "small.en")
    {
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings
        {
            Output = { Directory = Path.Combine(home, "recordings") },
            Diarization = { Enabled = false },
            Transcription = { Engine = engine, Language = language, Model = model },
        });
        return core;
    }

    RecordingFolder Recording(string name = "recording_20261230_100000")
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now));
        var metadata = rec.LoadMetadata()!;
        metadata.Stop(DateTime.Now, 60, new Dictionary<string, string>());
        rec.WriteMetadata(metadata);
        File.WriteAllText(rec.PathOf("combined_audio.wav"), "");
        return rec;
    }

    static ModelsStatus Status(TranscriptionEngine engine, string? unavailable = null) =>
        new([new("whisper", true, 1, false), new("vad", true, 1, false)], engine, unavailable);

    static async Task Until(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "the job did not end");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    async Task<JobProblem?> RunQueued(HostCore core, Script script)
    {
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        _ = new JobRunner(core, worker).RunAsync(exit.Token);
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);
        return core.State.JobProblem;
    }

    [Fact]
    public async Task The_engine_the_worker_resolves_is_used_and_recorded()
    {
        var core = Core();
        var rec = Recording();
        var script = new Script { Status = _ => Status(TranscriptionEngine.Light) };
        core.Queue.Enqueue(rec.Directory);

        var problem = await RunQueued(core, script);

        Assert.Null(problem);
        Assert.Equal((TranscriptionEngine.Auto, "pt"), script.Asked[0]);
        // the language as chosen: an English-only Whisper model says nothing about the light engine
        Assert.Equal((TranscriptionEngine.Light, "pt"), (script.Jobs[0].Engine, script.Jobs[0].Language));
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
        Assert.Equal("pt", rec.ReadTranscript()!.Language);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_light_engine_that_cannot_be_used_keeps_the_text_and_says_so(bool knownBefore)
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var script = knownBefore
            ? new Script { Status = _ => Status(TranscriptionEngine.Whisper, "blocked") }
            : new Script { Result = r => r with { Engine = TranscriptionEngine.Whisper, LightFailed = "blocked" } };
        core.Queue.Enqueue(rec.Directory);

        var problem = await RunQueued(core, script);

        Assert.Equal((JobErrors.LightEngine, "blocked"), (problem?.Code, problem?.Detail));
        Assert.Equal("job", Assert.Single(rec.ReadTranscript()!.Segments).Text);
        Assert.Equal("whisper", (string?)rec.LoadMetadata()!.Node["transcribed_with"]);
    }

    [Fact]
    public async Task Asked_for_the_best_quality_Whisper_does_the_whole_recording_and_the_request_is_gone()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribedWith = TranscriptionEngine.Light;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        var script = new Script();
        core.Enqueue(rec.Directory, bestQuality: true);
        Assert.True(rec.LoadMetadata()!.BestQuality); // kept until the text is there

        await RunQueued(core, script);

        Assert.Equal((TranscriptionEngine.Whisper, 0d), (script.Jobs[0].Engine, script.Jobs[0].OffsetSeconds));
        var after = rec.LoadMetadata()!;
        Assert.False(after.BestQuality);
        Assert.Null(after.TranscribeFrom);
        Assert.Equal(TranscriptionEngine.Whisper, after.TranscribedWith);
    }

    [Theory]
    [InlineData("small", "large-v3-turbo")]
    [InlineData("tiny.en", "large-v3-turbo")]
    [InlineData("medium", "medium")]
    public async Task The_best_quality_announces_and_uses_the_same_model(string configured, string used)
    {
        var core = Core(TranscriptionEngine.Light, language: configured.EndsWith(".en") ? "en" : "pt", model: configured);
        var script = new Script();
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        core.Worker = worker;

        await core.GetModelsStatusAsync(bestQuality: true, TestContext.Current.CancellationToken);
        core.Enqueue(Recording().Directory, bestQuality: true);
        _ = new JobRunner(core, worker).RunAsync(exit.Token);
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);

        Assert.Equal([used, used], script.Models);
        Assert.Equal(used, Assert.Single(script.Jobs).WhisperModel);
    }

    [Fact]
    public async Task The_best_quality_of_a_continued_meeting_discards_the_live_text_still_waiting()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        var script = new Script { Status = e => Status(e) };
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var live = new LiveTranscription(rec.Directory, rec.Directory, 30, ct => worker.AcquireAsync(ct), "pt", Device.Auto,
            poll: TimeSpan.FromMilliseconds(10), engine: TranscriptionEngine.Light);
        await Until(() => live.Result.DoneUntil >= 3 * 16000);
        live.Stop();
        core.AddLive(rec.Directory, live);
        core.Enqueue(rec.Directory, bestQuality: true);

        _ = new JobRunner(core, worker).RunAsync(exit.Token);
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);

        Assert.Equal(0, Assert.Single(script.Jobs).OffsetSeconds);
        Assert.Equal(["job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
        Assert.Equal(TranscriptionEngine.Whisper, rec.LoadMetadata()!.TranscribedWith);
        Assert.Null(core.TakeLive(rec.Directory)); // not left for a later job
    }

    [Fact]
    public async Task The_request_for_the_best_quality_outlives_a_host_that_quits_during_the_speakers()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var script = new Script { Speakers = _ => new TaskCompletionSource().Task };
        core.Enqueue(rec.Directory, bestQuality: true);
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var loop = new JobRunner(core, worker).RunAsync(exit.Token);
        await Until(() => script.SpeakerCalls == 1);

        Assert.True(rec.LoadMetadata()!.BestQuality); // the text is saved, the job is not over
        exit.Cancel();
        await loop;

        Assert.True(rec.LoadMetadata()!.BestQuality);
        Assert.Single(core.Queue.Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_drops_the_request_and_stopping_the_job_to_delete_does_not(bool byUser)
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var script = new Script { Transcribing = _ => new TaskCompletionSource().Task };
        core.Enqueue(rec.Directory, bestQuality: true);
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var runner = new JobRunner(core, worker);
        _ = runner.RunAsync(exit.Token);
        await Until(() => script.Jobs.Count == 1);

        if (byUser) runner.CancelByUser();
        else runner.CancelCurrent();
        await Until(() => core.State.CurrentJob is null);

        Assert.Equal(!byUser, rec.LoadMetadata()!.BestQuality);
    }

    [Fact]
    public async Task A_job_that_fails_for_good_drops_the_request()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        core.Enqueue(rec.Directory, bestQuality: true);

        var problem = await RunQueued(core, new Script { Transcribing = _ => throw new RemoteInvocationException("driver", -32000, errorData: null) });

        Assert.Equal(JobErrors.Failed, problem?.Code);
        Assert.False(rec.LoadMetadata()!.BestQuality);
    }

    [Fact]
    public async Task A_held_metadata_file_does_not_end_the_job_loop()
    {
        var core = Core(TranscriptionEngine.Light);
        var (rec, next) = (Recording(), Recording("recording_20261230_110000"));
        FileStream? held = null;
        var script = new Script
        {
            Transcribing = call =>
            {
                if (call > 1) return Task.CompletedTask;
                held = new FileStream(rec.PathOf("metadata.json"), FileMode.Open, FileAccess.Read, FileShare.None);
                throw new RemoteInvocationException("driver", -32000, errorData: null);
            },
        };
        core.Enqueue(rec.Directory, bestQuality: true);
        core.Queue.Enqueue(next.Directory);

        try { await RunQueued(core, script); }
        finally { held?.Dispose(); }

        Assert.Equal("job", Assert.Single(next.ReadTranscript()!.Segments).Text);
    }

    [Fact]
    public async Task The_best_quality_asked_for_the_job_under_way_is_not_written()
    {
        var core = Core(TranscriptionEngine.Light);
        var (rec, waiting) = (Recording(), Recording("recording_20261230_110000"));
        var finish = new TaskCompletionSource();
        var script = new Script { Transcribing = call => call == 1 ? finish.Task : Task.CompletedTask };
        core.Queue.Enqueue(rec.Directory);
        core.Queue.Enqueue(waiting.Directory);
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        _ = new JobRunner(core, worker).RunAsync(exit.Token);
        await Until(() => script.Jobs.Count == 1);

        core.Enqueue(rec.Directory, bestQuality: true);
        core.Enqueue(waiting.Directory, bestQuality: true); // queued only: its job will read it

        Assert.False(rec.LoadMetadata()!.BestQuality);
        Assert.True(waiting.LoadMetadata()!.BestQuality);
        finish.SetResult();
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);
        Assert.Equal([TranscriptionEngine.Light, TranscriptionEngine.Whisper], script.Jobs.Select(j => j.Engine));
    }

    [Fact]
    public async Task Asking_again_without_it_drops_the_request_for_the_best_quality()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        core.Enqueue(rec.Directory, bestQuality: true);
        core.Enqueue(rec.Directory, bestQuality: false);
        var script = new Script();

        await RunQueued(core, script);

        Assert.Equal(TranscriptionEngine.Light, script.Jobs[0].Engine);
    }

    [Fact]
    public async Task A_new_part_leaves_a_text_partly_light_marked_as_light()
    {
        var core = Core(TranscriptionEngine.Whisper);
        var rec = Recording();
        var text = Transcript.Create("pt", 30);
        text.Add(0, 1, "before");
        rec.SaveTranscript(text);
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribedWith = TranscriptionEngine.Light;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        core.Queue.Enqueue(rec.Directory);

        await RunQueued(core, new Script());

        Assert.Equal(["before", "job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_worker_lost_in_the_light_engine_tries_again_with_Whisper_on_the_device_of_the_settings(bool stuck)
    {
        var core = Core();
        var rec = Recording();
        var now = TimeSpan.Zero;
        var script = new Script
        {
            Status = e => Status(e == TranscriptionEngine.Auto ? TranscriptionEngine.Light : e),
            Transcribing = call => call > 1 ? Task.CompletedTask
                : stuck ? new TaskCompletionSource().Task : throw new ConnectionLostException(),
        };
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        core.Queue.Enqueue(rec.Directory);
        _ = new JobRunner(core, worker) { Awake = () => now, WatchPeriod = TimeSpan.FromMilliseconds(20) }.RunAsync(exit.Token);
        await Until(() => script.Jobs.Count > 0);
        if (stuck) now += TimeSpan.FromMinutes(21);
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null);

        Assert.Equal([TranscriptionEngine.Light, TranscriptionEngine.Whisper], script.Jobs.Select(j => j.Engine));
        Assert.Equal(Device.Auto, script.Jobs[1].Device); // the GPU was not to blame
        Assert.Equal(JobErrors.LightEngine, core.State.JobProblem?.Code);
        Assert.Equal(TranscriptionEngine.Whisper, rec.LoadMetadata()!.TranscribedWith);
    }

    [Fact]
    public async Task What_the_lost_light_engine_had_delivered_is_kept_and_marked_as_light()
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var script = new Script
        {
            Heard = call => call == 1 ? [new(WorkerStage.Transcribe, 1, 3, "CPU", [new(0, 20, "one")], 20)] : [],
            Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask,
        };
        core.Queue.Enqueue(rec.Directory);

        await RunQueued(core, script);

        Assert.Equal(20, script.Jobs[1].OffsetSeconds);
        Assert.Equal(["one", "job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_part_the_light_engine_wrote_nothing_of_is_not_marked_as_light(bool lost)
    {
        var core = Core(TranscriptionEngine.Light);
        var rec = Recording();
        var text = Transcript.Create("pt", 30);
        text.Add(0, 1, "before");
        rec.SaveTranscript(text);
        var metadata = rec.LoadMetadata()!;
        metadata.TranscribeFrom = 30;
        rec.WriteMetadata(metadata);
        var script = lost
            // the engine tells where it starts before it has any text
            ? new Script
            {
                Heard = call => call == 1 ? [new(WorkerStage.Transcribe, 0, 3, "CPU", [], 30)] : [],
                Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask,
            }
            // the Worker's own switch does it all again: the batch is not in the text saved
            : new Script
            {
                Heard = _ => [new(WorkerStage.Transcribe, 1, 3, "CPU", [new(30, 40, "light")], 40)],
                Result = r => r with { Engine = TranscriptionEngine.Whisper, LightFailed = "stopped" },
            };
        core.Queue.Enqueue(rec.Directory);

        await RunQueued(core, script);

        Assert.Equal(["before", "job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
        Assert.Equal(TranscriptionEngine.Whisper, rec.LoadMetadata()!.TranscribedWith);
    }

    [Fact]
    public async Task A_worker_lost_after_it_had_gone_over_to_Whisper_tries_again_on_the_CPU()
    {
        var core = Core(TranscriptionEngine.Light);
        var script = new Script
        {
            Heard = call => call == 1 ? [new(WorkerStage.Load, 0, 1, "light"), new(WorkerStage.Load, 0, 1, "whisper")] : [],
            Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask,
        };
        core.Queue.Enqueue(Recording().Directory);

        var problem = await RunQueued(core, script);

        Assert.Equal(Device.Cpu, script.Jobs[1].Device);
        Assert.Null(problem);
    }

    [Fact]
    public async Task A_worker_lost_in_the_speakers_leaves_the_light_text_as_it_is()
    {
        var core = Core(TranscriptionEngine.Light);
        var script = new Script { Speakers = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask };
        var rec = Recording();
        core.Queue.Enqueue(rec.Directory);

        var problem = await RunQueued(core, script);

        Assert.Single(script.Jobs);
        Assert.Null(problem);
        Assert.Equal(TranscriptionEngine.Light, rec.LoadMetadata()!.TranscribedWith);
    }

    [Fact]
    public async Task A_worker_lost_before_the_engine_was_known_does_not_turn_automatic_into_light()
    {
        var core = Core();
        var script = new Script { StatusFails = call => call == 1 ? new ConnectionLostException() : null };
        core.Queue.Enqueue(Recording().Directory);

        await RunQueued(core, script);

        Assert.Equal(TranscriptionEngine.Whisper, Assert.Single(script.Jobs).Engine);
    }

    [Fact]
    public async Task Live_transcription_keeps_the_language_it_detected()
    {
        var script = new Script { Status = _ => Status(TranscriptionEngine.Light), Detected = "es" };
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var dir = Recording().Directory;
        var live = new LiveTranscription(dir, dir, 0, ct => worker.AcquireAsync(ct), null, Device.Auto,
            poll: TimeSpan.FromMilliseconds(10), engine: TranscriptionEngine.Auto);

        await Until(() => live.Result.DoneUntil >= 3 * 16000);
        live.Stop();
        await live.Running;

        Assert.Equal((TranscriptionEngine.Auto, (string?)null), script.Asked[0]);
        Assert.Equal((TranscriptionEngine.Light, null), (script.Live[0].Engine, script.Live[0].Language));
        Assert.Equal((TranscriptionEngine.Light, "es"), (script.Live[1].Engine, script.Live[1].Language));
        Assert.True(live.Light);
    }

    [Fact]
    public async Task A_live_language_nobody_is_sure_of_goes_over_to_Whisper_and_stays_there()
    {
        var script = new Script
        {
            Status = e => Status(e == TranscriptionEngine.Auto ? TranscriptionEngine.Light : e),
            LiveAnswer = r => r.Engine == TranscriptionEngine.Light ? new([], r.DoneUntil, r.Peak, LanguageUnsure: true) : null,
        };
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var dir = Recording().Directory;
        LiveTranscription Run(LiveTranscription.Progress? resume) => new(dir, dir, 0, ct => worker.AcquireAsync(ct), null, Device.Auto, resume,
            poll: TimeSpan.FromMilliseconds(10), engine: TranscriptionEngine.Auto);

        var live = Run(null);
        await Until(() => live.Result.DoneUntil >= 2 * 16000);
        live.Stop();
        await live.Running;
        var resumed = Run(live.Snapshot);
        var steps = script.Live.Count;
        await Until(() => script.Live.Count > steps);
        resumed.Stop();
        await resumed.Running;

        Assert.Equal(TranscriptionEngine.Light, script.Live[0].Engine);
        Assert.All(script.Live.Skip(1), r => Assert.Equal(TranscriptionEngine.Whisper, r.Engine));
        Assert.All(script.Asked.Skip(1), a => Assert.Equal(TranscriptionEngine.Whisper, a.Engine));
        Assert.False(live.Light); // Whisper wrote all of it
    }

    [Fact]
    public async Task A_language_chosen_after_live_was_unsure_brings_the_light_engine_back()
    {
        var script = new Script { Status = e => Status(e == TranscriptionEngine.Auto ? TranscriptionEngine.Light : e) };
        await using var worker = new WorkerSupervisor("stand-in") { StandIn = () => new FakeWorker(script) };
        var dir = Recording().Directory;

        var live = new LiveTranscription(dir, dir, 0, ct => worker.AcquireAsync(ct), "pt", Device.Auto,
            new LiveTranscription.Progress([], 0, 0, LanguageUnsure: true), poll: TimeSpan.FromMilliseconds(10), engine: TranscriptionEngine.Auto);
        await Until(() => live.Result.DoneUntil >= 16000);
        live.Stop();
        await live.Running;

        Assert.Equal((TranscriptionEngine.Light, "pt"), (script.Live[0].Engine, script.Live[0].Language));
    }

    [Fact]
    public void A_new_install_starts_on_automatic_and_an_updated_one_keeps_Whisper()
    {
        var paths = new AppPaths(home);
        Assert.Equal(TranscriptionEngine.Auto, new HostCore(paths, new MemorySecrets(), exit).Settings.Transcription.Engine);

        File.WriteAllText(paths.Settings, """{"transcription": {"model": "small"}}""");
        Assert.Equal(TranscriptionEngine.Whisper, new HostCore(paths, new MemorySecrets(), exit).Settings.Transcription.Engine);
    }

    [Theory]
    [InlineData("CPU,GPU:Intel Arc,CUDA:RTX 4070", "RTX 4070", "Intel Arc", null)]
    [InlineData("CPU,NPU,GPU:Intel Arc", null, "Intel Arc", null)]
    [InlineData("CPU,METAL:Apple M3", null, null, "Apple M3")]
    [InlineData("CPU,NPU", null, null, null)]
    public void The_GPUs_are_told_apart_among_the_devices(string devices, string? nvidia, string? intel, string? apple) =>
        Assert.Equal(new Gpus(nvidia, intel, apple), ModelsAndDiagnostics.UsableGpus(devices.Split(',')));
}
