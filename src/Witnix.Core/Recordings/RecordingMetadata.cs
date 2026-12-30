using System.Globalization;
using System.Text.Json.Nodes;

namespace Witnix.Core.Recordings;

/// metadata.json. The Python app writes it only at Stop; this app writes a provisional one at
/// start (no "stopped_at"), so an in-progress recording is never mistaken for a crash orphan
/// and a crashed one can be recovered.
public sealed class RecordingMetadata(JsonObject node)
{
    public JsonObject Node { get; } = node;

    public static RecordingMetadata Start(RecordingFolder folder, DateTime startedAt) => new(new JsonObject
    {
        ["id"] = folder.Id,
        ["directory"] = folder.Directory,
        ["started_at"] = Iso(startedAt),
    });

    public string? Id => Str("id");
    public string? Name
    {
        get => Str("name");
        set => Node["name"] = value;
    }
    /// Labels the user gives the recording ("1-on-1", "Produto"), to find it again. Only
    /// this app writes them; the Python app keeps them as it keeps any key it does not know.
    public IReadOnlyList<string> Tags
    {
        get => Node["tags"] is JsonArray a
            ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var t) ? t : null).OfType<string>().ToList()
            : [];
        set
        {
            if (value.Count == 0) Node.Remove("tags");
            else Node["tags"] = new JsonArray(value.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        }
    }

    /// Tags as typed by people: trimmed, without a leading '#', no blanks, no repeats
    /// (ignoring case; the first spelling wins), in the order given.
    public static List<string> CleanTags(IEnumerable<string> tags) =>
        tags.Select(t => t.Trim().TrimStart('#').Trim()).Where(t => t.Length > 0)
            .DistinctBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// The virtual folder the recording is in (null: none). Only this app writes it.
    public FolderPath? Folder
    {
        get => FolderPath.Parse(StoredFolder);
        set => StoredFolder = value?.ToString();
    }

    /// The "folder" text as it is in the file, for putting it back.
    public string? StoredFolder
    {
        get => Str("folder");
        set
        {
            if (value is null) Node.Remove("folder");
            else Node["folder"] = value;
        }
    }

    public DateTime? StartedAt => Date("started_at");
    public DateTime? StoppedAt => Date("stopped_at");
    public double? Duration => Node["duration"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    public bool Recovered => Node["recovered"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// When the user deleted the audio, keeping the rest (null: never). Only this app writes it.
    public DateTime? AudioDeletedAt
    {
        get => Date("audio_deleted_at");
        set
        {
            if (value is { } at) Node["audio_deleted_at"] = Iso(at);
            else Node.Remove("audio_deleted_at");
        }
    }

    /// The names of the files that deletion removes: with all of them back, nothing is missing.
    public IReadOnlyList<string> AudioDeletedFiles
    {
        get => Node["audio_deleted_files"] is JsonArray a
            ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var name) ? name : null).OfType<string>().ToList()
            : [];
        set
        {
            if (value.Count > 0) Node["audio_deleted_files"] = new JsonArray(value.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            else Node.Remove("audio_deleted_files");
        }
    }

    /// The engine that wrote the text. Recordings without the key are Whisper's.
    public Settings.TranscriptionEngine TranscribedWith
    {
        get => Str("transcribed_with") == "light" ? Settings.TranscriptionEngine.Light : Settings.TranscriptionEngine.Whisper;
        set => Node["transcribed_with"] = value == Settings.TranscriptionEngine.Light ? "light" : "whisper";
    }

    /// The transcript from this second on is a draft, written by the light engine while the
    /// meeting was recorded and never replaced by a final text (null: all of it is final).
    /// 0: the whole of it. Only this app writes it.
    public double? DraftFrom
    {
        get => Num(Node, "draft_from");
        set
        {
            if (value is null) Node.Remove("draft_from");
            else Node["draft_from"] = value;
        }
    }

    /// "Transcribe again in the best quality" was asked: kept here until that text is saved, so
    /// the request outlives the Host.
    public bool BestQuality
    {
        get => Node["best_quality"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        set
        {
            if (value) Node["best_quality"] = true;
            else Node.Remove("best_quality");
        }
    }

    /// Started (or continued) and never stopped: in progress, or interrupted by a crash.
    public bool IsOpen => StoppedAt is null || IsContinuing;

    public IReadOnlyDictionary<string, string> AudioFiles
    {
        get
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Node["audio_files"] is JsonObject o)
                foreach (var (track, value) in o)
                    if (value is JsonValue v && v.TryGetValue<string>(out var path))
                        files[track] = path;
            return files;
        }
    }

    public void Stop(DateTime stoppedAt, double duration, IReadOnlyDictionary<string, string> audioFiles)
    {
        Node["stopped_at"] = Iso(stoppedAt);
        Node["duration"] = duration;
        var files = new JsonObject();
        foreach (var (track, path) in audioFiles) files[track] = path;
        Node["audio_files"] = files;
    }

    /// The stretches recorded, when the meeting was paused and continued: each one's clock times
    /// and where it starts in the audio (the parts are joined back to back, the pause cut out).
    /// A recording never continued has one part, made from started_at/stopped_at.
    public IReadOnlyList<RecordingPart> Parts
    {
        get
        {
            var parts = new List<RecordingPart>();
            if (Node["parts"] is JsonArray a)
                foreach (var p in a.OfType<JsonObject>())
                    if (DateOf(p, "started_at") is { } started)
                        parts.Add(new RecordingPart(started, DateOf(p, "stopped_at"), Num(p, "offset") ?? 0, Num(p, "duration")));
            if (parts.Count == 0 && StartedAt is { } s) parts.Add(new RecordingPart(s, StoppedAt, 0, Duration));
            return parts;
        }
    }

    /// A part is being recorded after the first one (the recording was continued).
    public bool IsContinuing => Parts is [_, _, ..] && Parts[^1].StoppedAt is null;

    /// Where the job starts when a continued part waits to be transcribed: only what comes
    /// after it is new. Null: the whole recording.
    public double? TranscribeFrom
    {
        get => Num(Node, "transcribe_from");
        set
        {
            if (value is null) Node.Remove("transcribe_from");
            else Node["transcribe_from"] = value;
        }
    }

    /// Starts another part at the end of the audio (offset, in seconds). The recording stays
    /// stopped as far as the Python app knows: its stopped_at moves on when this part stops.
    public void BeginPart(DateTime startedAt, double offset)
    {
        var parts = new JsonArray(Parts.Select(p => (JsonNode)PartNode(p)).ToArray());
        parts.Add((JsonNode)PartNode(new RecordingPart(startedAt, null, offset, null)));
        Node["parts"] = parts;
    }

    /// The part being recorded stopped: the audio now ends after it.
    public void EndPart(DateTime stoppedAt, double partDuration, IReadOnlyDictionary<string, string> audioFiles)
    {
        var parts = Parts.ToList();
        var last = parts[^1] with { StoppedAt = stoppedAt, Duration = partDuration };
        parts[^1] = last;
        Node["parts"] = new JsonArray(parts.Select(p => (JsonNode)PartNode(p)).ToArray());
        Stop(stoppedAt, last.Offset + partDuration, audioFiles);
        TranscribeFrom = Math.Min(TranscribeFrom ?? last.Offset, last.Offset);
    }

    /// The last part was paused and resumed while it was recorded: it becomes one part per
    /// stretch. Each stretch: its clock times and where it starts in that part's audio, in
    /// seconds; the last one runs to the part's end. With one stretch nothing changes.
    public void SplitLastPart(IReadOnlyList<(DateTime StartedAt, DateTime? StoppedAt, double Offset)> stretches)
    {
        if (stretches.Count < 2) return;
        var parts = Parts.ToList();
        var last = parts[^1];
        var length = last.Duration ?? 0;
        parts.RemoveAt(parts.Count - 1);
        for (var i = 0; i < stretches.Count; i++)
        {
            var (started, stopped, offset) = stretches[i];
            var end = i + 1 < stretches.Count ? Math.Min(stretches[i + 1].Offset, length) : length;
            offset = Math.Min(offset, length);
            parts.Add(new RecordingPart(started, i + 1 < stretches.Count ? stopped : last.StoppedAt, last.Offset + offset, Math.Max(0, end - offset)));
        }
        Node["parts"] = new JsonArray(parts.Select(p => (JsonNode)PartNode(p)).ToArray());
    }

    /// The part being recorded was too short to keep: the recording is as it was.
    public void DropPart()
    {
        var parts = Parts.ToList();
        parts.RemoveAt(parts.Count - 1);
        if (parts.Count <= 1) Node.Remove("parts");
        else Node["parts"] = new JsonArray(parts.Select(p => (JsonNode)PartNode(p)).ToArray());
    }

    static JsonObject PartNode(RecordingPart p)
    {
        var o = new JsonObject { ["started_at"] = Iso(p.StartedAt), ["offset"] = Math.Round(p.Offset, 6) };
        if (p.StoppedAt is { } stopped) o["stopped_at"] = Iso(stopped);
        if (p.Duration is { } d) o["duration"] = Math.Round(d, 3);
        return o;
    }

    static double? Num(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    static DateTime? DateOf(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s)
        && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;

    string? Str(string key) => Node[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    DateTime? Date(string key) =>
        Str(key) is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : null;

    // Python's datetime.now().isoformat(): local time, no offset, microseconds
    static string Iso(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture);
}

/// One stretch of a recording: its clock times, and where it starts in the joined audio.
public sealed record RecordingPart(DateTime StartedAt, DateTime? StoppedAt, double Offset, double? Duration);
