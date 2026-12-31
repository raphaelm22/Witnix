using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Settings;

namespace Witnix.App.ViewModels;

/// Where the settings window saves and what it asks (the Host, through the main window).
public interface ISettingsStore
{
    /// The settings as saved now (other parts of the app save too: the last microphone, the gain).
    AppSettings Current { get; }

    Task SaveAsync(AppSettings settings);
    Task SaveTokenAsync(string? token);
    Task<TokenCheck> CheckTokenAsync(string? token);
    Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync();
    Task DeleteVoiceProfileAsync(string name);
    Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync();
    Task<IReadOnlyList<AiToolInfo>> ListAiToolsAsync();

    /// The GPUs Whisper can run on here, whatever the settings say.
    Task<Gpus> GetUsableGpusAsync();

    /// Every recording with what it takes on disk.
    Task<IReadOnlyList<StorageRecording>> ListStorageAsync();

    /// Deletes the recordings, or only their audio: to the Recycle Bin, or for good once the
    /// user said so to what cannot go there.
    Task<DeleteResult> DeleteStorageAsync(IReadOnlyList<string> directories, bool audioOnly, bool forGood);
}

/// The settings window, like VS Code's: categories on the left, a search on top, and every change
/// saved at once (half a second after the last one). The Hugging Face token is the exception: it
/// is saved with its own button, after Hugging Face says it works.
public sealed partial class SettingsViewModel : ObservableObject
{
    readonly AppSettings original;
    readonly ISettingsStore? store;
    CancellationTokenSource? pending;
    bool loading = true;

    /// Spoken language of the meetings, for Whisper.
    public IReadOnlyList<Choice<string?>> Languages { get; } =
    [
        new(Tr.Get("settings.language.detect"), null), new(Tr.Get("language.pt"), "pt"), new(Tr.Get("language.en"), "en"),
        new(Tr.Get("language.es"), "es"), new(Tr.Get("language.fr"), "fr"), new(Tr.Get("language.de"), "de"), new(Tr.Get("language.it"), "it"),
    ];

    /// "Small, English only (260 MB)": the size is the download for the Intel GPU and the CPU.
    public IReadOnlyList<Choice<string>> WhisperModelChoices { get; } =
        [.. WhisperModels.All.Select(m => new Choice<string>(Tr.Format(m.EnglishOnly ? "settings.model.item.en" : "settings.model.item",
            Tr.Get("settings.model." + m.Id.Replace(".en", "", StringComparison.Ordinal)), Math.Round((OperatingSystem.IsMacOS() ? m.GgmlBytes : m.OpenVinoBytes) / 1e6).ToString("0", System.Globalization.CultureInfo.CurrentCulture)), m.Id))];

    public IReadOnlyList<Choice<ComputeDevice>> Devices { get; } =
    [
        new(Tr.Get("settings.device.auto"), ComputeDevice.Auto),
        .. OperatingSystem.IsMacOS() ? [] : new[] { new Choice<ComputeDevice>(Tr.Get("settings.device.nvidia"), ComputeDevice.Nvidia) },
        new(Tr.Get("settings.device.gpu"), ComputeDevice.Gpu),
        new(Tr.Get("settings.device.cpu"), ComputeDevice.Cpu),
    ];

    /// Languages of the app itself: the Windows one, or any with a file in Assets/i18n.
    public IReadOnlyList<Choice<string?>> UiLanguages { get; } =
        [new(Tr.Get("settings.ui_language.system"), null), .. Tr.Instance.Available.Select(l => new Choice<string?>(l.Name, l.Code))];

    public IReadOnlyList<ThemeOption> Themes { get; } =
    [
        new(Tr.Get("settings.theme.system"), Tr.Get("settings.theme.system.about"), ThemeChoice.System),
        new("Dracula", Tr.Get("settings.theme.dark"), ThemeChoice.Dracula), new("Hero", Tr.Get("settings.theme.light"), ThemeChoice.Hero),
    ];

    /// Where the "recording started" notice appears: the meeting's screen, or one of the screens.
    public IReadOnlyList<Choice<int>> NoticeScreens { get; }
    public IReadOnlyList<Choice<int>> ScreenshotScreens { get; }

    /// The choice of screen only means something with two or more (read when the settings open).
    public bool HasSeveralScreens { get; }

