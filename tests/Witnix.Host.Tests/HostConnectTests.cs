using System.Diagnostics;
using System.IO.Pipes;
using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// Finding the Host that is running: the app and the MCP server do it on every start.
public sealed class HostConnectTests
{
    readonly string pipe = Ipc.NewWorkerPipeName(); // any fresh name
    readonly string mutexName = "Local\\Witnix.Tests." + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task With_no_Host_the_answer_comes_at_once()
    {
        var sw = Stopwatch.StartNew();
        Assert.Null(await Ipc.TryConnectToHostAsync(pipe, mutexName, TestContext.Current.CancellationToken));
        Assert.True(sw.ElapsedMilliseconds < 400, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task A_Host_that_is_there_is_connected_to()
    {
        await using var server = Ipc.CreateServerStream(pipe);
        var accepted = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        await using var stream = await Ipc.TryConnectToHostAsync(pipe, mutexName, TestContext.Current.CancellationToken);
        Assert.NotNull(stream);
        await accepted;
    }

    [Fact]
    public async Task A_Host_that_is_not_listening_yet_is_waited_for()
    {
        using var mutex = new Mutex(false, mutexName);
        var connecting = Ipc.TryConnectToHostAsync(pipe, mutexName, TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;
        NamedPipeServerStream? server = null;
        Task? accepted = null;
        var listening = Later.Run(150, () => // past the short wait
        {
            server = Ipc.CreateServerStream(pipe);
            accepted = server.WaitForConnectionAsync(ct);
        });
        await using var stream = await connecting;
        await listening;
        await using var held = server;
        Assert.NotNull(stream);
        await accepted!;
    }

    [Fact]
    public async Task A_Host_that_never_listens_is_given_up_on()
    {
        using var mutex = new Mutex(false, mutexName);
        Assert.Null(await Ipc.TryConnectToHostAsync(pipe, mutexName, TestContext.Current.CancellationToken));
    }
}
