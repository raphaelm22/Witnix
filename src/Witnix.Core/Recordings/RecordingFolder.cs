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

    /// The reads below try a held file once; `retry` waits for it (the Host, before it writes).
    public RecordingMetadata? ReadMetadata(bool retry = false) =>
        JsonFile.TryRead(PathOf(MetadataFile), retry) is JsonObject o ? new RecordingMetadata(o) : null;

    /// As ReadMetadata, but throws when the file is there and cannot be read (another program
    /// holds it): that is not a folder without metadata.
    public RecordingMetadata? LoadMetadata(bool retry = true) =>
        JsonFile.Read(PathOf(MetadataFile), retry) is JsonObject o ? new RecordingMetadata(o) : null;

    public void WriteMetadata(RecordingMetadata metadata) => JsonFile.Write(PathOf(MetadataFile), metadata.Node);

    public Transcript? ReadTranscript(bool retry = false) =>
        JsonFile.TryRead(PathOf(TranscriptFile), retry) is JsonObject o ? new Transcript(o) : null;

    /// The transcript without what is still a draft; null when there is no final text at all.
    public Transcript? ReadFinalTranscript(bool retry = false)
    {
        if (ReadTranscript(retry) is not { } all) return null;
        if (ReadMetadata(retry)?.DraftFrom is not { } from) return all;
        if (from <= 0) return null;
        var final = Transcript.Create(all.Language, all.Duration);
        foreach (var s in all.Segments.Where(s => s.Start < from)) final.Append(s);
        return final;
    }

    /// As ReadTranscript, but throws when the file is there and cannot be read (see LoadMetadata).
    public Transcript? LoadTranscript(bool retry = true) =>
        JsonFile.Read(PathOf(TranscriptFile), retry) is JsonObject o ? new Transcript(o) : null;

    public void WriteTranscript(Transcript transcript) => JsonFile.Write(PathOf(TranscriptFile), transcript.Node);

    /// transcript.json with each segment's speaker_name, and transcript.txt, from the
    /// recording's speaker names, as the Python app saves them.
    public void SaveTranscript(Transcript transcript)
    {
        var names = ReadSpeakerNames(retry: true);
        transcript.ApplySpeakerNames(names);
        WriteTranscript(transcript);
        AtomicFile.WriteAllText(PathOf(TranscriptTextFile), transcript.ToText(names));
    }

    /// {label: name}; empty when missing or unreadable.
    public Dictionary<string, string> ReadSpeakerNames(bool retry = false) =>
        Names(JsonFile.TryRead(PathOf(SpeakerNamesFile), retry));

    /// As ReadSpeakerNames, but throws when the file is there and cannot be read (see LoadMetadata).
    public Dictionary<string, string> LoadSpeakerNames(bool retry = true) =>
        Names(JsonFile.Read(PathOf(SpeakerNamesFile), retry));

    static Dictionary<string, string> Names(JsonNode? node)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is JsonObject o)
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
    public bool CanBeContinued(bool retry = false)
    {
        if (ReadMetadata(retry) is not { IsOpen: false } || AudioDeleted(retry)) return false;
        var tracks = new[] { "combined", "mic", "system" }.Select(t => AudioPath(t, retry)).OfType<string>().ToList();
        return tracks.Count > 0 && tracks.All(t => t.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));
    }

    /// The user deleted the audio and some file of it is still gone, so what is left is not the
    /// whole meeting. No longer once those files are back from the Recycle Bin: what was already
    /// missing before the deletion does not count.
    public bool AudioDeleted(bool retry = false) =>
        ReadMetadata(retry) is { AudioDeletedAt: not null } metadata
        && metadata.AudioDeletedFiles.Any(name => !File.Exists(PathOf(name)));

    /// The name in a stored path. One written on Windows is split on a Mac too, where Path does not
    /// take '\' as a separator.
    public static string FileNameOf(string path) => Path.GetFileName(path.Replace('\\', '/'));

    public string? AudioPath(string track, bool retry = false)
    {
        var stored = ReadMetadata(retry)?.AudioFiles.GetValueOrDefault(track);
        if (stored is not null)
        {
            if (File.Exists(stored)) return stored;
            var local = PathOf(FileNameOf(stored));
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
