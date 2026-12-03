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
}
