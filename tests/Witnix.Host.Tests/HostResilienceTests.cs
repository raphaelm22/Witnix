using System.Diagnostics;
using System.IO.Pipes;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// A passing error must not end the Host nor stop the queue of transcriptions.
[Collection("HostLog")]
public class HostResilienceTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-resilience-").FullName;
    readonly CancellationTokenSource exit = new();

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    HostCore Core() => new(new AppPaths(home), new MemorySecrets(), exit);

    string Recording(string name)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(home, "recordings", name)).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, DateTime.Now));
        return rec.Directory;
    }

    static async Task Until(Func<bool> condition, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), what);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    /// A file the Host may be writing at this moment: null then, to look again.
    static string? Written(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [Fact]
    public async Task Clients_that_leave_at_once_do_not_end_the_pipe()
    {
        var ct = TestContext.Current.CancellationToken;
        var core = Core();
        var pipe = Ipc.NewWorkerPipeName();
        var serving = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);

        var sw = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (sw.Elapsed < TimeSpan.FromSeconds(3) && !serving.IsCompleted)
                try
                {
                    using var c = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    c.Connect(200);
                }
                catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { }
        }, ct)));

        Assert.False(serving.IsCompleted, serving.Exception?.GetBaseException().Message);
        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), ct);
        using var rpc = Ipc.Attach(stream);
        var api = rpc.Attach<IHostApi>();
        rpc.StartListening();
        Assert.Equal(Ipc.ContractVersion, (await api.HelloAsync(Ipc.ContractVersion, ClientKind.App, ct)).ContractVersion);
    }

    [Fact]
    public async Task A_held_jobs_file_does_not_stop_the_queue()
    {
        var core = Core();
        await using var worker = new WorkerSupervisor("none.exe");
        var ran = new List<string>();
        FileStream? held = null;
        var runner = new JobRunner(core, worker)
        {
            Job = (dir, _) =>
            {
                held ??= new FileStream(core.Paths.Jobs, FileMode.Open, FileAccess.Read, FileShare.Read);
                lock (ran) ran.Add(Path.GetFileName(dir));
                return Task.FromResult<JobProblem?>(null);
            },
        };
        core.Queue.Enqueue(Recording("recording_20261224_100000"));
        var loop = runner.RunAsync(exit.Token);
        try
        {
            await Until(() => { lock (ran) return ran.Count == 1; }, "the first job did not run");
            core.Queue.Enqueue(Recording("recording_20261224_110000"));
            await Until(() => { lock (ran) return ran.Count == 2; }, $"the second job did not run; loop {loop.Status}");
            await Until(() => core.State.CurrentJob is null, "the job stayed as the current one");
            Assert.False(loop.IsCompleted);
        }
        finally
        {
            held?.Dispose();
        }
        // and the file is put right once it is let go of
        await Until(() => Written(core.Paths.Jobs) == "[]", "jobs.json was not rewritten");
    }

    [Fact]
    public void A_corrupt_jobs_file_is_kept_aside()
    {
        var path = Path.Combine(home, "jobs.json");
        File.WriteAllText(path, "[\"C:\\\\rec");

        var queue = new JobQueue(path);

        Assert.Empty(queue.Snapshot());
        Assert.Equal("[\"C:\\\\rec", File.ReadAllText(path + ".bak"));
    }

    [Fact]
    public async Task A_jobs_file_held_for_a_moment_at_start_is_waited_for()
    {
        var path = Path.Combine(home, "jobs.json");
        File.WriteAllText(path, "[\"a\"]");
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var letGo = Later.Run(150, held.Dispose);

        var queue = new JobQueue(path);

        Assert.Equal(["a"], queue.Snapshot());
        await letGo;
    }

    [Fact]
    public async Task A_jobs_file_held_past_the_wait_loses_no_job()
    {
        var path = Path.Combine(home, "jobs.json");
        File.WriteAllText(path, "[\"a\"]");
        JobQueue queue;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            queue = new JobQueue(path);
            queue.Enqueue("b");
        }

        await Until(() => queue.Snapshot().Count == 2, "the jobs on disk were not taken back");
        Assert.Equal(["a", "b"], queue.Snapshot());
        await Until(() => new JobQueue(path).Snapshot() is ["a", "b"], "jobs.json was not rewritten");
    }

    [Fact]
    public async Task Jobs_taken_off_before_the_file_is_read_do_not_come_back()
    {
        var path = Path.Combine(home, "jobs.json");
        File.WriteAllText(path, "[\"a\",\"b\",\"c\"]");
        JobQueue queue;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            queue = new JobQueue(path);
            queue.Complete("A"); // done, cancelled or deleted
            queue.Complete("c");
            queue.Enqueue("c"); // and asked for again
        }

        await Until(() => new JobQueue(path).Snapshot() is ["b", "c"], "jobs.json was not rewritten");
        Assert.Equal(["b", "c"], queue.Snapshot());
    }

    [Fact]
    public void A_delete_that_fails_keeps_a_job_the_queue_has_not_read_yet()
    {
        var core = Core();
        var dir = Recording("recording_20261224_100000");
        File.WriteAllText(core.Paths.Jobs, System.Text.Json.JsonSerializer.Serialize(new[] { dir }));
        JobQueue queue;
        using (new FileStream(core.Paths.Jobs, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            core = Core();
            core.WithJobStopped(dir, () => false);
            queue = core.Queue;
            queue.Enqueue("other");
        }

        SpinWait.SpinUntil(() => queue.Snapshot().Count == 2, TimeSpan.FromSeconds(10));
        Assert.Equal([dir, "other"], queue.Snapshot());
    }

    static TimeSpan Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        return sw.Elapsed;
    }

    static readonly TimeSpan AtOnce = TimeSpan.FromMilliseconds(500);

    [Fact]
    public void A_held_jobs_file_keeps_no_caller_waiting()
    {
        var path = Path.Combine(home, "jobs.json");
        File.WriteAllText(path, "[\"a\"]");
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var queue = new JobQueue(path);

        // long enough to meet a retry in the middle of its second of waiting
        var sw = Stopwatch.StartNew();
        var worst = TimeSpan.Zero;
        for (var i = 0; sw.Elapsed < TimeSpan.FromSeconds(2.5); i++)
        {
            var took = Time(() => { queue.Enqueue("b" + i % 3); queue.Snapshot(); queue.Complete("b" + i % 3); });
            if (took > worst) worst = took;
            Thread.Sleep(20);
        }

        Assert.True(worst < AtOnce, $"a caller waited {worst.TotalMilliseconds:0} ms");
    }

    [Fact]
    public async Task The_jobs_are_read_while_another_change_is_written()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows refuses to replace an open file");
        var path = Path.Combine(home, "jobs.json");
        var queue = new JobQueue(path);
        queue.Enqueue("a");
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var writing = Later.Run(0, () => queue.Enqueue("b"));
        Thread.Sleep(200); // inside its second of waiting for the file

        var took = Time(() => queue.Snapshot());
        var enqueued = Time(() => queue.Enqueue("c"));
        await writing;
        held.Dispose();

        Assert.True(took < AtOnce && enqueued < AtOnce, $"waited {took.TotalMilliseconds:0} and {enqueued.TotalMilliseconds:0} ms");
        // and the last write is the newest
        await Until(() => new JobQueue(path).Snapshot() is ["a", "b", "c"], "jobs.json was not rewritten");
    }

    [Fact]
    public void A_timer_callback_that_throws_is_logged_and_runs_again()
    {
        var runs = 0;
        var guarded = HostLog.Guarded("check", () =>
        {
            runs++;
            throw new InvalidOperationException("boom");
        });

        guarded(null);
        guarded(null);

        Assert.Equal(2, runs);
    }

    [Fact]
    public void An_unhandled_exception_is_written_to_the_log()
    {
        var logs = Path.Combine(home, "logs");
        var text = "";
        // HostLog is one per process and other tests point it elsewhere
        for (var i = 0; i < 20 && !text.Contains("boom-unhandled", StringComparison.Ordinal); i++)
        {
            HostLog.Init(logs);
            HostLog.Unhandled(new InvalidOperationException("boom-unhandled"), terminating: true);
            text = LogFiles.Text(logs);
        }

        Assert.Contains("boom-unhandled", text);
    }
}
