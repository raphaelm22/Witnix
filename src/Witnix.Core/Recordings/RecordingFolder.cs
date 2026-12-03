using System.Globalization;
using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Core.Recordings;

/// One recording directory, `recording_YYYYMMDD_HHMMSS`, in the Python app's layout.
public sealed class RecordingFolder(string directory)
{
    public const string Prefix = "recording_";
    public const string MetadataFile = "metadata.json";
    public const string TranscriptFile = "transcript.json";
    public const string TranscriptTextFile = "transcript.txt";
    public const string SpeakerNamesFile = "speaker_names.json";
    public const string NotesFile = "notes.txt";

    public string Directory { get; } = Path.GetFullPath(directory);

    /// The directory name, which is what voice profiles use to identify a recording.
    public string Name => Path.GetFileName(Directory);

    /// "20261016_151340" for "recording_20261016_151340".
    public string Id => Name.StartsWith(Prefix, StringComparison.Ordinal) ? Name[Prefix.Length..] : Name;

    public string PathOf(string file) => Path.Combine(Directory, file);

    public static string NewName(DateTime startedAt) =>
        Prefix + startedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

    public RecordingMetadata? ReadMetadata() =>
        JsonFile.TryRead(PathOf(MetadataFile)) is JsonObject o ? new RecordingMetadata(o) : null;

    public void WriteMetadata(RecordingMetadata metadata) => JsonFile.Write(PathOf(MetadataFile), metadata.Node);

    public Transcript? ReadTranscript() =>
        JsonFile.TryRead(PathOf(TranscriptFile)) is JsonObject o ? new Transcript(o) : null;

    public void WriteTranscript(Transcript transcript) => JsonFile.Write(PathOf(TranscriptFile), transcript.Node);

    /// transcript.json with each segment's speaker_name, and transcript.txt, from the
    /// recording's speaker names, as the Python app saves them.
    public void SaveTranscript(Transcript transcript)
    {
        var names = ReadSpeakerNames();
        transcript.ApplySpeakerNames(names);
        WriteTranscript(transcript);
        AtomicFile.WriteAllText(PathOf(TranscriptTextFile), transcript.ToText(names));
    }

    /// {label: name}; empty when missing or unreadable.
    public Dictionary<string, string> ReadSpeakerNames()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (JsonFile.TryRead(PathOf(SpeakerNamesFile)) is JsonObject o)
            foreach (var (label, value) in o)
                if (value is JsonValue v && v.TryGetValue<string>(out var name))
                    names[label] = name;
        return names;
    }

    public void WriteSpeakerNames(IReadOnlyDictionary<string, string> names)
    {
        var o = new JsonObject();
        foreach (var (label, name) in names) o[label] = name;
        JsonFile.Write(PathOf(SpeakerNamesFile), o);
    }

    /// The path of an audio track ("mic", "system", "combined") from metadata, falling back to
    /// the same file name inside this directory when the stored absolute path no longer exists
    /// (the recordings folder was moved), and to the default file names when metadata is missing.
    /// Stopped, with WAV tracks a new part can be joined to (MP3 output replaces them in a
    /// Python app library).
    public bool CanBeContinued()
    {
        if (ReadMetadata() is not { IsOpen: false }) return false;
        var tracks = new[] { "combined", "mic", "system" }.Select(AudioPath).OfType<string>().ToList();
        return tracks.Count > 0 && tracks.All(t => t.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));
    }

    public string? AudioPath(string track)
    {
        var stored = ReadMetadata()?.AudioFiles.GetValueOrDefault(track);
        if (stored is not null)
        {
            if (File.Exists(stored)) return stored;
            var local = PathOf(Path.GetFileName(stored));
            if (File.Exists(local)) return local;
        }
        foreach (var ext in new[] { ".wav", ".mp3" })
        {
            var guess = PathOf($"{track}_audio{ext}");
            if (File.Exists(guess)) return guess;
        }
        return null;
    }
}
