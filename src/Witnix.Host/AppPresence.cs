namespace Witnix.Host;

/// Whether the app is there: the UI connections, starting it again when it goes away without
/// saying goodbye, and the hooks that open it.
/// Lock: uiRelaunches protects the times of the last relaunches. No other lock is taken under it.
sealed class AppPresence(CancellationTokenSource exit)
{
    int uiConnections;
    readonly Queue<DateTime> uiRelaunches = new();

    /// Starts the UI again; set by Program (tests leave it null).
    public Action? RelaunchUi { get; set; }

    /// The wait before the UI is started again (tests shorten it).
    internal TimeSpan RelaunchDelay { get; set; } = TimeSpan.FromSeconds(2);

    internal Func<TimeSpan, Task> RelaunchWait { get; set; } = Task.Delay;

    internal Task Relaunching { get; private set; } = Task.CompletedTask;

    public void UiConnected() => Interlocked.Increment(ref uiConnections);

    /// A UI that went away without saying goodbye crashed: it is started again (at most 3 times
    /// in 10 minutes, so a UI that cannot start does not loop), and the recording goes on.
    public void UiDisconnected(bool cleanly)
    {
        if (Interlocked.Decrement(ref uiConnections) > 0 || cleanly || exit.IsCancellationRequested || RelaunchUi is null) return;
        lock (uiRelaunches)
        {
            while (uiRelaunches.Count > 0 && DateTime.UtcNow - uiRelaunches.Peek() > TimeSpan.FromMinutes(10)) uiRelaunches.Dequeue();
            if (uiRelaunches.Count >= 3) return;
            uiRelaunches.Enqueue(DateTime.UtcNow);
        }
        Relaunching = RelaunchWait(RelaunchDelay).ContinueWith(_ =>
        {
            // the app may have reconnected by itself meanwhile
            if (Volatile.Read(ref uiConnections) <= 0) RelaunchUi?.Invoke();
        }, TaskScheduler.Default);
    }

    /// Whether the app's window process is running; set by Program (tests leave it null). The
    /// MCP server can start the Host on its own, and a meeting is never recorded unseen.
    public Func<bool>? UiRunning { get; set; }

    /// Starts the app in the tray, its window hidden; set by Program (tests leave it null).
    public Action? OpenUiInTray { get; set; }
}
