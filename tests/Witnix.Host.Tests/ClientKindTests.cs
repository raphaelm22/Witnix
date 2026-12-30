using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Only the app is reopened when it crashes: an AI tool's MCP server connects to the same pipe.
public sealed class ClientKindTests : IDisposable
{
    static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);

    readonly string home = Directory.CreateTempSubdirectory("tt-client-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly string pipe = Ipc.NewWorkerPipeName();
    readonly HostCore core;
    int opened;

    public ClientKindTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { RelaunchDelay = TimeSpan.Zero };
        core.RelaunchUi = () => Interlocked.Increment(ref opened);
    }

    public void Dispose()
    {
        exit.Cancel();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    async Task<HostService> Connected(ClientKind kind)
    {
        var client = new HostService(core);
        await client.HelloAsync(Ipc.ContractVersion, kind, Ct);
        return client;
    }

    // what a client process does: connects, speaks, and its process ends
    async Task OverThePipe(Func<JsonRpc, Task> speak)
    {
        _ = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);
        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), Ct);
        using var rpc = Ipc.Attach(stream);
        await speak(rpc);
    }

    [Fact]
    public async Task An_mcp_client_that_leaves_does_not_open_the_app()
    {
        await OverThePipe(async rpc =>
        {
            var api = rpc.Attach<IHostApi>();
            rpc.StartListening();
            await api.HelloAsync(Ipc.ContractVersion, ClientKind.Tool, Ct);
        });
        await Task.Delay(Settle, Ct);
        Assert.Equal(0, opened);
    }

    [Fact]
    public async Task An_app_that_drops_off_the_pipe_is_reopened()
    {
        await OverThePipe(async rpc =>
        {
            var api = rpc.Attach<IHostApi>();
            rpc.StartListening();
            await api.HelloAsync(Ipc.ContractVersion, ClientKind.App, Ct);
        });
        await Task.Delay(Settle, Ct);
        Assert.Equal(1, opened);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task An_app_that_crashes_is_reopened_with_tools_connected(int tools)
    {
        for (var i = 0; i < tools; i++) await Connected(ClientKind.Tool);
        (await Connected(ClientKind.App)).Dispose(); // no goodbye: it crashed
        await Task.Delay(Settle, Ct);
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task An_app_that_is_back_before_the_wait_ends_is_not_opened_again()
    {
        var wait = new TaskCompletionSource();
        core.RelaunchWait = _ => wait.Task;
        (await Connected(ClientKind.App)).Dispose();
        await Connected(ClientKind.App);
        wait.SetResult();
        await core.Relaunching;
        Assert.Equal(0, opened);
    }

    [Fact]
    public async Task A_client_that_leaves_before_its_hello_does_not_count()
    {
        await Connected(ClientKind.Tool);
        new HostService(core).Dispose();
        await Task.Delay(Settle, Ct);
        Assert.Equal(0, opened);
    }

    [Fact]
    public async Task A_client_that_does_not_say_what_it_is_is_a_tool()
    {
        var client = new HostService(core);
        await client.HelloAsync(Ipc.ContractVersion, ct: Ct);
        client.Dispose();
        await Task.Delay(Settle, Ct);
        Assert.Equal(0, opened);
    }

    [Fact]
    public async Task An_old_client_is_told_of_the_version_and_not_of_a_missing_method()
    {
        await OverThePipe(async rpc =>
        {
            rpc.StartListening();
            // the Hello of contract 22 and before: the version alone
            var e = await Assert.ThrowsAsync<RemoteInvocationException>(() => rpc.InvokeWithCancellationAsync<HostHello>("HelloAsync", [22], Ct));
            Assert.Contains($"IPC contract version mismatch: this side is {Ipc.ContractVersion}, the other is 22", e.Message);
        });
    }
}