    public IReadOnlyList<Choice<Core.Settings.NoticeCorner>> NoticeCorners { get; } =
    [
        new(Tr.Get("settings.notice.bottom_right"), Core.Settings.NoticeCorner.BottomRight), new(Tr.Get("settings.notice.bottom_left"), Core.Settings.NoticeCorner.BottomLeft),
        new(Tr.Get("settings.notice.top_right"), Core.Settings.NoticeCorner.TopRight), new(Tr.Get("settings.notice.top_left"), Core.Settings.NoticeCorner.TopLeft),
    ];

    /// The left column. Keys match the pages' tags in the window.
    public IReadOnlyList<SettingsCategory> Categories { get; } =
    [
        new("appearance", "appearance"), new("recordings", "mic"), new("storage", "storage"), new("transcription", "transcribe"), new("speakers", "speakers"),
        new("voices", "voice-profile"), new("ai", "ai"), new("mcp", "connect"), new("system", "system"),
    ];

    [ObservableProperty] public partial SettingsCategory Category { get; set; }

    /// Typed in the search box: the window shows only the settings whose texts contain it.
    [ObservableProperty] public partial string Search { get; set; } = "";

    [ObservableProperty] public partial string RecordingsFolder { get; set; }
    [ObservableProperty] public partial Choice<string?> Language { get; set; }
    [ObservableProperty] public partial Choice<ComputeDevice> Device { get; set; }
    [ObservableProperty] public partial TranscriptionEngine Engine { get; set; }
    [ObservableProperty] public partial LiveEngine LiveEngine { get; set; }
    [ObservableProperty] public partial Choice<string> WhisperModel { get; set; }
    [ObservableProperty] public partial Choice<string?> UiLanguage { get; set; }
    [ObservableProperty] public partial ThemeOption Theme { get; set; }
    [ObservableProperty] public partial Choice<int> NoticeScreen { get; set; }
    [ObservableProperty] public partial Choice<int> ScreenshotScreen { get; set; }
    [ObservableProperty] public partial Choice<Core.Settings.NoticeCorner> NoticeCorner { get; set; }
    [ObservableProperty] public partial bool AutoTranscribe { get; set; }
    [ObservableProperty] public partial decimal MinRecordingLength { get; set; }
    [ObservableProperty] public partial decimal MinTranscribeDuration { get; set; }
    [ObservableProperty] public partial bool DiarizationEnabled { get; set; }
    [ObservableProperty] public partial bool VoiceProfiles { get; set; }
    [ObservableProperty] public partial decimal MaxSpeakers { get; set; }
    [ObservableProperty] public partial bool MeetingEndPrompt { get; set; }
    [ObservableProperty] public partial bool AutoRecord { get; set; }
    [ObservableProperty] public partial bool AutoRecordTeams { get; set; }
    [ObservableProperty] public partial bool AutoRecordZoom { get; set; }
    [ObservableProperty] public partial bool AutoRecordWebex { get; set; }
    [ObservableProperty] public partial bool AutoRecordSlack { get; set; }
    [ObservableProperty] public partial decimal MeetingEndDelay { get; set; }
    [ObservableProperty] public partial decimal NoticeSeconds { get; set; }
    [ObservableProperty] public partial bool BetaUpdates { get; set; }
    [ObservableProperty] public partial bool NameFromMeeting { get; set; }
    List<string> autoRecordApps = [];
    [ObservableProperty] public partial bool CloseToTray { get; set; }
    [ObservableProperty] public partial bool FloatingBar { get; set; }

    // what changes the saved settings (the folder is saved when its box is left, not per key)
    static readonly HashSet<string> Saved =
    [
        nameof(Language), nameof(Device), nameof(Engine), nameof(LiveEngine), nameof(WhisperModel), nameof(UiLanguage), nameof(Theme), nameof(NoticeScreen), nameof(ScreenshotScreen), nameof(NoticeCorner), nameof(NoticeSeconds), nameof(BetaUpdates), nameof(AutoTranscribe),
        nameof(MinRecordingLength), nameof(MinTranscribeDuration), nameof(DiarizationEnabled), nameof(VoiceProfiles),
        nameof(MaxSpeakers), nameof(MeetingEndPrompt), nameof(CloseToTray), nameof(FloatingBar), nameof(HideFromCapture),
        nameof(AutoRecord), nameof(AutoRecordTeams), nameof(AutoRecordZoom), nameof(AutoRecordWebex), nameof(AutoRecordSlack), nameof(MeetingEndDelay),
        nameof(NameFromMeeting),
    ];

