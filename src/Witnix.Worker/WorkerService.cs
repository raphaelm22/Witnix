using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Witnix.Contracts;
using Witnix.Core.Settings;
using Witnix.Worker.Models;

namespace Witnix.Worker;

/// The Worker's RPC surface for one connection. Every call but HelloAsync is refused until the
/// caller has proved it is the Host that started this process, by echoing the secret the Host
/// wrote to stdin. Models are shared by all connections (InferenceEngine).
sealed class WorkerService(string expectedSecret, CancellationTokenSource exit, ModelStore models, InferenceEngine engine) : IWorkerApi
{
    bool authenticated;

    public event EventHandler<WorkerProgress>? Progress;

    public Task<WorkerHello> HelloAsync(int contractVersion, string secret, CancellationToken ct = default)
    {
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(expectedSecret)))
            throw new UnauthorizedAccessException("Unknown caller.");
        if (contractVersion != Ipc.ContractVersion)
            throw new Ipc.VersionMismatchException(Ipc.ContractVersion, contractVersion);
        authenticated = true;
        return Task.FromResult(new WorkerHello(Ipc.ContractVersion, AppVersion, Environment.ProcessId));
    }

    public Task<ModelsStatus> GetModelsStatusAsync(Device device, string? whisperModel, TranscriptionEngine engine, string? language,
        CancellationToken ct = default)
    {
        Demand();
        return Task.Run(() => models.Status(device, whisperModel, engine, language), ct);
    }

    public Task<IReadOnlyList<string>> GetDevicesAsync(CancellationToken ct = default)
    {
        Demand();
        if (OperatingSystem.IsMacOS()) return Task.FromResult<IReadOnlyList<string>>(["CPU", "METAL:" + Inference.Apple.AppleChip.Name()]);
        return Task.Run(() => (IReadOnlyList<string>)
        [
            .. Inference.OpenVino.OvDevices.Available().Where(d => !d.StartsWith("GPU", StringComparison.Ordinal)),
            .. Inference.OpenVino.OvDevices.IntelGpus().Select(g => "GPU:" + g.Name),
            .. Inference.Nvidia.NvidiaGpu.Detect().Usable.Select(g => "CUDA:" + g.Name),
        ], ct);
    }

    public async Task<ModelsStatus> EnsureModelsAsync(bool diarization, string? huggingFaceToken, Device device, string? whisperModel,
        TranscriptionEngine engine, string? language, CancellationToken ct = default)
    {
        Demand();
        await models.EnsureAsync(diarization, huggingFaceToken, device, whisperModel, engine, language, Report, ct);
        return models.Status(device, whisperModel, engine, language);
    }

    public Task<TranscriptionResult> TranscribeAsync(TranscribeRequest request, CancellationToken ct = default)
    {
        Demand();
        return engine.TranscribeAsync(request, Report, ct);
    }

    public Task<DiarizationResult> DiarizeAsync(DiarizeRequest request, CancellationToken ct = default)
    {
        Demand();
        return engine.DiarizeAsync(request, Report, ct);
    }

    public Task<LiveResult> LiveTranscribeAsync(LiveRequest request, CancellationToken ct = default)
    {
        Demand();
        return engine.LiveTranscribeAsync(request, Report, ct);
    }

    public async Task<EmbedResult> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        Demand();
        await models.EnsureSearchAsync(Report, ct);
        return await engine.EmbedAsync(texts, ct);
    }

    public Task<string[]> SimpleDiarizeAsync(SimpleDiarizeRequest request, CancellationToken ct = default)
    {
        Demand();
        return Task.Run(() => InferenceEngine.SimpleDiarize(request), ct);
    }

    public Task ShutdownAsync(CancellationToken ct = default)
    {
        Demand();
        exit.Cancel();
        return Task.CompletedTask;
    }

    void Report(WorkerProgress p) => Progress?.Invoke(this, p);

    void Demand()
    {
        if (!authenticated) throw new UnauthorizedAccessException("Call HelloAsync first.");
    }

    internal static string AppVersion =>
        typeof(WorkerService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
}
