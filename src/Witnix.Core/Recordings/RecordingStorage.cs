namespace Witnix.Core.Recordings;

/// What a recording takes on disk and what decides whether its audio can go.
public sealed record RecordingUse(string Directory, DateTime Started, long Bytes, long AudioBytes, bool Open, bool Transcribed, bool SpeakersIdentified)
{
    public const int MatureDays = 30;

    /// When the last part stopped: a meeting continued lately is not an old one.
    public DateTime Ended { get; init; } = Started;

    /// The user's folder it is in; null in none.
    public FolderPath? Folder { get; init; }

    /// The transcript is mature: the audio is unlikely to be needed again.
    public bool Recommended(DateTime now) =>
        AudioBytes > 0 && !Open && Transcribed && SpeakersIdentified && now - Ended > TimeSpan.FromDays(MatureDays);
}

public static class RecordingStorage
{
    static readonly string[] Tracks =
        ["mic_audio.wav", "mic_audio.mp3", "system_audio.wav", "system_audio.mp3", "combined_audio.wav", "combined_audio.mp3", "mic1_raw.wav", "mic2_raw.wav"];

    /// The mic, system and combined tracks inside the folder: what "delete the audio" deletes and
    /// what is counted as audio. A track stored under another name counts when it is in the folder.
    public static IReadOnlyList<string> AudioFiles(RecordingFolder folder)
    {
        var names = (folder.ReadMetadata()?.AudioFiles.Values ?? []).Select(RecordingFolder.FileNameOf).Concat(Tracks)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return System.IO.Directory.Exists(folder.Directory)
            ? System.IO.Directory.EnumerateFiles(folder.Directory).Where(f => names.Contains(Path.GetFileName(f))).ToList()
            : [];
    }

    /// Every recording of the library. One that cannot be read now is left out.
    public static IReadOnlyList<RecordingUse> Scan(string root)
    {
        var uses = new List<RecordingUse>();
        if (!System.IO.Directory.Exists(root)) return uses;
        foreach (var dir in System.IO.Directory.EnumerateDirectories(Path.GetFullPath(root), RecordingFolder.Prefix + "*"))
        {
            try
            {
                if (Read(new RecordingFolder(dir)) is { } use) uses.Add(use);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return uses;
    }

    static RecordingUse? Read(RecordingFolder folder)
    {
        if (folder.ReadMetadata() is not { } meta) return null;
        var segments = folder.ReadTranscript()?.Segments;
        var names = folder.ReadSpeakerNames();
        var use = new RecordingUse(
            folder.Directory,
            meta.StartedAt ?? System.IO.Directory.GetCreationTime(folder.Directory),
            new DirectoryInfo(folder.Directory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length),
            AudioFiles(folder).Sum(f => new FileInfo(f).Length),
            meta.IsOpen,
            // a continued part still waiting for its text needs the audio
            segments is not null && meta.TranscribeFrom is null && meta.DraftFrom is null,
            segments?.Any(s => Identifies(s.Speaker, names)) == true);
        return use with { Ended = meta.StoppedAt ?? use.Started, Folder = meta.Folder };
    }

    /// "You" and "Remote" only say which track was heard, and "Unknown" nothing: they are someone
    /// identified once the user names them.
    static bool Identifies(string speaker, Dictionary<string, string> names) =>
        speaker is not ("" or "You" or "Remote" or "Unknown") || !string.IsNullOrWhiteSpace(names.GetValueOrDefault(speaker));
}
