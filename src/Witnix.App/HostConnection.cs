using System.Diagnostics;
using StreamJsonRpc;
using Witnix.Contracts;

namespace Witnix.App;

/// The UI's link to the Host: starts the Host when it is not running, connects, and checks the
/// contract version.
sealed class HostConnection : IAsyncDisposable
{
    JsonRpc? rpc;

    public IHostApi? Api { get; private set; }
    public HostHello? Hello { get; private set; }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        System.IO.Pipes.NamedPipeClientStream stream;
        try
        {
            stream = await Ipc.ConnectAsync(Ipc.HostPipeName(), TimeSpan.FromMilliseconds(500), ct);
        }
        catch (TimeoutException)
        {
            StartHost();
            stream = await Ipc.ConnectAsync(Ipc.HostPipeName(), TimeSpan.FromSeconds(30), ct);
        }
        rpc = Ipc.Attach(stream);
        Api = rpc.Attach<IHostApi>();
        rpc.StartListening();
        Hello = await Api.HelloAsync(Ipc.ContractVersion, ct);
    }

    static void StartHost()
    {
        var path = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Witnix.Host.exe" : "Witnix.Host");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        rpc?.Dispose();
        return ValueTask.CompletedTask;
    }
}
