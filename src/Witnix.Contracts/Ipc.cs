using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Security.Principal;
using StreamJsonRpc;

namespace Witnix.Contracts;

/// Named-pipe JSON-RPC between the three processes. Every pipe is created with
/// PipeOptions.CurrentUserOnly, so no other user's process can connect to it.
public static class Ipc
{
    /// Bumped on any breaking change to IHostApi or IWorkerApi. The three executables ship in
    /// one package, so a mismatch means a half-applied update: the connection is refused.
    public const int ContractVersion = 23;

    /// The Host's pipe, one per Windows user (pipe names are machine-wide).
    /// On macOS it is a socket in the app's folder: a plain name would go to $TMPDIR, which an
    /// AI tool can set differently for the MCP server it starts.
    public static string HostPipeName()
    {
        if (OperatingSystem.IsWindows()) return HostName();
        var dir = new Witnix.Core.Settings.AppPaths().OwnDir;
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "host.sock");
    }

    /// The name of the mutex that keeps the Host to one per user. On macOS "Local" would be one
    /// per launch: every app started from the Finder is a session of its own.
    public static string HostMutexName() => (OperatingSystem.IsWindows() ? "Local\\" : "Global\\") + HostName();

    static string HostName() => "Witnix.Host." + UserKey();

    /// A fresh Worker pipe name; the Host passes it on the Worker's command line.
    /// Shorter outside Windows, where the whole path of the socket has to fit in 104 characters.
    public static string NewWorkerPipeName() =>
        OperatingSystem.IsWindows() ? "Witnix.Worker." + Guid.NewGuid().ToString("N") : "Witnix." + Guid.NewGuid().ToString("N")[..16];

    /// The file name of one of Witnix's executables here.
    public static string Executable(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    static string UserKey() =>
        OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName : Environment.UserName;

    public static NamedPipeServerStream CreateServerStream(string pipeName) =>
        new(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public static async Task<NamedPipeClientStream> ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken ct = default)
    {
        var stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await stream.ConnectAsync(timeout, ct);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    /// The pipe of the Host that is running, or null when none is. That there is no pipe is only
    /// known by waiting for one, so that wait is short; it goes on, up to half a second, only when
    /// the Host's mutex says there is a Host: one that is starting, or busy with another client.
    public static async Task<NamedPipeClientStream?> TryConnectToHostAsync(string pipeName, string mutexName, CancellationToken ct = default)
    {
        try
        {
            return await ConnectAsync(pipeName, TimeSpan.FromMilliseconds(50), ct);
        }
        catch (TimeoutException)
        {
            if (!MutexExists(mutexName)) return null;
        }
        try
        {
            return await ConnectAsync(pipeName, TimeSpan.FromMilliseconds(450), ct);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    static bool MutexExists(string name)
    {
        try
        {
            if (!Mutex.TryOpenExisting(name, out var mutex)) return false;
            mutex.Dispose(); // not kept: a Host that starts must find itself the first
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // there, and not ours to open (a Host started as administrator)
        }
    }

    /// JSON-RPC over the stream, with System.Text.Json and header-delimited messages.
    // SystemTextJsonFormatter is flagged for trimming and NativeAOT as a whole; here every
    // contract type goes through the source-generated IpcJson context, and the UI's NativeAOT
    // build was checked against a running Host (connect, list, search)
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Contract types are serialized by the source-generated IpcJson context")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Contract types are serialized by the source-generated IpcJson context")]
    public static JsonRpc Attach(Stream stream)
    {
        // contract types through compile-time serializers (NativeAOT has no reflection-based ones)
        var formatter = new SystemTextJsonFormatter { JsonSerializerOptions = { TypeInfoResolver = IpcJson.Default } };
        return new JsonRpc(new HeaderDelimitedMessageHandler(stream, stream, formatter));
    }

    /// Serves one target per connection until ct is cancelled. Each connection gets its own
    /// target from the factory, and is dropped when the client disconnects. The target is
    /// described by the contract's generated shape, not by reflection (NativeAOT).
    /// A client that gives up while connecting costs only that connection: the loop goes on.
    /// Only the first pipe failing to be created ends it. `failing` hears of failures that
    /// keep coming.
    public static async Task ServeAsync<TContract>(string pipeName, Func<TContract> targetFactory, CancellationToken ct,
        Action<Exception>? failing = null)
        where TContract : class, PolyType.IShapeable<TContract>
    {
        var metadata = RpcTargetMetadata.FromShape<TContract>();
        var served = false;
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? stream = null;
            try
            {
                stream = CreateServerStream(pipeName);
                served = true;
                await stream.WaitForConnectionAsync(ct);
                failures = 0;
            }
            catch (OperationCanceledException)
            {
                if (stream is not null) await stream.DisposeAsync();
                break;
            }
            catch (Exception e) when (served && e is IOException or UnauthorizedAccessException)
            {
                if (stream is not null) await stream.DisposeAsync();
                if (++failures == 20) failing?.Invoke(e);
                // no tight loop on one that keeps failing
                if (failures > 3) await Task.Delay(Math.Min(10 * failures, 500), CancellationToken.None);
                continue;
            }
            var target = targetFactory();
            var rpc = Attach(stream);
            rpc.AddLocalRpcTarget(metadata, target, new JsonRpcTargetOptions { NotifyClientOfEvents = true });
            rpc.StartListening();
            _ = rpc.Completion.ContinueWith(_ =>
            {
                stream.Dispose();
                (target as IDisposable)?.Dispose(); // the target learns its client is gone
            }, TaskScheduler.Default);
        }
    }

    /// Thrown by HelloAsync when the two sides were built from different contracts.
    public sealed class VersionMismatchException(int mine, int theirs)
        : Exception($"IPC contract version mismatch: this side is {mine}, the other is {theirs}. Restart Witnix.");
}
