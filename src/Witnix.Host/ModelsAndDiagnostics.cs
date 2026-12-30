using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The models (the token that fetches the speaker ones, their download) and the diagnostics
/// (audio test, system status).
/// Lock: ModelsGate lets one model download run at a time (the jobs take it too). No other lock
/// is taken under it here.
sealed class ModelsAndDiagnostics(ISecretStore secrets, Func<AppSettings> settings, Func<WorkerSupervisor?> worker, Action<WorkerProgress> progress)
{
    AppSettings Settings => settings();
    WorkerSupervisor? Worker => worker();

    public string? HuggingFaceToken => secrets.Get(SecretNames.HuggingFaceToken) is { Length: > 0 } t ? t : null;

    static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(15) };

    public Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct) =>
        HuggingFaceAccess.CheckAsync(Web, string.IsNullOrWhiteSpace(token) ? HuggingFaceToken : token, ct);

    public void SetHuggingFaceToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) secrets.Delete(SecretNames.HuggingFaceToken);
        else secrets.Set(SecretNames.HuggingFaceToken, token.Trim());
    }

    // the computer's GPUs do not change while the Host runs
    Gpus? gpus;

    public async Task<Gpus> GetUsableGpusAsync(CancellationToken ct)
    {
        if (gpus is not null) return gpus;
        if (Worker is null) throw new InvalidOperationException("No Worker.");
        using var lease = await Worker.AcquireAsync(ct);
        return gpus = UsableGpus(await lease.Api.GetDevicesAsync(ct));
    }

    /// The first GPU of each kind among the Worker's devices.
    internal static Gpus UsableGpus(IReadOnlyList<string> devices)
    {
        string? First(string kind) => devices.FirstOrDefault(d => d.StartsWith(kind, StringComparison.Ordinal))?[kind.Length..];
        return new(First("CUDA:"), First("GPU:"), First("METAL:"));
    }

    /// One model download at a time: the first-run guide's and a job's would write the same files.
    public SemaphoreSlim ModelsGate { get; } = new(1, 1);

    public async Task<ModelsStatus> GetModelsStatusAsync(bool bestQuality, CancellationToken ct)
    {
        var engine = bestQuality ? TranscriptionEngine.Whisper : Settings.Transcription.Engine;
        if (Worker is null) throw new InvalidOperationException("No Worker.");
        using var lease = await Worker.AcquireAsync(ct);
        var model = bestQuality ? WhisperModels.ForBestQuality(Settings.Transcription.Model) : Settings.Transcription.Model;
        return await lease.Api.GetModelsStatusAsync(JobRunner.DeviceFor(Settings), model, engine, Settings.Transcription.Language, ct);
    }

    /// The light engine's model, for a meeting being recorded; in the same line as every other
    /// download.
    public async Task FetchLightAsync(IWorkerApi api, Device device, string? whisperModel, string? language, Action<WorkerProgress> report,
        CancellationToken ct)
    {
        await ModelsGate.WaitAsync(ct);
        var supervisor = Worker;
        void Forward(object? sender, WorkerProgress p)
        {
            if (p.Stage == WorkerStage.Download) report(p);
        }
        if (supervisor is not null) supervisor.Progress += Forward;
        try
        {
            await api.EnsureModelsAsync(false, null, device, whisperModel, TranscriptionEngine.Light, language, ct);
        }
        finally
        {
            if (supervisor is not null) supervisor.Progress -= Forward;
            ModelsGate.Release();
        }
    }

    /// What the settings need: transcription always; speakers when on and the PLDA is there or a
    /// token can fetch it. When only the speaker models fail, the transcription ones are still
    /// fetched, then that failure is reported.
    public async Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct)
    {
        if (Worker is null) throw new InvalidOperationException("No Worker.");
        await ModelsGate.WaitAsync(ct);
        void Forward(object? sender, WorkerProgress p)
        {
            if (p.Stage == WorkerStage.Download) progress(p);
        }
        Worker.Progress += Forward;
        try
        {
            using var lease = await Worker.AcquireAsync(ct);
            var api = lease.Api;
            var device = JobRunner.DeviceFor(Settings);
            var token = HuggingFaceToken;
            var (model, engine, language) = (Settings.Transcription.Model, Settings.Transcription.Engine, Settings.Transcription.Language);
            var status = await api.GetModelsStatusAsync(device, model, engine, language, ct);
            var diarize = Settings.Diarization.Enabled && (status.Models.Any(m => m.Name == "plda" && m.Present) || token is not null);
            try
            {
                return await api.EnsureModelsAsync(diarize, token, device, model, engine, language, ct);
            }
            catch (StreamJsonRpc.RemoteInvocationException e) when (diarize)
            {
                HostLog.Write($"speaker models unavailable: {e.Message}");
                await api.EnsureModelsAsync(false, token, device, model, engine, language, ct);
                throw new InvalidOperationException(e.Message, e);
            }
        }
        finally
        {
            Worker.Progress -= Forward;
            ModelsGate.Release();
        }
    }

    /// Opens both sides as a recording would and listens for a few seconds.
    public static async Task<AudioTest> TestAudioAsync(string? micId, string? outputId, CancellationToken ct)
    {
        static async Task<(float Peak, string? Error, bool Refused)> Listen(Func<ICaptureSource> make, CancellationToken ct)
        {
            float peak = 0;
            try
            {
                using var source = make();
                source.Samples += s =>
                {
                    var p = 0f;
                    foreach (var x in s) p = Math.Max(p, Math.Abs(x));
                    if (p > Volatile.Read(ref peak)) Volatile.Write(ref peak, p);
                };
                await Task.Run(source.Start, ct);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                }
                finally
                {
                    source.Stop();
                }
                return (Math.Min(1f, peak), null, false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                HostLog.Write($"audio test: {e}");
                return (0, e.Message, e is AudioRefusedException);
            }
        }
        var mic = Listen(() => new Native.MicrophoneSource(micId), ct);
        var system = Listen(() => new Native.LoopbackSource(outputId), ct);
        var (m, s) = ((await mic), (await system));
        return new AudioTest(m.Peak, m.Error, s.Peak, s.Error, m.Refused, s.Refused);
    }

    /// Help > System status: what works, what is missing and what to do about it.
    public async Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct)
    {
        var checks = new List<StatusCheck>();
        void Add(string key, CheckLevel level, string detail, params string[] args) => checks.Add(new(key, level, detail, args));

        var mics = Native.AudioDevices.Microphones();
        if (mics.Count > 0) Add("check.mic", CheckLevel.Ok, "check.value", string.Join(", ", mics.Select(m => m.Name)));
        else Add("check.mic", CheckLevel.Error, "check.mic.none");
        var outputs = Native.AudioDevices.Outputs();
        if (outputs.Count > 0) Add("check.output", CheckLevel.Ok, "check.value", string.Join(", ", outputs.Select(o => o.Name)));
        else Add("check.output", CheckLevel.Warning, "check.output.none");
#if MACOS
        Add("check.windows", CheckLevel.Ok, "check.macos", Environment.OSVersion.Version.ToString());
        var allowed = Native.Permissions.State();
        if (!allowed.Microphone) Add("check.permission.mic", CheckLevel.Warning, "check.permission.mic.off");
        if (allowed.Accessibility) Add("check.permission.windows", CheckLevel.Ok, "check.permission.on");
        else Add("check.permission.windows", CheckLevel.Warning, "check.permission.windows.off");
        if (!allowed.ScreenRecording) Add("check.permission.screen", CheckLevel.Warning, "check.permission.screen.off");
#else
        var build = Environment.OSVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Environment.OSVersion.Version.Build >= 22000) Add("check.windows", CheckLevel.Ok, "check.windows.11", build);
        else Add("check.windows", CheckLevel.Warning, "check.windows.10", build);
