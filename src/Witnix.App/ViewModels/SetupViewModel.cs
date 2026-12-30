using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.App.ViewModels;

/// The first-run guide: welcome, audio (with a test that opens the devices as a recording
/// would), language and speakers, the models, done. Every step can be skipped and the whole guide
/// closed; either way it does not open again by itself. What is chosen is saved as it goes.
public sealed partial class SetupViewModel : ObservableObject
{
    public const int Welcome = 0, Audio = 1, Transcription = 2, Models = 3, Done = 4;
    const int Steps = 5;

    readonly IHostApi host;
    readonly Action<Action> post;
    AppSettings settings;

    public SetupViewModel(IHostApi host, AppSettings settings, Action<Action> post)
    {
        this.host = host;
        this.settings = settings;
        this.post = post;
        Language = Languages.FirstOrDefault(l => l.Value == settings.Transcription.Language) ?? Languages[0];
        Diarization = settings.Diarization.Enabled;
        host.ModelsProgress += OnModelsProgress;
    }

    /// Raised when the guide ends (finished, skipped or closed).
    public event Action? Finished;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepText), nameof(IsWelcome), nameof(IsAudio), nameof(IsTranscription), nameof(IsModels), nameof(IsDone), nameof(CanGoBack), nameof(ShowNext))]
    public partial int Step { get; set; }

    public bool IsWelcome => Step == Welcome;
    public bool IsAudio => Step == Audio;
    public bool IsTranscription => Step == Transcription;
    public bool IsModels => Step == Models;
    public bool IsDone => Step == Done;
    public bool CanGoBack => Step > Welcome && Step < Done;
    public bool ShowNext => Step < Done;
    public string StepText => Tr.Format("setup.step", Step + 1, Steps);

    // --- audio ---

    public ObservableCollection<AudioEndpoint> Microphones { get; } = [];
    public ObservableCollection<AudioEndpoint> Outputs { get; } = [];
    [ObservableProperty] public partial AudioEndpoint? Microphone { get; set; }
    [ObservableProperty] public partial AudioEndpoint? Output { get; set; }
    [ObservableProperty] public partial bool Testing { get; set; }
    [ObservableProperty] public partial string? MicResult { get; set; }
    [ObservableProperty] public partial string? SystemResult { get; set; }
    [ObservableProperty] public partial bool MicFailed { get; set; }
    [ObservableProperty] public partial bool SystemFailed { get; set; }

    // --- language and speakers ---

    public IReadOnlyList<Choice<string?>> Languages { get; } =
    [
        new(Tr.Get("settings.language.detect"), null), new(Tr.Get("language.pt"), "pt"), new(Tr.Get("language.en"), "en"),
        new(Tr.Get("language.es"), "es"), new(Tr.Get("language.fr"), "fr"), new(Tr.Get("language.de"), "de"), new(Tr.Get("language.it"), "it"),
    ];

    [ObservableProperty] public partial Choice<string?> Language { get; set; }
    [ObservableProperty] public partial bool Diarization { get; set; }
    [ObservableProperty] public partial bool HasToken { get; set; }

    // --- models ---

    [ObservableProperty] public partial string? ModelsText { get; set; }
    /// "Neste computador: ...": which engine transcribes here and why.
    [ObservableProperty] public partial string? ModeText { get; set; }
    /// False on macOS, which has one engine and nothing to say about it.
    public bool HasQuality { get; init; } = !OperatingSystem.IsMacOS();
    [ObservableProperty] public partial bool ModelsReady { get; set; }
    [ObservableProperty] public partial bool Downloading { get; set; }
    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial string? ProgressText { get; set; }
    [ObservableProperty] public partial string? ModelsError { get; set; }

    long missingBytes;
    readonly Dictionary<string, long> fileDone = [];

    public async Task LoadAsync()
    {
        var devices = await host.ListDevicesAsync();
        Microphones.Clear();
        foreach (var m in devices.Microphones) Microphones.Add(m);
        Outputs.Clear();
        foreach (var o in devices.Outputs) Outputs.Add(o);
        Microphone = Microphones.FirstOrDefault(m => m.Name == settings.Audio.LastMic) ?? Microphones.FirstOrDefault(m => m.IsDefault) ?? Microphones.FirstOrDefault();
        Output = Outputs.FirstOrDefault(o => o.IsDefault) ?? Outputs.FirstOrDefault();
        HasToken = await host.HasHuggingFaceTokenAsync();
    }

    [RelayCommand]
    async Task TestAsync()
    {
        if (Testing) return;
        Testing = true;
        MicResult = SystemResult = null;
        MicFailed = SystemFailed = false;
        try
        {
            var r = await host.TestAudioAsync(Microphone?.Id, Output?.Id);
            MicFailed = r.MicError is not null;
            MicResult = r.MicError is { } me ? Tr.Format(r.MicRefused ? "setup.audio.mic_refused" : "setup.audio.mic_failed", me)
                : Tr.Get(r.MicPeak >= 0.01f ? "setup.audio.mic_ok" : "setup.audio.mic_quiet");
            SystemFailed = r.SystemError is not null;
            SystemResult = r.SystemError is { } se ? Tr.Format(r.SystemRefused ? "setup.audio.system_refused" : "setup.audio.system_failed", se)
                : Tr.Get(r.SystemPeak >= 0.001f ? "setup.audio.system_ok" : "setup.audio.system_quiet");
        }
        catch (Exception e)
        {
            MicFailed = true;
            MicResult = Tr.Format("setup.audio.mic_failed", e.Message);
        }
        finally
        {
            Testing = false;
        }
    }

    [RelayCommand]
    async Task NextAsync()
    {
        await SaveStepAsync();
        if (Step < Done) Step++;
        if (Step == Models && !Downloading) await LoadModelsAsync();
    }

    [RelayCommand]
    void Back()
    {
        if (Step > Welcome) Step--;
    }

    /// "Pular" on a step: on, without saving what it shows.
    [RelayCommand]
    async Task SkipStepAsync()
    {
        if (Step < Done) Step++;
        if (Step == Models && !Downloading) await LoadModelsAsync();
    }

    /// "Pular tutorial", the window's close, or "Começar" at the end.
    [RelayCommand]
    public async Task FinishAsync()
    {
        host.ModelsProgress -= OnModelsProgress;
        try
        {
            settings = await host.GetSettingsAsync();
            settings.Ui.SetupDone = true;
            await host.SaveSettingsAsync(settings);
        }
        catch (Exception)
        {
            // the guide shows again next time: nothing is lost
        }
        Finished?.Invoke();
    }

    async Task SaveStepAsync()
    {
        if (Step is not (Audio or Transcription)) return;
        settings = await host.GetSettingsAsync();
        if (Step == Audio && Microphone is { } mic) settings.Audio.LastMic = mic.Name;
        if (Step == Transcription)
        {
            settings.Transcription.Language = Language.Value;
            settings.Diarization.Enabled = Diarization;
        }
        try
        {
            await host.SaveSettingsAsync(settings);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("first-run guide: not saved: " + e.Message); // the guide goes on
        }
    }

    async Task LoadModelsAsync()
    {
        ModelsError = null;
        try
        {
            var status = await host.GetModelsStatusAsync();
            ShowModels(status);
            ModeText = HasQuality ? await ModeOfAsync(status) : null;
        }
        catch (Exception e)
        {
            ModelsError = Tr.Format("setup.models.failed", e.Message);
        }
    }

    async Task<string?> ModeOfAsync(ModelsStatus status)
    {
        if (status.LightUnavailable is not null) return Tr.Get("setup.models.mode.no_light");
        if (settings.Transcription.Engine != TranscriptionEngine.Auto)
            return Tr.Get(status.Engine == TranscriptionEngine.Light ? "setup.models.mode.light" : "setup.models.mode.whisper");
        if (status.Engine == TranscriptionEngine.Light) return Tr.Get("settings.quality.auto.no_gpu");
        try
        {
            return settings.Transcription.Device != ComputeDevice.Cpu && await host.GetUsableGpuAsync() is { } gpu
                ? Tr.Format("settings.quality.auto.gpu", gpu)
                : Tr.Get("setup.models.mode.whisper");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // the name is all that is missing: the mode is still said
            return Tr.Get("setup.models.mode.whisper");
        }
    }

    /// What the settings need and is not on disk yet: the speaker models only when they can be
    /// fetched (speakers on, and a token or the gated file already there).
    void ShowModels(ModelsStatus status)
    {
        var plda = status.Models.Any(m => m.Name == "plda" && m.Present);
        var speakers = Diarization && (plda || HasToken);
        var needed = status.Models.Where(m => ModelsStatus.IsForTranscription(m.Name)
            || (speakers && m.Name is "segmentation" or "embedder" or "plda")).ToList();
        missingBytes = needed.Where(m => !m.Present).Sum(m => m.Bytes);
        ModelsReady = needed.All(m => m.Present);
        ModelsText = ModelsReady ? Tr.Get("setup.models.ready") : Tr.Format("setup.models.size", FormatSize(missingBytes));
    }

    [RelayCommand]
    async Task DownloadAsync()
    {
        if (Downloading || ModelsReady) return;
        Downloading = true;
        ModelsError = null;
        fileDone.Clear();
        Progress = 0;
        try
        {
            ShowModels(await host.DownloadModelsAsync());
        }
        catch (Exception e)
        {
            ModelsError = Tr.Format("setup.models.failed", e.Message);
            try { ShowModels(await host.GetModelsStatusAsync()); } catch (Exception) { /* keep the error */ }
        }
        finally
        {
            Downloading = false;
            ProgressText = null;
        }
    }

    void OnModelsProgress(object? sender, WorkerProgress p) => post(() =>
    {
        if (p.Detail is { } file) fileDone[file] = p.Done;
        var done = fileDone.Values.Sum();
        Progress = missingBytes > 0 ? Math.Min(100, 100.0 * done / missingBytes) : 0;
        ProgressText = Tr.Format("setup.models.progress", FormatSize(done), FormatSize(Math.Max(done, missingBytes)));
    });

    internal static string FormatSize(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1e9).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " GB"
        : (bytes / 1e6).ToString("0", System.Globalization.CultureInfo.CurrentCulture) + " MB";
}
