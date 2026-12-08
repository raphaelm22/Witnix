using Witnix.Core.Settings;

namespace Witnix.Core.Tests;

public class SettingsTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("tt-settings-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    // Shape of the Python app's settings.json (app/utils/config.py DEFAULT_CONFIG), with a fake token.
    const string PythonSettings = """
        {
          "audio": {"sample_rate": 16000, "capture_mode": "per_app", "selected_apps": ["Microsoft Teams"],
                    "hidden_devices": ["Voicemeeter"], "last_mic": "Headset", "mic_count": 2, "mic_gain": 1.5},
          "output": {"directory": "D:\\Recordings", "format": "mp3"},
          "transcription": {"model_size": "large-v3-turbo", "language": "pt", "device": "intel_gpu",
                            "min_duration": 30, "batch_size": 1, "live": true},
          "diarization": {"enabled": true, "hf_token": "hf_fake_for_test", "min_speakers": null, "max_speakers": 6,
                          "voice_profiles": true},
          "ai": {"provider": "claude", "api_key": "sk-fake", "provider_settings": {"claude": {"api_key": "sk-fake"}}},
          "general": {"min_recording_length": 5, "auto_transcribe": true, "meeting_end_prompt": false,
                      "minimize_to_tray": true}
        }
        """;

    [Fact]
    public void Import_maps_what_has_an_equivalent()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, PythonSettings);

        var (s, token) = SettingsImporter.Import(path)!;

        Assert.Equal(CaptureMode.PerApp, s.Audio.CaptureMode);
        Assert.Equal(["Microsoft Teams"], s.Audio.SelectedApps);
        Assert.Equal(2, s.Audio.MicCount);
        Assert.Equal(1.5, s.Audio.MicGain);
        Assert.Equal(@"D:\Recordings", s.Output.Directory);
        Assert.Equal("pt", s.Transcription.Language);
        Assert.Equal(ComputeDevice.Gpu, s.Transcription.Device);
        Assert.Equal(30, s.Transcription.MinDuration);
        Assert.Null(s.Diarization.MinSpeakers);
        Assert.Equal(6, s.Diarization.MaxSpeakers);
        Assert.True(s.Diarization.VoiceProfiles);
        Assert.False(s.General.MeetingEndPrompt);
        Assert.Equal("hf_fake_for_test", token);
    }

    [Fact]
    public void Imported_settings_never_carry_secrets()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, PythonSettings);
        var own = Path.Combine(dir, "dotnet", "settings.json");

        SettingsImporter.Import(path)!.Settings.Save(own);

        var text = File.ReadAllText(own);
        Assert.DoesNotContain("hf_fake_for_test", text);
        Assert.DoesNotContain("sk-fake", text);
    }

    [Theory]
    [InlineData("cuda", ComputeDevice.Nvidia)]
    [InlineData("cpu", ComputeDevice.Cpu)]
    [InlineData("something_new", ComputeDevice.Auto)]
    public void Device_without_an_equivalent_becomes_auto(string device, ComputeDevice expected)
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, $$$"""{"transcription": {"device": "{{{device}}}"}}""");
        Assert.Equal(expected, SettingsImporter.Import(path)!.Settings.Transcription.Device);
    }

    [Fact]
    public void Missing_python_settings_import_nothing() =>
        Assert.Null(SettingsImporter.Import(Path.Combine(dir, "nope.json")));

    [Fact]
    public void Corrupt_own_settings_fall_back_to_defaults()
    {
        var own = Path.Combine(dir, "settings.json");
        File.WriteAllText(own, "{broken");
        Assert.True(AppSettings.Load(own).Diarization.Enabled);
        Assert.True(File.Exists(own + ".bak"));
    }

    [Fact]
    public void Settings_written_by_earlier_builds_still_load()
    {
        var own = Path.Combine(dir, "settings.json");
        File.WriteAllText(own, """{"audio": {"capture_mode": "per_app"}, "transcription": {"device": "gpu", "language": "pt"}}""");
        var s = AppSettings.Load(own);
        Assert.Equal(CaptureMode.PerApp, s.Audio.CaptureMode);
        Assert.Equal(ComputeDevice.Gpu, s.Transcription.Device);
        s.Save(own);
        Assert.Contains("\"per_app\"", File.ReadAllText(own));
    }

    [Fact]
    public void Own_settings_round_trip()
    {
        var own = Path.Combine(dir, "settings.json");
        var s = new AppSettings();
        s.Transcription.Language = "pt";
        s.Audio.CaptureMode = CaptureMode.PerApp;
        s.Transcription.Device = ComputeDevice.Nvidia;
        s.Save(own);
        Assert.Contains("\"nvidia\"", File.ReadAllText(own));
        var back = AppSettings.Load(own);
        Assert.Equal("pt", back.Transcription.Language);
        Assert.Equal(CaptureMode.PerApp, back.Audio.CaptureMode);
        Assert.Equal(ComputeDevice.Nvidia, back.Transcription.Device);
    }

    [Theory]
    [InlineData("small.en", "pt", "en")]
    [InlineData("small.en", null, "en")]
    [InlineData("small", "pt", "pt")]
    [InlineData("large-v3-turbo", null, null)]
    public void An_English_only_model_transcribes_English(string model, string? language, string? expected) =>
        Assert.Equal(expected, new TranscriptionSettings { Model = model, Language = language }.ModelLanguage());
}