    // the apps with a box in the settings, by MeetingApps name; others in the file are kept
    const string Teams = "Microsoft Teams", Zoom = "Zoom", Webex = "Webex", Slack = "Slack";

    // --- the Hugging Face token ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSteps), nameof(ShowTokenBox))]
    public partial bool HasToken { get; set; }

    [ObservableProperty] public partial string Token { get; set; } = "";

    /// What Hugging Face said about the token (null: not asked yet).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSteps), nameof(TokenOk), nameof(TokenProblem))]
    public partial TokenCheck? TokenState { get; set; }

    [ObservableProperty] public partial string TokenMessage { get; set; } = "";
    [ObservableProperty] public partial bool CheckingToken { get; set; }

    /// "Trocar token": the box shows again for a saved token.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTokenBox))]
    public partial bool ChangingToken { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSteps))]
    public partial bool StepsOpened { get; set; }

    /// The step by step shows while there is no working token, or when asked for.
    public bool ShowSteps => !HasToken || StepsOpened || TokenState is TokenCheck.Invalid or TokenCheck.TermsNotAccepted;
    public bool ShowTokenBox => !HasToken || ChangingToken;
    public bool TokenOk => TokenState == TokenCheck.Ok;
    public bool TokenProblem => TokenState is TokenCheck.Invalid or TokenCheck.TermsNotAccepted or TokenCheck.Offline;

    public string TermsUrl => HuggingFaceAccess.TermsUrl;
    public string TokensUrl => HuggingFaceAccess.TokensUrl;
    public string SignUpUrl => HuggingFaceAccess.SignUpUrl;

    /// A new issue for AI-generated content that is wrong or inappropriate.
    public string ReportUrl => ReportProblem.Url(ReportProblem.CurrentVersion);

    // --- voice profiles and system status, read when their page opens ---

    public ObservableCollection<VoiceProfileRow> Profiles { get; } = [];
    [ObservableProperty] public partial bool NoProfiles { get; set; }
    public ObservableCollection<StatusRow> Checks { get; } = [];
    [ObservableProperty] public partial bool CheckingStatus { get; set; }

    /// "Witnix 0.6.0", or a development build.
    public string VersionText { get; }

    /// New versions: check, see the result, restart into a downloaded one. Null in a
    /// development build or before the Host connects; the page then shows only the version.
    public UpdateViewModel? Updates { get; init; }

    // --- starting at sign-in: written to the system at once, not to the settings file ---

    /// Null where the app cannot start at sign-in (a development build, the Store build): the
    /// box is not shown.
    public IStartAtLogin? StartAtLogin
    {
        get => startAtLogin;
        init
        {
            startAtLogin = value;
            startsAtLogin = value?.IsOn == true;
        }
    }

    readonly IStartAtLogin? startAtLogin;
    bool startsAtLogin;

    public bool CanStartAtLogin => startAtLogin is not null;

    /// The box: the system says whether it is on (the user can turn it off there too).
    public bool StartsAtLogin
    {
        get => startsAtLogin;
        set
        {
            if (!SetProperty(ref startsAtLogin, value) || startAtLogin is null) return;
            try
            {
                startAtLogin.Set(value);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                AppLog.Write("start at sign-in not changed: " + e.Message);
                startsAtLogin = startAtLogin.IsOn;
                OnPropertyChanged();
            }
        }
    }

    // --- leaving Witnix out of screen sharing and captures ---

    /// Null where there is no way to do it (macOS): the box is not shown.
    public ICaptureExclusion? CaptureExclusion
    {
        get => captureExclusion;
        init
        {
            captureExclusion = value;
            loading = true; // what was saved, not a change of it
            HideFromCapture = value?.IsSupported == true && original.Ui.HideFromCapture;
            loading = false;
            // on already: asked again, to know whether the system does it
            if (HideFromCapture) CaptureExclusionFailed = !value!.Set(true);
        }
    }

    readonly ICaptureExclusion? captureExclusion;

    public bool CanHideFromCapture => captureExclusion is not null;

    /// False on an older Windows: the box is disabled and says why.
    public bool HideFromCaptureSupported => captureExclusion?.IsSupported == true;

    [ObservableProperty] public partial bool HideFromCapture { get; set; }

    /// The system did not do it: Witnix may still be seen.
    [ObservableProperty] public partial bool CaptureExclusionFailed { get; set; }

    // at once, as the theme
    partial void OnHideFromCaptureChanged(bool value)
    {
        if (!loading) CaptureExclusionFailed = captureExclusion?.Set(value) == false;
    }

    /// AI tools that can read the recordings (MCP).
    public McpIntegrationViewModel Mcp { get; }

    /// The prompt run after a meeting.
    public AiSettingsViewModel Ai { get; }
    public StorageViewModel Storage { get; }

    public SettingsViewModel(AppSettings settings, bool hasToken, McpIntegrationViewModel? mcp = null, ISettingsStore? store = null, string? version = null,
        IReadOnlyList<string>? screens = null)
    {
        HasSeveralScreens = screens is { Count: > 1 };
        NoticeScreens = [new(Tr.Get("settings.notice.screen.other"), UiSettings.OtherScreen), new(Tr.Get("settings.notice.screen.auto"), UiSettings.MeetingScreen), .. (screens ?? []).Select((name, i) => new Choice<int>(name, i))];
        ScreenshotScreens = [new(Tr.Get("settings.screenshot.window"), UiSettings.ScreenshotWindow), .. (screens ?? []).Select((name, i) => new Choice<int>(name, i))];
        original = settings;
        this.store = store;
        Storage = new StorageViewModel(store);
        Mcp = mcp ?? McpIntegrationViewModel.ForCurrentUser();
        VersionText = version is null ? Tr.Get("settings.version.dev") : Tr.Format("settings.version", version);
        Category = Categories[0];
        RecordingsFolder = settings.Output.Directory;
        Language = Languages.FirstOrDefault(l => l.Value == settings.Transcription.Language) ?? Languages[0];
        Device = Devices.FirstOrDefault(d => d.Value == settings.Transcription.Device) ?? Devices[0];
        Engine = settings.Transcription.Engine;
        LiveEngine = settings.Transcription.LiveEngine;
        WhisperModel = WhisperModelChoices.First(m => m.Value == WhisperModels.Get(settings.Transcription.Model).Id);
        UiLanguage = UiLanguages.FirstOrDefault(l => string.Equals(l.Value, settings.Ui.Language, StringComparison.OrdinalIgnoreCase)) ?? UiLanguages[0];
        Theme = Themes.First(t => t.Value == settings.Ui.Theme);
        NoticeScreen = NoticeScreens.FirstOrDefault(s => s.Value == settings.Ui.NoticeScreen) ?? NoticeScreens[0];
        ScreenshotScreen = ScreenshotScreens.FirstOrDefault(s => s.Value == settings.Ui.ScreenshotScreen) ?? ScreenshotScreens[0];
        NoticeCorner = NoticeCorners.First(c => c.Value == settings.Ui.NoticeCorner);
        NoticeSeconds = UiSettings.FitNoticeSeconds(settings.Ui.NoticeSeconds);
        BetaUpdates = settings.Ui.BetaUpdates;
        AutoTranscribe = settings.General.AutoTranscribe;
        MinRecordingLength = settings.General.MinRecordingLength;
        MinTranscribeDuration = settings.Transcription.MinDuration;
        DiarizationEnabled = settings.Diarization.Enabled;
        VoiceProfiles = settings.Diarization.VoiceProfiles;
        MaxSpeakers = settings.Diarization.MaxSpeakers ?? 0;
        MeetingEndPrompt = settings.General.MeetingEndPrompt;
        AutoRecord = settings.General.AutoRecord;
        MeetingEndDelay = settings.General.MeetingEndDelay;
        autoRecordApps = [.. settings.General.AutoRecordApps];
        AutoRecordTeams = autoRecordApps.Contains(Teams);
        AutoRecordZoom = autoRecordApps.Contains(Zoom);
        AutoRecordWebex = autoRecordApps.Contains(Webex);
        AutoRecordSlack = autoRecordApps.Contains(Slack);
        NameFromMeeting = settings.General.NameFromMeeting;
        CloseToTray = settings.General.CloseToTray;
        FloatingBar = settings.Ui.FloatingBar;
        HasToken = hasToken;
        Ai = new AiSettingsViewModel(settings.Ai, store, SaveSoon);
        loading = false;
    }

    // the theme shows at once
    partial void OnThemeChanged(ThemeOption value) => Theming.Themes.Apply(value.Value);

    // An English-only model transcribes English only: choosing one sets the language to
    // English, and choosing another language goes to the multilingual model of the same size.
    partial void OnWhisperModelChanged(Choice<string> value)
    {
        if (value is not null && WhisperModels.Get(value.Value).EnglishOnly && Language?.Value != "en")
            Language = Languages.First(l => l.Value == "en");
    }

    partial void OnLanguageChanged(Choice<string?> value)
    {
        if (value is not null && value.Value != "en" && WhisperModel is { } m && WhisperModels.Get(m.Value).EnglishOnly)
            WhisperModel = WhisperModelChoices.First(c => c.Value == m.Value[..^".en".Length]);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (loading || e.PropertyName is not { } name) return;
        if (Saved.Contains(name)) SaveSoon();
        if (name is nameof(Engine) or nameof(LiveEngine) or nameof(Device) or nameof(Language) or nameof(WhisperModel)) WeighQuality();
    }

    // --- the quality: which engine, and what is recommended on this computer ---

    /// False on macOS, where every GPU runs Whisper and there is no light engine to choose.
    public bool HasQuality { get; init; } = !OperatingSystem.IsMacOS();

    public bool IsAutomatic
    {
        get => Engine == TranscriptionEngine.Auto;
        set => Choose(value, TranscriptionEngine.Auto);
    }

    public bool IsBestQuality
    {
        get => Engine == TranscriptionEngine.Whisper;
        set => Choose(value, TranscriptionEngine.Whisper);
    }

    public bool IsLight
    {
        get => Engine == TranscriptionEngine.Light;
        set => Choose(value, TranscriptionEngine.Light);
    }

    // a radio button also reports being unchecked: only the one checked chooses
    void Choose(bool chosen, TranscriptionEngine engine)
    {
        if (chosen) Engine = engine;
    }

    // asked of the Host once, after the page is up: until it answers (or if it cannot) nothing
    // is said about this computer
    bool gpuAsked;
    Gpus? gpus;
    bool gpuKnown => gpus is not null;

    async Task AskGpuAsync()
    {
        if (gpuAsked || store is null || !HasQuality) return;
        gpuAsked = true;
        try
        {
            gpus = await store.GetUsableGpusAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("usable GPU not known: " + e.Message);
            return;
        }
        WeighQuality();
    }

    // the one "Process on" would use: with none, the computer counts as without a GPU
    string? UsableGpu => gpus?.For(Device.Value);

    public bool ShowRecommended => gpuKnown;

    public string? AutomaticText => !gpuKnown ? null
        : UsableGpu is { } gpu ? Tr.Format("settings.quality.auto.gpu", gpu) : Tr.Get("settings.quality.auto.no_gpu");

    public bool ShowAutomaticText => gpuKnown;

    /// The radio button's content is not read with its name: the tag and the text, for who listens.
    public string? AutomaticHelp => AutomaticText is { } text ? $"{Tr.Get("settings.quality.recommended")}. {text}" : null;

    public string LightText => Tr.Format("settings.quality.light.about", SetupViewModel.FormatSize(LightEngine.DownloadBytes(Language.Value)));

    QualityWarning Warning => !gpuKnown ? QualityWarning.None
        : LightEngine.Warning(Engine, UsableGpu is not null, Language.Value, WhisperModel.Value);

    public bool HasWarning => Warning != QualityWarning.None;

    public string WarningText => Warning switch
    {
        QualityWarning.LightWithGpu => Tr.Format("settings.quality.warning.gpu", UsableGpu!),
        QualityWarning.WhisperWithoutGpu => Tr.Get("settings.quality.warning.no_gpu"),
        QualityWarning.SmallModelInPortuguese => Tr.Get("settings.quality.warning.small"),
        QualityWarning.SmallModelWithGpu => Tr.Format("settings.quality.warning.small_gpu",
            Tr.Get("settings.model." + WhisperModel.Value.Replace(".en", "", StringComparison.Ordinal))),
        _ => "",
    };

    // Automatic depends on the computer: until it is known, the model is left to be chosen
    public bool CanChooseModel => !HasQuality || (Engine == TranscriptionEngine.Auto && !gpuKnown)
        || LightEngine.Resolve(Engine, UsableGpu is not null, Language.Value) == TranscriptionEngine.Whisper;

    public bool ModelUnused => !CanChooseModel;

    void WeighQuality()
    {
        foreach (var name in new[]
        {
            nameof(IsAutomatic), nameof(IsBestQuality), nameof(IsLight), nameof(ShowRecommended), nameof(AutomaticText),
            nameof(ShowAutomaticText), nameof(AutomaticHelp), nameof(LightText), nameof(HasWarning), nameof(WarningText), nameof(CanChooseModel), nameof(ModelUnused),
            nameof(IsLiveDraft), nameof(IsLiveWhisper), nameof(CanLiveWhisper), nameof(LiveDraftText), nameof(LiveWhisperText), nameof(SuggestsDraft),
        }) OnPropertyChanged(name);
    }

    [RelayCommand]
    void UseRecommended()
    {
        var aboutTheModel = Warning is QualityWarning.SmallModelInPortuguese or QualityWarning.SmallModelWithGpu;
        Engine = TranscriptionEngine.Auto;
        // Automatic may run the model chosen, and the button must not trade one warning for another
        if (aboutTheModel || HasWarning) WhisperModel = WhisperModelChoices.First(m => m.Value == WhisperModels.DefaultId);
    }

    // --- during the meeting: who writes while it is recorded ---

    // whether the final text is the light engine's; null while that hangs on a GPU not known yet
    // null while not known
    bool? HasUsableGpu => gpuKnown ? UsableGpu is not null : null;
    bool? FinalIsLight => LiveTexts.FinalIsLight(Engine, Language.Value, HasUsableGpu);

    // shown as chosen, except where the final text leaves no choice: the choice itself is kept
    public bool IsLiveDraft
    {
        get => LiveEngine == LiveEngine.Light || FinalIsLight == true;
        set { if (value) LiveEngine = LiveEngine.Light; }
    }

    public bool IsLiveWhisper
    {
        get => !IsLiveDraft;
        set { if (value && CanLiveWhisper) LiveEngine = LiveEngine.Whisper; }
    }

    public bool CanLiveWhisper => FinalIsLight != true;

    public string LiveDraftText => LiveTexts.Draft(FinalIsLight);

    public string LiveWhisperText => CanLiveWhisper ? LiveTexts.Whisper(HasUsableGpu) : Tr.Get("settings.live.whisper.unavailable");

    /// The draft is offered beside Whisper live, unless Quality already has its own notice.
    public bool SuggestsDraft => gpuKnown && IsLiveWhisper && FinalIsLight == false && !HasWarning;

    [RelayCommand]
    void UseDraft() => LiveEngine = LiveEngine.Light;

    /// "Avançado": the Whisper model and where to process.
    [ObservableProperty] public partial bool AdvancedOpen { get; set; }

    [RelayCommand]
    void ToggleAdvanced() => AdvancedOpen = !AdvancedOpen;

    void SaveSoon()
    {
        pending?.Cancel();
        var cts = pending = new CancellationTokenSource();
        _ = SaveLaterAsync(cts);
    }

    async Task SaveLaterAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(400, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        await FlushAsync();
    }

    /// Saves what changed now (the window closing, or the half second passed).
    public async Task FlushAsync()
    {
        if (pending is null) return;
        pending.Cancel();
        pending = null;
        if (store is null) return;
        await store.SaveAsync(Apply(store.Current.Clone()));
    }

    /// The folder box was left (or a folder picked): saved when it changed.
    [RelayCommand]
    async Task CommitFolderAsync()
    {
        var folder = RecordingsFolder.Trim();
        if (folder.Length == 0 || store is null || string.Equals(folder, store.Current.Output.Directory, StringComparison.OrdinalIgnoreCase)) return;
        pending ??= new CancellationTokenSource();
        await FlushAsync();
    }

    /// These settings over the given ones (the rest of them as they are).
    public AppSettings Apply(AppSettings s)
    {
        if (RecordingsFolder.Trim() is { Length: > 0 } folder) s.Output.Directory = folder;
        s.Transcription.Language = Language.Value;
        s.Transcription.Device = Device.Value;
        s.Transcription.Engine = Engine;
        s.Transcription.LiveEngine = LiveEngine;
        s.Transcription.Model = WhisperModel.Value;
        s.Ui.Language = UiLanguage.Value;
        s.Ui.Theme = Theme.Value;
        s.Ui.NoticeScreen = NoticeScreen.Value;
        s.Ui.ScreenshotScreen = ScreenshotScreen.Value;
        s.Ui.NoticeCorner = NoticeCorner.Value;
        s.Ui.NoticeSeconds = UiSettings.FitNoticeSeconds((int)NoticeSeconds);
        s.Ui.BetaUpdates = BetaUpdates;
        s.General.AutoTranscribe = AutoTranscribe;
        s.General.MinRecordingLength = (int)MinRecordingLength;
        s.Transcription.MinDuration = (int)MinTranscribeDuration;
        s.Diarization.Enabled = DiarizationEnabled;
        s.Diarization.VoiceProfiles = VoiceProfiles;
        s.Diarization.MaxSpeakers = MaxSpeakers > 0 ? (int)MaxSpeakers : null;
        s.General.MeetingEndPrompt = MeetingEndPrompt;
        s.General.AutoRecord = AutoRecord;
        s.General.MeetingEndDelay = (int)MeetingEndDelay;
        s.General.AutoRecordApps = [
            .. autoRecordApps.Where(a => a is not (Teams or Zoom or Webex or Slack)),
            .. new[] { (AutoRecordTeams, Teams), (AutoRecordZoom, Zoom), (AutoRecordWebex, Webex), (AutoRecordSlack, Slack) }
                .Where(x => x.Item1).Select(x => x.Item2),
        ];
        s.General.NameFromMeeting = NameFromMeeting;
        s.General.CloseToTray = CloseToTray;
        Ai.Apply(s.Ai);
        s.Ui.FloatingBar = FloatingBar;
        if (HideFromCaptureSupported) s.Ui.HideFromCapture = HideFromCapture;
        return s;
    }

    public AppSettings Result() => Apply(original.Clone());

    // --- token ---

    /// Asks Hugging Face first: a token it does not know is not saved.
    [RelayCommand]
    async Task SaveTokenAsync()
    {
        var token = Token.Trim();
        if (token.Length == 0 || store is null) return;
        var state = await CheckAsync(token);
        if (state == TokenCheck.Invalid) return;
        await store.SaveTokenAsync(token);
        Token = "";
        HasToken = true;
        ChangingToken = false;
    }

    [RelayCommand]
    async Task CheckTokenAsync()
    {
        if (HasToken) await CheckAsync(null);
    }

    async Task<TokenCheck?> CheckAsync(string? token)
    {
        if (store is null) return null;
        CheckingToken = true;
        TokenMessage = Tr.Get("token.checking");
        try
        {
            TokenState = await store.CheckTokenAsync(token);
        }
        catch (Exception e)
        {
            // the check itself failed (not Hugging Face): said as it is, not as "offline"
            TokenState = TokenCheck.Offline;
            TokenMessage = Tr.Format("token.error", e.Message);
            return TokenState;
        }
        finally
        {
            CheckingToken = false;
        }
        TokenMessage = Tr.Get(TokenState switch
        {
            TokenCheck.Ok => "token.ok",
            TokenCheck.Invalid => "token.invalid",
            TokenCheck.TermsNotAccepted => "token.terms",
            TokenCheck.Offline => "token.offline",
            _ => "token.missing",
        });
        return TokenState;
    }

    [RelayCommand]
    void ChangeToken() => ChangingToken = !ChangingToken;

    [RelayCommand]
    async Task RemoveTokenAsync()
    {
        if (store is null) return;
        await store.SaveTokenAsync(null);
        HasToken = false;
        TokenState = null;
        TokenMessage = "";
    }

    [RelayCommand]
    void ToggleSteps() => StepsOpened = !StepsOpened;

    /// "Abrir o tutorial": the window closes and the first-run guide opens.
    public event Action? GuideRequested;

    [RelayCommand]
    void OpenGuide() => GuideRequested?.Invoke();

    // --- pages that read from the Host ---

    bool tokenAsked, profilesRead;

    /// A page was opened (picked, or shown by a search): it reads what it shows.
    public async Task OpenedAsync(string key)
    {
        switch (key)
        {
            case "transcription":
                await AskGpuAsync();
                break;
            case "ai":
                await Ai.LoadToolsAsync();
                break;
            case "storage":
                await Storage.LoadAsync();
                break;
            case "speakers" when HasToken && !tokenAsked:
                tokenAsked = true;
                await CheckAsync(null);
                break;
            case "voices" when !profilesRead:
                profilesRead = true;
                await LoadProfilesAsync();
                break;
            case "system" when Checks.Count == 0:
                await LoadStatusAsync();
                break;
        }
    }

    async Task LoadProfilesAsync()
    {
        if (store is null) return;
        IReadOnlyList<VoiceProfileInfo> list;
        try
        {
            list = await store.ListVoiceProfilesAsync();
        }
        catch (Exception)
        {
            list = [];
        }
        Profiles.Clear();
        for (var i = 0; i < list.Count; i++) Profiles.Add(new VoiceProfileRow(list[i], i, DeleteProfileAsync));
        NoProfiles = Profiles.Count == 0;
    }

    async Task DeleteProfileAsync(string name)
    {
        if (store is null) return;
        await store.DeleteVoiceProfileAsync(name);
        await LoadProfilesAsync();
    }

    [RelayCommand]
    async Task LoadStatusAsync()
    {
        if (store is null || CheckingStatus) return;
        CheckingStatus = true;
        IReadOnlyList<StatusCheck> checks;
        try
        {
            checks = await store.GetSystemStatusAsync();
        }
        catch (Exception e)
        {
            checks = [new StatusCheck("check.host", CheckLevel.Error, "check.value", [e.Message])];
        }
        Checks.Clear();
        foreach (var c in checks) Checks.Add(new StatusRow(c));
        CheckingStatus = false;
    }
}

