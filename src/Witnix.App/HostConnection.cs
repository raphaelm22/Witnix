using System.Diagnostics;
using StreamJsonRpc;
using Witnix.Contracts;

namespace Witnix.App;

/// One connection to the Host. Completion ends when it drops.
sealed record HostSession(IHostApi Api, Task Completion, IDisposable Connection);

/// Connects to the Host: starts it when it is not running, and checks the contract version.
static class HostConnection
{
    public static Task<HostSession> ConnectAsync(CancellationToken ct = default) =>
        ConnectAsync(Ipc.HostPipeName(), Ipc.HostMutexName(), StartHost, ct);

    public static async Task<HostSession> ConnectAsync(string pipeName, string mutexName, Action startHost, CancellationToken ct = default, TimeSpan? helloLimit = null)
    {
        var stream = await Ipc.TryConnectToHostAsync(pipeName, mutexName, ct);
        if (stream is null)
        {
            startHost();
            stream = await Ipc.ConnectAsync(pipeName, TimeSpan.FromSeconds(30), ct);
        }
        var rpc = Ipc.Attach(stream);
        try
        {
            var api = rpc.Attach<IHostApi>();
            rpc.StartListening();
            // a Host that accepts and never answers would leave the app "reconnecting" for ever
            await api.HelloAsync(Ipc.ContractVersion, ClientKind.App, ct).WaitAsync(helloLimit ?? TimeSpan.FromSeconds(30), ct);
            return new HostSession(api, rpc.Completion, rpc);
        }
        catch
        {
            rpc.Dispose();
            throw;
        }
    }

    static void StartHost()
    {
        var path = Path.Combine(AppContext.BaseDirectory, Ipc.Executable("Witnix.Host"));
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
    }
}
