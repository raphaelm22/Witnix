namespace Witnix.Host.Tests;

/// The Host's log as a test reads it. HostLog is one per process: tests running beside this one
/// write to the same file, so it is read without getting in their way, and it holds their lines
/// too. A test looks for its own.
static class LogFiles
{
    public static string Text(string logs) => string.Concat(Directory.GetFiles(logs, "host-*.log").Select(f =>
    {
        using var file = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(file).ReadToEnd();
    }));

    /// The lines that hold `what`, without their time.
    public static List<string> Lines(string logs, string what) =>
        [.. Text(logs).Split(Environment.NewLine).Where(l => l.Contains(what, StringComparison.Ordinal)).Select(l => l[13..])];

    /// At the end of a test: what another one is writing just now may stay in the temp folder.
    public static void Delete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
