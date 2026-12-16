using System.Diagnostics;
using StreamJsonRpc;
using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// The real Worker executable, started the way the Host starts it.
public class WorkerProcessTests
{
    static string WorkerPath => Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker"));

    [Fact]
    public async Task Supervisor_starts_the_worker_and_kill_stops_it_at_once()
    {
        await using var sup = new WorkerSupervisor(WorkerPath);
        var hello = await sup.StartAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Ipc.ContractVersion, hello.ContractVersion);
        using var p = Process.GetProcessById(hello.ProcessId);

        sup.Kill();
        Assert.True(p.WaitForExit(5000));
    }

    [Fact]
    public async Task The_worker_exits_once_nobody_used_it_for_a_while()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var sup = new WorkerSupervisor(WorkerPath) { IdleTimeout = TimeSpan.FromMilliseconds(300) };
        using (var a = await sup.AcquireAsync(ct))
        using (await sup.AcquireAsync(ct)) // two at once share one Worker
        {
            Assert.Same(a.Api, sup.Api);
        }
        var pid = sup.ProcessId!.Value;

        using (await sup.AcquireAsync(ct)) // back within the wait: the same Worker
        {
            await Task.Delay(600, ct); // in use longer than the wait: still alive
            Assert.Equal(pid, sup.ProcessId);
        }
        using var p = Process.GetProcessById(pid);
        Assert.True(p.WaitForExit(10_000)); // returned: it exits after the wait
        Assert.Null(sup.ProcessId);

        using var again = await sup.AcquireAsync(ct); // and starts again when needed
        Assert.NotEqual(pid, sup.ProcessId);
    }

    [Fact]
    public async Task Supervisor_restarts_a_dead_worker()
    {
        await using var sup = new WorkerSupervisor(WorkerPath);
        var first = await sup.StartAsync(TestContext.Current.CancellationToken);
        sup.Kill();
        var second = await sup.StartAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(first.ProcessId, second.ProcessId);
    }

    [Fact]
    public async Task Worker_refuses_a_caller_without_the_secret()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipe = Ipc.NewWorkerPipeName();
        using var p = StartWorker(pipe, "the-real-secret");
        try
        {
            await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(30), ct);
            using var rpc = Ipc.Attach(stream);
            var api = rpc.Attach<IWorkerApi>();
            rpc.StartListening();

            await Assert.ThrowsAsync<RemoteInvocationException>(() => api.HelloAsync(Ipc.ContractVersion, "a-guess", ct));
            await Assert.ThrowsAsync<RemoteInvocationException>(() => api.ShutdownAsync(ct));
        }
        finally
        {
            p.Kill();
        }
    }

    [Fact]
    public async Task Worker_refuses_another_contract_version()
    {
        var ct = TestContext.Current.CancellationToken;
        var pipe = Ipc.NewWorkerPipeName();
        using var p = StartWorker(pipe, "s3cret");
        try
        {
            await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(30), ct);
            using var rpc = Ipc.Attach(stream);
            var api = rpc.Attach<IWorkerApi>();
            rpc.StartListening();
            await Assert.ThrowsAsync<RemoteInvocationException>(() => api.HelloAsync(Ipc.ContractVersion + 1, "s3cret", ct));
        }
        finally
        {
            p.Kill();
        }
    }

    [Fact]
    public async Task Worker_exits_when_the_host_goes_away()
    {
        using var p = StartWorker(Ipc.NewWorkerPipeName(), "s3cret");
        p.StandardInput.Close(); // what happens to a Worker's stdin when the Host process dies
        await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
        Assert.True(p.HasExited);
    }

    static Process StartWorker(string pipe, string secret)
    {
        var psi = new ProcessStartInfo(WorkerPath) { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipe);
        var p = Process.Start(psi)!;
        p.StandardInput.WriteLine(secret);
        p.StandardInput.Flush();
        return p;
    }
}
