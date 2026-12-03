namespace Witnix.Core.Settings;

/// Where things live on disk. The Python app's ~/.talktrack is shared (voice profiles, its
/// settings to import); everything that belongs only to this app goes under ~/.witnix.
public sealed class AppPaths(string? home = null)
{
    public static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string SharedPythonDir { get; } = Path.Combine(home ?? UserHome, ".talktrack");

    public string PythonSettings => Path.Combine(SharedPythonDir, "settings.json");
    public string VoiceProfiles => Path.Combine(SharedPythonDir, "voice_profiles.json");

    public string OwnDir { get; } = Path.Combine(home ?? UserHome, ".witnix");
    public string Settings => Path.Combine(OwnDir, "settings.json");
    public string Jobs => Path.Combine(OwnDir, "jobs.json");
    public string Logs => Path.Combine(OwnDir, "logs");
    public string Models => Path.Combine(OwnDir, "models");
    public string OpenVinoCache => Path.Combine(OwnDir, "openvino_cache");
    /// Native runtimes downloaded on first use (whisper.cpp CUDA and cuBLAS for NVIDIA GPUs).
    public string Runtimes => Path.Combine(OwnDir, "runtimes");
}
