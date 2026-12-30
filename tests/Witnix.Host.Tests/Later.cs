namespace Witnix.Host.Tests;

/// What a test does while the code under test waits: a file let go of, a server that starts. On a
/// thread of its own, as Task.Delay needs the thread pool, which the whole suite running can keep
/// busy for longer than that code waits.
static class Later
{
    public static Task Run(int milliseconds, Action action) => Task.Factory.StartNew(() =>
    {
        Thread.Sleep(milliseconds);
        action();
    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