#endif
        var dir = Settings.Output.Directory;
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            Add("check.folder", CheckLevel.Ok, "check.value", dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Add("check.folder", CheckLevel.Error, "check.folder.denied", dir, e.Message);
        }

        if (Worker is null) return checks;
        try
        {
            using var lease = await Worker.AcquireAsync(ct);
            var api = lease.Api;
            var devices = await api.GetDevicesAsync(ct);
            List<string> Named(string kind) => devices.Where(d => d.StartsWith(kind + ":", StringComparison.Ordinal)).Select(d => d[(kind.Length + 1)..]).ToList();
            var nvidia = Named("CUDA");
            var intel = Named("GPU");
            var apple = Named("METAL");
            switch (nvidia.Count > 0, intel.Count > 0)
            {
                case var _ when apple.Count > 0: Add("check.gpu", CheckLevel.Ok, "check.gpu.apple", string.Join(", ", apple)); break;
                case (true, true): Add("check.gpu", CheckLevel.Ok, "check.gpu.both", string.Join(", ", nvidia), string.Join(", ", intel)); break;
                case (true, false): Add("check.gpu", CheckLevel.Ok, "check.gpu.nvidia", string.Join(", ", nvidia)); break;
                case (false, true): Add("check.gpu", CheckLevel.Ok, "check.gpu.ok", string.Join(", ", intel)); break;
                default: Add("check.gpu", CheckLevel.Warning, "check.gpu.none"); break;
            }
            var models = await api.GetModelsStatusAsync(JobRunner.DeviceFor(Settings), Settings.Transcription.Model,
                Settings.Transcription.Engine, Settings.Transcription.Language, ct);
            bool Has(string n) => models.Models.Any(m => m.Name == n && m.Present);
            checks.Add(TranscriptionCheck(models, Settings.Transcription.Model));
            var token = HuggingFaceToken is not null;
            switch (Settings.Diarization.Enabled, Has("plda"), token)
            {
                case (false, _, _): Add("check.speakers", CheckLevel.Warning, "check.speakers.off"); break;
                case (true, true, _): Add("check.speakers", CheckLevel.Ok, "check.speakers.ok"); break;
                case (true, false, true): Add("check.speakers", CheckLevel.Ok, "check.speakers.download"); break;
                default: Add("check.speakers", CheckLevel.Warning, "check.speakers.no_token"); break;
            }
            Add("check.search", CheckLevel.Ok, Has("search") ? "check.search.ok" : "check.search.download");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Add("check.worker", CheckLevel.Error, "check.worker.failed", e.Message);
        }
        return checks;
    }

    /// What transcribes here and whether it is on disk.
    internal static StatusCheck TranscriptionCheck(ModelsStatus models, string? whisperModel)
    {
        StatusCheck Check(CheckLevel level, string detail, params string[] args) => new("check.whisper", level, detail, args);
        var model = WhisperModels.Get(whisperModel).Id;
        if (models.LightUnavailable is { } why) return Check(CheckLevel.Warning, "check.whisper.no_light", model, why);
        // what the first transcription would download (on NVIDIA, the CUDA runtime too)
        var missing = models.Models.Where(m => ModelsStatus.IsForTranscription(m.Name) && m.Name != "vad" && !m.Present).Sum(m => m.Bytes);
        if (models.Engine == TranscriptionEngine.Light)
            return missing == 0 ? Check(CheckLevel.Ok, "check.whisper.light.ok") : Check(CheckLevel.Warning, "check.whisper.light.download", FormatSize(missing));
        return missing == 0 ? Check(CheckLevel.Ok, "check.whisper.ok", model) : Check(CheckLevel.Warning, "check.whisper.download", model, FormatSize(missing));
    }

    /// "800 MB", "2.2 GB" (decimal units, as download sizes are usually given).
    internal static string FormatSize(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1e9).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " GB"
        : (bytes / 1e6).ToString("0", System.Globalization.CultureInfo.CurrentCulture) + " MB";
}
