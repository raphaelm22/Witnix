using System.Diagnostics;
using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// The job and live transcription share one Worker: losing it (a cancel, the watchdog, a crash)
/// must not end live transcription, and only that sends a job to the CPU.
public class WorkerLossTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-lost-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// One second of audio is one segment. A killed Worker breaks the call in flight.
    internal sealed class FakeWorker(Script script) : IWorkerApi, IDisposable
    {
        readonly TaskCompletionSource killed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public event EventHandler<WorkerProgress>? Progress;

        public void Dispose()
        {
            killed.TrySetResult();
            script.Killed?.Invoke();
        }

        async Task Alive(Task? work = null)
        {
            if (work is not null) await Task.WhenAny(work, killed.Task);
            if (killed.Task.IsCompleted) throw new ConnectionLostException();
        }

        public async Task<ModelsStatus> GetModelsStatusAsync(Device device, string? whisperModel, TranscriptionEngine engine, string? language, CancellationToken ct = default)
        {
            lock (script.Asked) script.Asked.Add((engine, language));
            lock (script.Models) script.Models.Add(whisperModel);
            if (script.StatusFails?.Invoke(script.Asked.Count) is { } fails) throw fails;
            await Alive();
            return script.Status?.Invoke(engine) ?? new([new("whisper", true, 1, false), new("vad", true, 1, false)],
                engine == TranscriptionEngine.Auto ? TranscriptionEngine.Whisper : engine);
        }

        public async Task<LiveResult> LiveTranscribeAsync(LiveRequest r, CancellationToken ct = default)
        {
            await Alive();
            lock (script.Live) script.Live.Add(r);
            if (Volatile.Read(ref script.LiveHold) is { } hold)
            {
                Interlocked.Increment(ref script.LiveHeld);
                await Alive(hold.Task);
            }
            if (script.LiveFails?.Invoke(Interlocked.Increment(ref script.LiveCalls)) is { } e) throw e;
            if (script.LiveAnswer?.Invoke(r) is { } answer) return answer;
            if (r.DoneUntil >= script.LiveSeconds * 16000L) return new([], r.DoneUntil, r.Peak);
            var at = r.DoneUntil / 16000;
            return new([new(at, at + 1, "live " + at)], r.DoneUntil + 16000, r.Peak, script.Detected);
        }

        public async Task<TranscriptionResult> TranscribeAsync(TranscribeRequest r, CancellationToken ct = default)
        {
            lock (script.Jobs) script.Jobs.Add(r);
            foreach (var p in script.Heard?.Invoke(script.Jobs.Count) ?? []) Progress?.Invoke(this, p);
            await Alive(script.Transcribing?.Invoke(script.Jobs.Count));
            var result = new TranscriptionResult([new(r.OffsetSeconds, r.OffsetSeconds + 1, "job")], 60, "CPU", 1, r.Engine, r.Language);
            return script.Result?.Invoke(result) ?? result;
        }

        public async Task<string[]> SimpleDiarizeAsync(SimpleDiarizeRequest r, CancellationToken ct = default)
        {
            Interlocked.Increment(ref script.SpeakerCalls);
            await Alive(script.Speakers?.Invoke(script.SpeakerCalls));
            return r.Segments.Select(_ => "You").ToArray();
        }

        public Task<WorkerHello> HelloAsync(int contractVersion, string secret, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetDevicesAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ModelsStatus> EnsureModelsAsync(bool diarization, string? huggingFaceToken, Device device, string? whisperModel, TranscriptionEngine engine, string? language, CancellationToken ct = default)
        {
            if (script.Ensure is not { } ensure) throw new NotSupportedException();
            ensure(engine, language);
            return Task.FromResult(script.Status!(engine));
        }
        public Task<DiarizationResult> DiarizeAsync(DiarizeRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EmbedResult> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class Script
    {
        public int LiveSeconds = 1000;
        public int LiveCalls;
        public Func<int, Exception?>? LiveFails;
        public Func<int, Task>? Transcribing;
        /// What the Worker says during the nth transcription, before that.
        public Func<int, WorkerProgress[]>? Heard;
        public Func<int, Task>? Speakers;
        public int SpeakerCalls;
        public Func<TimeSpan>? Awake;
        public TaskCompletionSource? LiveHold;
        public int LiveHeld;
        public readonly List<TranscribeRequest> Jobs = [];
        public readonly List<(TranscriptionEngine Engine, string? Language)> Asked = [];
        public readonly List<string?> Models = [];
        public readonly List<LiveRequest> Live = [];
        public Func<TranscriptionEngine, ModelsStatus>? Status;
        /// A download asked for; Status then says what is there.
        public Action<TranscriptionEngine, string?>? Ensure;
        public Func<int, Exception?>? StatusFails;
        /// The Worker is gone, and whoever killed it has not been told yet.
        public Action? Killed;
        public Func<TranscriptionResult, TranscriptionResult>? Result;
        public string? Detected;
        public Func<LiveRequest, LiveResult?>? LiveAnswer;
    }

    static WorkerSupervisor Supervisor(Script script) => new("stand-in") { StandIn = () => new FakeWorker(script) };

    static LiveTranscription Live(string dir, WorkerSupervisor worker) => new(dir, dir, 0, ct => worker.AcquireAsync(ct),
        "pt", Device.Auto, poll: TimeSpan.FromMilliseconds(10));

    static async Task Until(Func<bool> condition, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), what);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    HostCore Core()
    {
        var core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings { Output = { Directory = Path.Combine(home, "recordings") }, Diarization = { Enabled = false } });
        return core;
    }

    RecordingFolder Recording(string name, bool audio = true)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now));
        if (audio) File.WriteAllText(rec.PathOf("combined_audio.wav"), "");
        return rec;
    }

    static string[] Texts(LiveTranscription live) => live.Result.Segments.Select(s => s.Text).ToArray();

    static string[] Expected(int count) => Enumerable.Range(0, count).Select(i => "live " + i).ToArray();

    /// The job that lost its Worker asks for another while the thread that killed it is at it.
    [Fact]
    public async Task A_worker_being_killed_is_not_handed_out_again()
    {
        var script = new Script();
        await using var worker = Supervisor(script);
        var lost = await worker.EnsureRunningAsync(TestContext.Current.CancellationToken);
        IWorkerApi? next = null;
        script.Killed = () =>
        {
            script.Killed = null;
            next = worker.EnsureRunningAsync().GetAwaiter().GetResult();
        };

        worker.Kill();

        Assert.NotSame(lost, next);
        Assert.Same(next, worker.Api);
    }

    [Fact]
    public async Task Cancelling_a_job_does_not_end_live_transcription()
    {
        var core = Core();
        var script = new Script { Transcribing = _ => new TaskCompletionSource().Task };
        await using var worker = Supervisor(script);
        var runner = new JobRunner(core, worker);
        var live = Live(Recording("recording_20261224_110000").Directory, worker);
        core.Queue.Enqueue(Recording("recording_20261224_100000").Directory);
        var loop = runner.RunAsync(exit.Token);
        await Until(() => script.Jobs.Count == 1 && live.Result.DoneUntil >= 3 * 16000, "nothing running");

        // cancelled with a live step in flight
        var hold = new TaskCompletionSource();
        Volatile.Write(ref script.LiveHold, hold);
        await Until(() => Volatile.Read(ref script.LiveHeld) == 1, "no live step in flight");
        var at = live.Result.DoneUntil;
        Volatile.Write(ref script.LiveHold, null);
        runner.CancelCurrent();

        await Until(() => live.Result.DoneUntil >= at + 3 * 16000, $"live transcription stopped: {live.Failed}");
        live.Stop();
        await live.Running;
        Assert.Null(live.Failed);
        Assert.Equal(Expected(Texts(live).Length), Texts(live)); // none twice, none skipped
        Assert.Single(script.Jobs);
    }

    [Fact]
    public async Task A_step_that_works_starts_the_count_of_losses_again()
    {
        var script = new Script { LiveFails = call => call % 3 == 0 ? null : new ConnectionLostException() };
        await using var worker = Supervisor(script);
        var live = Live(Recording("recording_20261224_100000").Directory, worker);

        await Until(() => live.Result.DoneUntil >= 3 * 16000 || live.Running.IsCompleted, "no progress");
        live.Stop();
        await live.Running;

        Assert.Null(live.Failed);
        Assert.Equal(Expected(Texts(live).Length), Texts(live));
    }

    [Fact]
    public async Task A_Worker_lost_after_Stop_is_no_failure()
    {
        var hold = new TaskCompletionSource();
        var script = new Script { LiveHold = hold, LiveFails = _ => new ConnectionLostException() };
        await using var worker = Supervisor(script);
        var live = Live(Recording("recording_20261224_100000").Directory, worker);
        await Until(() => Volatile.Read(ref script.LiveHeld) == 1, "no live step in flight");

        live.Stop();
        hold.SetResult();
        await live.Running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Null(live.Failed);
        Assert.Equal(1, script.LiveCalls);
    }

    [Fact]
    public async Task After_three_losses_in_a_row_the_job_uses_what_was_done()
    {
        var core = Core();
        var script = new Script { LiveFails = call => call > 2 ? new ConnectionLostException() : null };
        await using var worker = Supervisor(script);
        var rec = Recording("recording_20261224_100000");
        var live = Live(rec.Directory, worker);

        await live.Running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.NotNull(live.Failed);
        Assert.Equal(5, script.LiveCalls);
        var runner = new JobRunner(core, worker);
        core.AddLive(rec.Directory, live);
        core.Queue.Enqueue(rec.Directory);
        _ = runner.RunAsync(exit.Token);
        await Until(() => core.Queue.Snapshot().Count == 0, "the job did not end");
        Assert.Equal(2, Assert.Single(script.Jobs).OffsetSeconds);
        Assert.Equal(["live 0", "live 1", "job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
    }

    async Task<(List<TranscribeRequest> Jobs, JobProblem? Problem, bool Retried)> RunJob(RecordingFolder rec, Script script)
    {
        var core = Core();
        await using var worker = Supervisor(script);
        var retried = false;
        core.StateChanged += (_, s) => retried |= s.CurrentJob?.Stage == JobStages.RetryOnCpu;
        core.Queue.Enqueue(rec.Directory);
        _ = new JobRunner(core, worker) { Awake = script.Awake ?? (() => TimeSpan.Zero), WatchPeriod = TimeSpan.FromMilliseconds(20) }.RunAsync(exit.Token);
        await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null, "the job did not end");
        return (script.Jobs, core.State.JobProblem, retried);
    }

    [Fact]
    public async Task A_worker_that_dies_during_a_job_gets_one_retry_on_the_cpu()
    {
        var script = new Script();
        // the call in flight breaks, as it does when the pipe does
        script.Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask;

        var (jobs, error, _) = await RunJob(Recording("recording_20261224_100000"), script);

        Assert.Equal(2, jobs.Count);
        Assert.Equal(Device.Cpu, jobs[1].Device);
        Assert.Null(error);
    }

    [Fact]
    public async Task An_error_the_worker_answers_with_is_not_retried()
    {
        var script = new Script { Transcribing = _ => throw new RemoteInvocationException("driver", -32000, errorData: null) };

        var (jobs, error, _) = await RunJob(Recording("recording_20261224_100000"), script);

        Assert.Single(jobs);
        Assert.Equal(JobErrors.Failed, error!.Code);
        Assert.Contains("driver", error.Detail);
    }

    [Fact]
    public async Task A_recording_without_audio_fails_at_once()
    {
        var (jobs, error, retried) = await RunJob(Recording("recording_20261224_100000", audio: false), new Script());

        Assert.Empty(jobs);
        Assert.False(retried);
        Assert.Equal(JobErrors.NoAudio, error!.Code);
    }

    [Fact]
    public async Task A_transcript_that_cannot_be_saved_is_not_transcribed_again()
    {
        var rec = Recording("recording_20261224_100000");
        using var held = new FileStream(rec.PathOf(RecordingFolder.TranscriptFile + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None);

        var (jobs, error, retried) = await RunJob(rec, new Script());

        Assert.Single(jobs);
        Assert.False(retried);
        Assert.NotNull(error);
    }

    static WorkerProgress Batch(int done, double from, double until, string text) =>
        new(WorkerStage.Transcribe, done, 3, "GPU", [new(from, until, text)], until);

    [Fact]
    public async Task The_second_attempt_goes_on_from_the_batches_the_first_one_finished()
    {
        var rec = Recording("recording_20261224_100000");
        var script = new Script
        {
            Heard = call => call == 1 ? [new(WorkerStage.Transcribe, 0, 3, "GPU", [], 0), Batch(1, 0, 20, "one"), Batch(2, 25, 40, "two")] : [],
            Transcribing = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask,
        };

        var (jobs, problem, retried) = await RunJob(rec, script);

        Assert.True(retried);
        Assert.Null(problem);
        Assert.Equal([0, 40], jobs.Select(j => j.OffsetSeconds));
        Assert.Equal(["one", "two", "job"], rec.ReadTranscript()!.Segments.Select(s => s.Text));
    }

    [Fact]
    public async Task A_worker_lost_after_the_text_was_saved_does_not_transcribe_again()
    {
        var rec = Recording("recording_20261224_100000");
        var script = new Script { Speakers = call => call == 1 ? throw new ConnectionLostException() : Task.CompletedTask };

        var (jobs, problem, retried) = await RunJob(rec, script);

        Assert.True(retried);
        Assert.Null(problem);
        Assert.Single(jobs);
        Assert.Equal(2, script.SpeakerCalls);
        Assert.Equal("You", Assert.Single(rec.ReadTranscript()!.Segments).Speaker);
    }

    [Fact]
    public async Task With_the_text_saved_only_the_speakers_are_said_to_be_missing()
    {
        var rec = Recording("recording_20261224_100000");
        var (_, problem, _) = await RunJob(rec, new Script { Speakers = _ => throw new ConnectionLostException() });

        Assert.Equal((rec.Directory, JobErrors.Speakers), (problem!.RecordingDirectory, problem.Code));
        Assert.Equal("job", Assert.Single(rec.ReadTranscript()!.Segments).Text);
    }

    [Fact]
    public async Task A_worker_that_only_takes_long_is_left_to_finish()
    {
        var now = TimeSpan.Zero;
        var finish = new TaskCompletionSource();
        var script = new Script { Transcribing = _ => finish.Task, Awake = () => now };
        var job = RunJob(Recording("recording_20261224_100000"), script);
        await Until(() => script.Jobs.Count == 1, "not transcribing");

        now = TimeSpan.FromMinutes(9); // three times what used to end it
        await Task.Delay(200, TestContext.Current.CancellationToken);
        finish.SetResult();
        var (jobs, problem, retried) = await job;

        Assert.Single(jobs);
        Assert.False(retried);
        Assert.Null(problem);
    }

    [Fact]
    public async Task A_worker_that_hangs_is_replaced_and_hanging_again_is_said()
    {
        var now = TimeSpan.Zero;
        var script = new Script { Transcribing = _ => new TaskCompletionSource().Task, Awake = () => now };
        var job = RunJob(Recording("recording_20261224_100000"), script);
        await Until(() => script.Jobs.Count == 1, "not transcribing");
        now += TimeSpan.FromMinutes(11);
        await Until(() => script.Jobs.Count == 2, "not tried again");
        Assert.Equal(Device.Cpu, script.Jobs[1].Device);
        now += TimeSpan.FromMinutes(11); // the CPU is waited for longer
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(job.IsCompleted);
        now += TimeSpan.FromMinutes(11);

        Assert.Equal(JobErrors.Stuck, (await job).Problem!.Code);
    }

    [Fact]
    public async Task A_problem_goes_when_its_recording_is_transcribed_again_or_the_user_closes_it()
    {
        var core = Core();
        var fails = true;
        await using var worker = Supervisor(new Script());
        var runner = new JobRunner(core, worker) { Job = (_, _) => fails ? throw new IOException("disk") : Task.FromResult<JobProblem?>(null) };
        var (one, other) = (Recording("recording_20261224_100000").Directory, Recording("recording_20261224_110000").Directory);
        _ = runner.RunAsync(exit.Token);
        async Task Run(string dir)
        {
            core.Queue.Enqueue(dir);
            await Until(() => core.Queue.Snapshot().Count == 0 && core.State.CurrentJob is null, "the job did not end");
        }

        await Run(one);
        Assert.Equal(one, core.State.JobProblem?.RecordingDirectory);
        fails = false;
        await Run(other);
        Assert.Equal(one, core.State.JobProblem?.RecordingDirectory); // still without its text
        await Run(one);
        Assert.Null(core.State.JobProblem);

        fails = true;
        await Run(one);
        core.DismissError();
        Assert.Null(core.State.JobProblem);
    }
}
