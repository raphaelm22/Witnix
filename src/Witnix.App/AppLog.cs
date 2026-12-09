using Avalonia.Threading;
using Witnix.Core.Settings;

namespace Witnix.App;

/// ~/.witnix/logs/app-YYYYMMDD.log: what the window could not handle, for when it closes by
/// itself and nobody saw why. The Host has its own log beside it.
static class AppLog
{
    static readonly Lock gate = new();

    public static void Write(string message)
    {
        try
        {
            var dir = new AppPaths().Logs;
            var now = DateTime.Now;
            lock (gate)
            {
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, $"app-{now:yyyyMMdd}.log"), $"{now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* a log that cannot be written must not become the next crash */ }
    }

    /// Records every exception that is about to end the app (or was lost in a task). It only
    /// looks: the app still closes as before.
    public static void Hook()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write($"crash (terminating={e.IsTerminating}): {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Write($"unobserved task exception: {e.Exception}");
        Dispatcher.UIThread.UnhandledException += (_, e) => Write($"UI thread exception: {e.Exception}");
    }
}
