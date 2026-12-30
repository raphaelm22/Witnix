using System.Text.Json.Serialization;

namespace Witnix.Core.Settings;

/// What transcribes. Auto is a choice only: it resolves to one of the other two.
public enum TranscriptionEngine
{
    [JsonStringEnumMemberName("auto")] Auto,
    [JsonStringEnumMemberName("whisper")] Whisper,
    [JsonStringEnumMemberName("light")] Light,
}

/// The light engine (TinyASR, on the CPU): what it speaks and when it is used.
public static class LightEngine
{
    public static IReadOnlyList<string> Languages { get; } = ["pt", "en", "es", "it", "fr", "de"];

    /// Auto is Whisper where it has a GPU to run on and the light engine where it has none. A
    /// language the light engine does not speak (typed into the settings by hand) is Whisper's,
    /// whatever was chosen; null (detect) is for the engine to find out from the audio.
    public static TranscriptionEngine Resolve(TranscriptionEngine choice, bool hasGpu, string? language) =>
        choice == TranscriptionEngine.Whisper || (choice == TranscriptionEngine.Auto && hasGpu)
        || (language is not null && !Languages.Contains(language))
            ? TranscriptionEngine.Whisper
            : TranscriptionEngine.Light;
}
