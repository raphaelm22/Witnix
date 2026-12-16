using System.Diagnostics;
using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Search;

namespace Witnix.Mcp;

/// The Host, for what only it knows: search by meaning (it is started, as the app does, when it
/// is not running) and the meeting being recorded, its live text and turning that on (only when
/// it is running: if it is not, nothing is being recorded). Connected on first use and again
/// after the Host went away.
sealed class HostConnection : ISemanticSearch, ILiveTranscripts, INotesWriter, IDisposable
{
    readonly SemaphoreSlim gate = new(1, 1);
    JsonRpc? rpc;
    IHostApi? api;

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var host = await ConnectAsync(startHost: true, ct);
        return await host!.SearchAsync(query, semantic: true, ct);
    }

    public async Task<LiveMeeting?> GetLiveAsync(CancellationToken ct)
    {
        if (await ConnectAsync(startHost: false, ct) is not { } host) return null;
        var state = await host.GetStateAsync(ct);
        if (state.Recording == RecordingStatus.Idle || state.RecordingDirectory is null) return null;
        var text = await host.GetLiveTranscriptAsync(ct);
        return new LiveMeeting(state.RecordingDirectory, state.LiveTranscribing, text?.Segments ?? []);
    }

    public async Task StartLiveAsync(CancellationToken ct)
    {
        var host = await ConnectAsync(startHost: false, ct) ?? throw new InvalidOperationException("Witnix is not running, so nothing is being recorded.");
        await host.SetLiveTranscriptionAsync(true, ct);
    }

    /// Through the Host, the only writer: it starts, as for search, when it is not running.
    public async Task AddNotesAsync(string recordingDirectory, string? title, string author, string text, CancellationToken ct)
    {
        var host = await ConnectAsync(startHost: true, ct);
        await host!.AddNotesAsync(recordingDirectory, title, author, text, ct);
    }

    async Task<IHostApi?> ConnectAsync(bool startHost, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (api is not null && rpc is { IsDisposed: false }) return api;
            rpc?.Dispose();
            System.IO.Pipes.NamedPipeClientStream stream;
            try
            {
                stream = await Ipc.ConnectAsync(Ipc.HostPipeName(), TimeSpan.FromMilliseconds(500), ct);
            }
            catch (TimeoutException) when (!startHost)
            {
                return null;
            }
            catch (TimeoutException)
            {
                var path = Path.Combine(AppContext.BaseDirectory, Ipc.Executable("Witnix.Host"));
                if (!File.Exists(path)) throw new InvalidOperationException("Witnix is not running and its Host was not found next to the MCP server");
                Process.Start(HostStart(path))?.Dispose();
                stream = await Ipc.ConnectAsync(Ipc.HostPipeName(), TimeSpan.FromSeconds(30), ct);
            }
            rpc = Ipc.Attach(stream);
            var attached = rpc.Attach<IHostApi>();
            rpc.StartListening();
            await attached.HelloAsync(Ipc.ContractVersion, ct);
            return api = attached;
        }
        finally
        {
            gate.Release();
        }
    }

    /// On macOS the app is opened, in the menu bar, and it starts the Host: started from here, the
    /// Host would run with the permissions (microphone, system audio) of the AI tool, not Witnix's.
    static ProcessStartInfo HostStart(string path)
    {
        var contents = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        return OperatingSystem.IsMacOS() && contents is { Name: "Contents", Parent: { Extension: ".app" } bundle }
            ? new ProcessStartInfo("/usr/bin/open", ["-g", "-a", bundle.FullName, "--args", "--tray"]) { UseShellExecute = false }
            : new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
    }

    public void Dispose() => rpc?.Dispose();
}
