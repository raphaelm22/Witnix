namespace Witnix.Host;

/// A plain text log, ~/.witnix/logs/host-YYYYMMDD.log: recordings, device trouble and
/// job failures, for when something went wrong in a meeting and nobody was watching. Files
/// older than two weeks are deleted.
static class HostLog
{
    static readonly Lock gate = new();
    static string? dir;

    public static void Init(string logsDir)
    {
        dir = logsDir;
        try
        {
            Directory.CreateDirectory(logsDir);
            foreach (var f in Directory.GetFiles(logsDir, "host-*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Write(string message)
    {
        if (dir is null) return;
        var now = DateTime.Now;
        lock (gate)
        {
            try
            {
                File.AppendAllText(Path.Combine(dir, $"host-{now:yyyyMMdd}.log"), $"{now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// Records every exception that is about to end the Host (or was lost in a task). It only
    /// looks: the Host still ends as before.
    public static void Hook()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Unhandled(e.ExceptionObject, e.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, e) => Write($"unobserved task exception: {e.Exception}");
    }

    internal static void Unhandled(object exception, bool terminating) =>
        Write($"crash (terminating={terminating}): {exception}");

    /// A Timer callback that cannot end the process: what it throws is logged, and the next
    /// tick runs as usual.
    public static TimerCallback Guarded(string what, Action action) => _ =>
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Write($"{what} failed: {e}");
        }
    };
}
