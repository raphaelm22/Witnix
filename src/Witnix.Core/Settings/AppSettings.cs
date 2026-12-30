using System.Text.Json;
using System.Text.Json.Serialization;
using Witnix.Core.IO;

namespace Witnix.Core.Settings;

/// This app's own settings, ~/.witnix/settings.json. The Python app's settings.json is
/// imported once (SettingsImporter) and never written: the Python app rewrites its whole file
/// on every change, so sharing it would lose edits. Secrets are never stored here.
public sealed class AppSettings
{
    public AudioSettings Audio { get; set; } = new();
    public OutputSettings Output { get; set; } = new();
    public TranscriptionSettings Transcription { get; set; } = new();
    public DiarizationSettings Diarization { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public Ai.AiSettings Ai { get; set; } = new();

    /// Where the settings were imported from, if they were.
    public string? ImportedFrom { get; set; }

    /// What an install that never had settings starts with.
    public static AppSettings NewInstall() =>
        new() { Transcription = { Engine = TranscriptionEngine.Auto, LiveEngine = LiveEngine.Light } };

    /// The saved settings; a new install's when the file is missing. A corrupt file is moved aside as
    /// ".bak" and defaults are used, as the Python app does. Throws when the file is there but
    /// cannot be read, so it is never taken for defaults and saved over. `retry` waits up to
    /// about a second for a held file: not for the UI thread.
    public static AppSettings Load(string path, bool retry = true)
    {
        try
        {
            return JsonSerializer.Deserialize(JsonFile.ReadText(path, retry), CoreJson.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return NewInstall();
        }
        catch (JsonException)
        {
            JsonFile.BackupCorrupt(path);
            return new AppSettings();
        }
    }

    /// Load in one try, for the UI thread: null when the file cannot be read now.
    public static AppSettings? TryLoad(string path)
    {
        try
        {
            return Load(path, retry: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// A deep copy (through JSON), to edit without touching the original.
    public AppSettings Clone() => JsonSerializer.Deserialize(JsonSerializer.Serialize(this, CoreJson.Default.AppSettings), CoreJson.Default.AppSettings)!;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(this, CoreJson.Default.AppSettings));
    }
}

// written in snake_case, as settings files already on disk have them
public enum CaptureMode
{
    [JsonStringEnumMemberName("device")] Device,
    [JsonStringEnumMemberName("per_app")] PerApp,
}

public enum ComputeDevice
{
    [JsonStringEnumMemberName("auto")] Auto,
    [JsonStringEnumMemberName("gpu")] Gpu,
    [JsonStringEnumMemberName("cpu")] Cpu,
    [JsonStringEnumMemberName("nvidia")] Nvidia,
}

public sealed class AudioSettings
{
    public CaptureMode CaptureMode { get; set; } = CaptureMode.Device;
    public List<string> SelectedApps { get; set; } = [];
    public List<string> HiddenDevices { get; set; } = [];
    public string LastMic { get; set; } = "";
    public string LastMic2 { get; set; } = "";
    public int MicCount { get; set; } = 1;
    public bool MicMuteOnStart { get; set; }
    public double MicGain { get; set; } = 1.0;
}

public sealed class OutputSettings
{
    /// The recordings folder, shared with the Python app.
    public string Directory { get; set; } = Path.Combine(AppPaths.UserHome, "Witnix", "recordings");
}

public sealed class TranscriptionSettings
{
    /// Whisper language code ("pt"), or null to detect it.
    public string? Language { get; set; }
    /// Auto = an NVIDIA GPU (CUDA) when there is one, else the Intel GPU when it works, else the CPU.
    public ComputeDevice Device { get; set; } = ComputeDevice.Auto;
    /// The Whisper model, by WhisperModels id. Smaller is faster and lighter on memory, larger
    /// is more accurate.
    public string Model { get; set; } = WhisperModels.DefaultId;
    /// Whisper is what settings saved before the choice existed mean; only a new install starts
    /// on Auto (AppSettings.NewInstall), so an update changes nobody's engine.
    public TranscriptionEngine Engine { get; set; } = TranscriptionEngine.Whisper;
    /// The engine of the text while recording. As Engine: settings from before the choice mean
    /// Whisper, and only a new install starts on the light draft.
    public LiveEngine LiveEngine { get; set; } = LiveEngine.Whisper;
    /// Recordings shorter than this many seconds are not transcribed automatically.
    public int MinDuration { get; set; } = 10;

    /// The language transcripts are in: English for an English-only model, whatever Language
    /// says (a settings file written by hand, or by an older build, can pair them).
    public string? ModelLanguage() => WhisperModels.Get(Model).EnglishOnly ? "en" : Language;
}

public sealed class DiarizationSettings
{
    public bool Enabled { get; set; } = true;
    public int? MinSpeakers { get; set; }
    public int? MaxSpeakers { get; set; }
    /// Recognise named speakers across recordings. Off by default: voice embeddings are biometric data.
    public bool VoiceProfiles { get; set; }
}

public sealed class GeneralSettings
{
    public int MinRecordingLength { get; set; } = 5;
    public bool AutoTranscribe { get; set; } = true;
    public bool MeetingEndPrompt { get; set; } = true;
    /// Start recording when a call begins in one of AutoRecordApps, with the devices that app is
    /// using (else Windows' default for calls), following them as they change, and without the
    /// microphone in a meeting only listened to; stop when the call ends. Off by default.
    public bool AutoRecord { get; set; }
    /// The meeting apps that start a recording, by MeetingApps name.
    public List<string> AutoRecordApps { get; set; } = ["Microsoft Teams"];
    /// Seconds a meeting must have been over before its recording stops (or the meeting-end
    /// question shows): a moment off the microphone, a device change, is not the end.
    public int MeetingEndDelay { get; set; } = 5;
    public const int MinMeetingEndDelay = 5, MaxMeetingEndDelay = 600;
    /// Name a recording after the Teams meeting it captured, read from the meeting window's title.
    /// Off by default.
    public bool NameFromMeeting { get; set; }
    /// Closing the window keeps the app in the tray (recording, processing); it quits from the
    /// tray menu. On by default, as in Spotify or Teams.
    public bool CloseToTray { get; set; } = true;
}

public enum NoticeCorner
{
    [JsonStringEnumMemberName("bottom_right")] BottomRight,
    [JsonStringEnumMemberName("bottom_left")] BottomLeft,
    [JsonStringEnumMemberName("top_right")] TopRight,
    [JsonStringEnumMemberName("top_left")] TopLeft,
}

public enum ThemeChoice
{
    /// Dracula when Windows is in dark mode, Hero when it is in light mode.
    [JsonStringEnumMemberName("system")] System,
    [JsonStringEnumMemberName("dracula")] Dracula,
    [JsonStringEnumMemberName("hero")] Hero,
}

public sealed class UiSettings
{
    /// "pt-BR", "en"…, or null for the Windows display language.
    public string? Language { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.Dracula;

    /// Also take the pre-releases (v1.5.0-beta.1…) when looking for an update. Off by default; the
    /// stable release that follows a beta is newer than it, so a beta install moves on by itself.
    public bool BetaUpdates { get; set; }

    /// Show the small bar with the recording's controls while Witnix is minimized or in the tray.
    public bool FloatingBar { get; set; } = true;

    /// Where the floating bar was last dragged to, in screen pixels; null until it is.
    public int? FloatingBarX { get; set; }
    public int? FloatingBarY { get; set; }

    /// Leave Witnix out of screen sharing and captures, the user's own screenshots included.
    public bool HideFromCapture { get; set; }

    /// The first-run guide was finished or skipped (it does not open again by itself).
    public bool SetupDone { get; set; }

    /// Where the "recording started" notice appears: OtherScreen, a screen without the meeting
    /// (the meeting's own when there is only one), MeetingScreen, or the position of a screen in
    /// the system's list (0 is the main one). Not on the meeting's screen by default: that is the
    /// one that gets shared.
    public int NoticeScreen { get; set; } = OtherScreen;

    public const int MeetingScreen = -1, OtherScreen = -2;

    public NoticeCorner NoticeCorner { get; set; } = NoticeCorner.BottomRight;

    /// What the screenshot button takes: the meeting's window (Teams or Zoom), or a whole screen,
    /// by its position in the system's list (0 is the main one).
    public int ScreenshotScreen { get; set; } = ScreenshotWindow;

    public const int ScreenshotWindow = -1;

    /// How many seconds the "recording started" notice stays (the mouse on it holds it).
    public int NoticeSeconds { get; set; } = DefaultNoticeSeconds;

    public const int DefaultNoticeSeconds = 15, MinNoticeSeconds = 3, MaxNoticeSeconds = 120;

    public static int FitNoticeSeconds(int seconds) => Math.Clamp(seconds, MinNoticeSeconds, MaxNoticeSeconds);

    /// The sidebar lists by folder instead of by day. Off for whoever updates the app.
    public bool FoldersView { get; set; }

    /// The share of the two panes' height the folders take, as last adjusted.
    public double FoldersSplit { get; set; } = DefaultFoldersSplit;

    public const double DefaultFoldersSplit = 0.5;

    /// The height of the tags in the sidebar, as last adjusted: two rows at first.
    public double TagsHeight { get; set; } = DefaultTagsHeight;

    public const double DefaultTagsHeight = 72, MinTagsHeight = 36, MaxTagsHeight = 2000;

    /// The tags are folded away under their heading.
    public bool TagsCollapsed { get; set; }

    /// The sidebar is folded to a rail (Ctrl+B).
    public bool SidebarCollapsed { get; set; }

    public bool FoldersPaneCollapsed { get; set; }
    public bool LoosePaneCollapsed { get; set; }

    /// The left column's width, as last dragged (shown narrower when the window is small).
    public double SidebarWidth { get; set; } = DefaultSidebarWidth;

    public const double DefaultSidebarWidth = 320, MinSidebarWidth = 220, MaxSidebarWidth = 520;

    /// Written to the settings of whoever never dragged the edge: read as today's default.
    public const double OldDefaultSidebarWidth = 280;

    /// The default in a window too narrow for the notes beside the conversation.
    public const double NarrowSidebarWidth = 264;

    /// The notes column's width beside the conversation, as last dragged (shown narrower when
    /// the window is small).
    public double NotesWidth { get; set; } = DefaultNotesWidth;

    public const double DefaultNotesWidth = 392, MinNotesWidth = 260;

    /// Written to the settings of whoever never dragged the notes' edge: read as today's default.
    public const double OldDefaultNotesWidth = 340;

    /// The conversation keeps at least this much, its own margins included, whatever the widths dragged.
    public const double MinConversationWidth = 460;

    /// How wide the sidebar may be in a window this wide, leaving the conversation (and the
    /// notes beside it at their narrowest) their room.
    public static double SidebarLimit(double window, bool notesBeside) =>
        Math.Clamp(window - MinConversationWidth - (notesBeside ? MinNotesWidth : 0), MinSidebarWidth, MaxSidebarWidth);

    /// How wide the notes may be beside the conversation, with the sidebar this wide: as wide as
    /// the window allows, the conversation keeping its least.
    public static double NotesLimit(double window, double sidebar) =>
        Math.Max(MinNotesWidth, window - sidebar - MinConversationWidth);

    /// A width read from the settings, within its bounds (its default if it is not a number).
    public static double Fit(double width, double fallback, double min, double max) =>
        Math.Clamp(double.IsFinite(width) ? width : fallback, min, Math.Max(min, max));
}
