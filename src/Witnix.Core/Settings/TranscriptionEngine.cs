using System.Text.Json.Serialization;

namespace Witnix.Core.Settings;

/// What transcribes. Auto is a choice only: it resolves to one of the other two.
public enum TranscriptionEngine
{
    [JsonStringEnumMemberName("auto")] Auto,
    [JsonStringEnumMemberName("whisper")] Whisper,
    [JsonStringEnumMemberName("light")] Light,
}

/// Why a choice is worse than the recommended one (Automatic) on this computer.
public enum QualityWarning { None, LightWithGpu, WhisperWithoutGpu, SmallModelInPortuguese }

/// The light engine (TinyASR, on the CPU): what it speaks, what it weighs and when it is used.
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

    // the .gz files as downloaded; here so that what the screens announce is what is fetched
    public const long LatinPackBytes = 32_201_841, FrenchGermanPackBytes = 32_274_593, DetectorBytes = 3_877_996;

    /// One language needs its pack; detecting it (null) needs both and the detector.
    public static long DownloadBytes(string? language) => language switch
    {
        null => LatinPackBytes + FrenchGermanPackBytes + DetectorBytes,
        "fr" or "de" => FrenchGermanPackBytes,
        _ => LatinPackBytes,
    };

    /// Automatic is never warned about: it is the recommendation. With more than one reason, the
    /// small model's comes first, as it is about both speed and mistakes.
    public static QualityWarning Warning(TranscriptionEngine choice, bool hasGpu, string? language, string? whisperModel) =>
        choice == TranscriptionEngine.Auto ? QualityWarning.None
        : Resolve(choice, hasGpu, language) == TranscriptionEngine.Light ? hasGpu ? QualityWarning.LightWithGpu : QualityWarning.None
        : choice != TranscriptionEngine.Whisper ? QualityWarning.None
        : language == "pt" && WhisperModels.Get(whisperModel).Id is "tiny" or "base" or "small" ? QualityWarning.SmallModelInPortuguese
        : hasGpu ? QualityWarning.None : QualityWarning.WhisperWithoutGpu;
}
