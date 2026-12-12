using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Core.Settings;

/// One-time import of the Python app's ~/.talktrack/settings.json. Values with no equivalent
/// here are left behind: AI keys (AI is not in this app yet), faster-whisper model names, the
/// CUDA device, MP3 output. The Hugging Face token is returned separately, for the secret store,
/// and never written to this app's settings.
public static class SettingsImporter
{
    public sealed record Result(AppSettings Settings, string? HuggingFaceToken);

    /// The imported settings, or null when there is no Python settings file, or it is not JSON.
    /// Throws when it cannot be read: this happens once, and defaults would take its place.
    public static Result? Import(string pythonSettingsPath)
    {
        if (JsonFile.Read(pythonSettingsPath) is not JsonObject root) return null;
        var s = new AppSettings { ImportedFrom = pythonSettingsPath };

        var audio = root["audio"] as JsonObject;
        s.Audio.CaptureMode = Str(audio, "capture_mode") == "per_app" ? CaptureMode.PerApp : CaptureMode.Device;
        s.Audio.SelectedApps = StrList(audio, "selected_apps");
        s.Audio.HiddenDevices = StrList(audio, "hidden_devices");
        s.Audio.LastMic = Str(audio, "last_mic") ?? "";
        s.Audio.LastMic2 = Str(audio, "last_mic2") ?? "";
        s.Audio.MicCount = Int(audio, "mic_count") is 2 ? 2 : 1;
        s.Audio.MicMuteOnStart = Bool(audio, "mic_mute_on_start") ?? false;
        s.Audio.MicGain = Num(audio, "mic_gain") ?? 1.0;

        if (Str(root["output"] as JsonObject, "directory") is { Length: > 0 } dir) s.Output.Directory = dir;

        var tr = root["transcription"] as JsonObject;
        s.Transcription.Language = Str(tr, "language") is { Length: > 0 } lang ? lang : null;
        s.Transcription.Device = Str(tr, "device") switch
        {
            "intel_gpu" => ComputeDevice.Gpu,
            "cpu" => ComputeDevice.Cpu,
            "cuda" => ComputeDevice.Nvidia,
            _ => ComputeDevice.Auto,
        };
        s.Transcription.MinDuration = Int(tr, "min_duration") ?? s.Transcription.MinDuration;
        // "live" is not imported: live transcription is turned on by hand, per meeting

        var di = root["diarization"] as JsonObject;
        s.Diarization.Enabled = Bool(di, "enabled") ?? true;
        s.Diarization.MinSpeakers = Int(di, "min_speakers");
        s.Diarization.MaxSpeakers = Int(di, "max_speakers");
        s.Diarization.VoiceProfiles = Bool(di, "voice_profiles") ?? false;

        var ge = root["general"] as JsonObject;
        s.General.MinRecordingLength = Int(ge, "min_recording_length") ?? s.General.MinRecordingLength;
        s.General.AutoTranscribe = Bool(ge, "auto_transcribe") ?? true;
        s.General.MeetingEndPrompt = Bool(ge, "meeting_end_prompt") ?? true;

        var token = Str(di, "hf_token") ?? Str(di, "huggingface_token");
        return new Result(s, string.IsNullOrWhiteSpace(token) ? null : token.Trim());
    }

    static string? Str(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static bool? Bool(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    static double? Num(JsonObject? o, string key) => o?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    static int? Int(JsonObject? o, string key) => Num(o, key) is { } d && d == Math.Floor(d) ? (int)d : null;

    static List<string> StrList(JsonObject? o, string key) =>
        o?[key] is JsonArray a ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList() : [];
}