/// A category in the settings' left column.
public sealed class SettingsCategory(string key, string icon)
{
    public string Key { get; } = key;
    public Avalonia.Media.Geometry? Icon => Theming.Themes.Icon(icon);
    public Avalonia.Media.Geometry? IconFill => Theming.Themes.Icon(icon + ".Fill");
    public string Label => Tr.Get("settings.cat." + Key);
    public override string ToString() => Label;
}

/// A saved voice profile, with its delete button.
public sealed partial class VoiceProfileRow(VoiceProfileInfo info, int index, Func<string, Task> delete) : ObservableObject
{
    public string Name => info.Name;
    public string Initials => SpeakerViewModel.InitialsOf(info.Name);
    public Avalonia.Media.IBrush Color => Theming.Themes.SpeakerBrush(index);
    /// How many recordings the profile has, or that it could not be deleted.
    public string RecordingsText => failed ? Tr.Get("voices.delete_failed") : Tr.Plural("voices.recordings", info.Recordings);

    bool failed;

    [RelayCommand]
    async Task Delete()
    {
        try
        {
            await delete(info.Name);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("voice profile not deleted: " + e.Message);
            failed = true;
            OnPropertyChanged(nameof(RecordingsText));
        }
    }
}

/// A system check with what to do when it fails.
public sealed class StatusRow(StatusCheck check)
{
    public string Title => Tr.Get(check.Key);
    public string Detail => Tr.Format(check.Detail, [.. check.Args]);

    string IconName => check.Level switch { CheckLevel.Ok => "check", CheckLevel.Warning => "alert-triangle", _ => "x-circle" };
    public Avalonia.Media.Geometry? Icon => Theming.Themes.Icon(IconName);
    public Avalonia.Media.Geometry? IconFill => Theming.Themes.Icon(IconName + ".Fill");
    public bool IsOk => check.Level == CheckLevel.Ok;
    public bool IsWarning => check.Level == CheckLevel.Warning;
    public bool IsError => !IsOk && !IsWarning;
}

/// A theme to pick: its name, what it is like, and (in the window) a miniature of the app in it.
public sealed record ThemeOption(string Label, string About, ThemeChoice Value);

public sealed record Choice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
