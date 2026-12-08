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

    /// Where the settings were imported from, if they were.
    public string? ImportedFrom { get; set; }

    /// The saved settings; defaults when the file is missing. A corrupt file is moved aside as
    /// ".bak" and defaults are used, as the Python app does.
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), CoreJson.Default.AppSettings) ?? new AppSettings();
        }
        catch (JsonException)
        {
            JsonFile.BackupCorrupt(path);
            return new AppSettings();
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
    /// Recordings shorter than this many seconds are not transcribed automatically.
    public int MinDuration { get; set; } = 10;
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
    public int MeetingEndDelay { get; set; } = 20;
    public const int MinMeetingEndDelay = 5, MaxMeetingEndDelay = 600;
    /// Name a recording after the Teams meeting it captured, read from the meeting window's title.
    /// Off by default.
    public bool NameFromMeeting { get; set; }
    /// Closing the window keeps the app in the tray (recording, processing); it quits from the
    /// tray menu. On by default, as in Spotify or Teams.
    public bool CloseToTray { get; set; } = true;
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

    /// The first-run guide was finished or skipped (it does not open again by itself).
    public bool SetupDone { get; set; }
}
