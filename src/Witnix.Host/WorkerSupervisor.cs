using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using StreamJsonRpc;
using Witnix.Contracts;

namespace Witnix.Host;

/// The Worker itself was lost (it died, was killed, or its pipe broke), as opposed to a call it
/// answered with an error, or a file of the Host's own: only this is worth trying again.
sealed class WorkerLostException(Exception inner) : Exception("The transcription engine stopped: " + inner.Message, inner)
{
    /// Whether `e`, thrown by talking to the Worker, means that.
    public static bool Is(Exception e) => e is ConnectionLostException or ObjectDisposedException or IOException;
}

/// Starts the Worker, proves to it who we are, and starts it again when it died. Killing the
/// process is also how a job is cancelled: OpenVINO cannot stop in the middle of a batch.
/// The Worker holds the models in memory (gigabytes), so it lives only while used: each use
/// takes a lease, and once the last one is returned the Worker exits after IdleTimeout (a short
/// wait, so the next job in the queue or the next live step does not load the models again).
sealed class WorkerSupervisor(string workerPath, params string[] extraArgs) : IAsyncDisposable
{
    readonly SemaphoreSlim starting = new(1, 1);
    Process? process;
    JsonRpc? rpc;
    int users;
    CancellationTokenSource? idle;

    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(45);

    /// Tests stand in for the Worker process: each call starts a new one, which Kill disposes.
    internal Func<IWorkerApi>? StandIn { get; init; }

    /// The running Worker for one use (a job, a live step, a search), started when needed.
    /// Disposing the lease returns it.
    public async Task<Lease> AcquireAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref users);
        Interlocked.Exchange(ref idle, null)?.Cancel();
        try
        {
            return new Lease(this, await EnsureRunningAsync(ct));
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (WorkerLostException.Is(e) || e is TimeoutException))
        {
            Release();
            throw new WorkerLostException(e);
        }
        catch
        {
            Release();
            throw;
        }
    }

    void Release()
    {
        if (Interlocked.Decrement(ref users) > 0) return;
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref idle, cts)?.Cancel();
        _ = StopWhenIdleAsync(cts.Token);
    }

    async Task StopWhenIdleAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(IdleTimeout, ct);
            await starting.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        try
        {
            if (Volatile.Read(ref users) > 0 || process is null) return;
            HostLog.Write("worker idle: stopped, its memory is freed");
            await StopAsync();
        }
        finally
        {
            starting.Release();
        }
    }

    public sealed class Lease(WorkerSupervisor owner, IWorkerApi api) : IDisposable
    {
        int returned;

        public IWorkerApi Api { get; } = api;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref returned, 1) == 0) owner.Release();
        }
    }

    public IWorkerApi? Api { get; private set; }
    public int? ProcessId => process is { HasExited: false } p ? p.Id : null;

    /// The current Worker's progress events, across restarts.
    public event EventHandler<WorkerProgress>? Progress;

    bool Alive => StandIn is not null ? Api is not null : process is { HasExited: false } && rpc is { IsDisposed: false } && Api is not null;

    /// The running Worker, started (again) when needed.
    public async Task<IWorkerApi> EnsureRunningAsync(CancellationToken ct = default)
    {
        await starting.WaitAsync(ct);
        try
        {
            if (!Alive) await StartCoreAsync(ct);
            return Api!;
        }
        finally
        {
            starting.Release();
        }
    }

    public async Task<WorkerHello> StartAsync(CancellationToken ct = default)
    {
        await starting.WaitAsync(ct);
        try
        {
            return await StartCoreAsync(ct);
        }
        finally
        {
            starting.Release();
        }
    }

    async Task<WorkerHello> StartCoreAsync(CancellationToken ct)
    {
        await StopAsync();
        if (StandIn is { } start)
        {
            Api = start();
            Api.Progress += (_, p) => Progress?.Invoke(this, p);
            return new WorkerHello(Ipc.ContractVersion, "stand-in", 0);
        }
        var pipe = Ipc.NewWorkerPipeName();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var psi = new ProcessStartInfo(workerPath)
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipe);
        foreach (var a in extraArgs) psi.ArgumentList.Add(a);
        process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {workerPath}");
        // the secret goes on stdin, not the command line, which other processes can read;
        // stdin stays open: the Worker exits when it closes
        await process.StandardInput.WriteLineAsync(secret.AsMemory(), ct);
        await process.StandardInput.FlushAsync(ct);

        var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(30), ct);
        rpc = Ipc.Attach(stream);
        Api = rpc.Attach<IWorkerApi>();
        Api.Progress += (_, p) => Progress?.Invoke(this, p);
        rpc.StartListening();
        var hello = await Api.HelloAsync(Ipc.ContractVersion, secret, ct);
        if (hello.ContractVersion != Ipc.ContractVersion)
            throw new Ipc.VersionMismatchException(Ipc.ContractVersion, hello.ContractVersion);
        return hello;
    }

    /// What the Worker has cost so far, for the log: its CPU time tells a busy one from a hung one,
    /// and memory that is not resident tells of a computer short of it. Null when there is none.
    public string? Usage()
    {
        try
        {
            if (process is not { HasExited: false } p) return null;
            p.Refresh();
            return FormattableString.Invariant($"CPU time {p.TotalProcessorTime.TotalSeconds:0} s, memory {p.WorkingSet64 >> 20} MB of {p.PrivateMemorySize64 >> 20} MB resident");
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return null; // it is ending
        }
    }

    /// Kills the Worker at once. Used for cancel and for a Worker that stopped answering.
    public void Kill()
    {
        if (StandIn is not null)
        {
            // forgotten first: who is told by its end asks for another at once
            var killed = Api;
            Api = null;
            (killed as IDisposable)?.Dispose();
            return;
        }
        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                // until it is gone, it still holds its files (model cache, audio)
                process.WaitForExit(10_000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
            HostLog.Write("the Worker could not be stopped: " + e.Message);
        }
    }

    public async Task StopAsync()
    {
        if (Api is not null && process is { HasExited: false })
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Api.ShutdownAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or RemoteRpcException or ConnectionLostException or ObjectDisposedException) { }
        }
        Kill();
        rpc?.Dispose();
        process?.Dispose();
        rpc = null;
        process = null;
        Api = null;
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
