using StreamJsonRpc;

namespace Witnix.App;

enum HostFailure
{
    /// The attempts ran out: the user can ask for more.
    GaveUp,
    /// The Host answered and refused us (another version): trying again changes nothing.
    Incompatible,
}

/// Keeps the app connected: when the Host drops, starts it again and reconnects, up to
/// Attempts times in Window (as the Host does for the app). Runs on the thread that calls it.
sealed class HostSupervisor(HostLink link, Func<CancellationToken, Task<HostSession>> connect,
    Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? utcNow = null)
{
    public const int Attempts = 3;
    static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? Task.Delay;
    readonly Func<DateTime> utcNow = utcNow ?? (() => DateTime.UtcNow);
    readonly List<DateTime> attempts = [];
    CancellationTokenSource stop = new();
    HostSession? session;
    Task reconnecting = Task.CompletedTask;

    /// The connection dropped; calls fail from here on.
    public event Action? Lost;
    public event Action? Restored;
    public event Action<HostFailure>? Failed;

    /// The first connection: its failure is the caller's to show.
    public Task StartAsync()
    {
        // Stop waits for it, as for any other attempt
        var first = ConnectFirstAsync();
        reconnecting = first;
        return first;
    }

    async Task ConnectFirstAsync()
    {
        var first = await connect(CancellationToken.None);
        if (stop.IsCancellationRequested) await ShutDownAsync(first);
        else Adopt(first);
    }

    /// The user's "Try again".
    public void Retry()
    {
        if (stop.IsCancellationRequested || !reconnecting.IsCompleted) return;
        attempts.Clear();
        reconnecting = ReconnectAsync();
    }

    /// Before quitting: nothing reconnects from here on. Ends once an attempt under way is over
    /// (a Host it started is told to exit).
    public Task StopAsync()
    {
        stop.Cancel();
        return reconnecting;
    }

    /// Quitting was called off (a shutdown that did not happen): supervision goes on, and a
    /// drop seen meanwhile is handled now.
    public void Resume()
    {
        if (!stop.IsCancellationRequested) return;
        stop = new();
        if (session is { Completion.IsCompleted: true } dead) Drop(dead);
        else if (session is null && reconnecting.IsCompleted) reconnecting = ReconnectAsync();
    }

    public void Dispose()
    {
        stop.Cancel();
        session?.Connection.Dispose();
    }

    void Adopt(HostSession adopted, bool restored = false)
    {
        session = adopted;
        link.Attach(adopted.Api);
        if (restored) Restored?.Invoke();
        _ = WatchAsync(adopted);
    }

    async Task WatchAsync(HostSession watched)
    {
        // however it ended, and back on the caller's thread
        await watched.Completion.ContinueWith(_ => { }, TaskScheduler.Default);
        if (stop.IsCancellationRequested || session != watched) return;
        Drop(watched);
    }

    void Drop(HostSession watched)
    {
        session = null;
        watched.Connection.Dispose();
        Lost?.Invoke();
        link.Detach();
        reconnecting = ReconnectAsync();
    }

    async Task ReconnectAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            attempts.RemoveAll(t => utcNow() - t >= Window);
            if (attempts.Count >= Attempts)
            {
                Failed?.Invoke(HostFailure.GaveUp);
                return;
            }
            try
            {
                if (attempts.Count > 0) await delay(TimeSpan.FromSeconds(2 * attempts.Count), stop.Token);
                attempts.Add(utcNow());
                // not cancelled by Stop: a Host already started is reached, to be told to exit
                var next = await connect(CancellationToken.None);
                if (stop.IsCancellationRequested)
                {
                    await ShutDownAsync(next);
                    continue; // over, unless resumed while that one was told to exit
                }
                Adopt(next, restored: true);
                return;
            }
            catch (RemoteRpcException e) when (e is not ConnectionLostException)
            {
                AppLog.Write("host refused the connection: " + e.Message);
                Failed?.Invoke(HostFailure.Incompatible);
                return;
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                AppLog.Write("reconnecting to the host: " + e);
            }
            catch (Exception) { return; }
        }
    }

    static async Task ShutDownAsync(HostSession late)
    {
        try { await late.Api.ShutdownAsync(); }
        catch (Exception) { /* it is gone already */ }
        late.Connection.Dispose();
    }
}
