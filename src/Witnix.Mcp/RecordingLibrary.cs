using System.Globalization;
using System.Text;
using ModelContextProtocol;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Search;

namespace Witnix.Mcp;

/// The recordings as the AI sees them: read straight from the recording folders (never written
/// here; notes are added through the Host, their only writer), semantic search and the meeting being recorded through
/// the Host. Text is in English for the model; speaker names are the ones given in the app.
sealed class RecordingLibrary(Func<string> recordingsRoot, ISemanticSearch? semantic, ILiveTranscripts? live = null, INotesWriter? notes = null)
{
    public const string Latest = "latest";
    public const string LiveId = "live";

    public sealed record Entry(RecordingFolder Folder, RecordingMetadata Meta, DateTime StartedAt)
    {
        public string Id => Folder.Id;
        public string Title => Meta.Name ?? "Recording of " + StartedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        public bool HasTranscript => File.Exists(Folder.PathOf(RecordingFolder.TranscriptFile));
    }

    /// Newest first. Recordings still in progress are left out.
    public List<Entry> All()
    {
        var root = recordingsRoot();
        if (!Directory.Exists(root)) return [];
        var list = new List<Entry>();
        foreach (var dir in Directory.GetDirectories(root, RecordingFolder.Prefix + "*"))
        {
            var rec = new RecordingFolder(dir);
            if (rec.ReadMetadata() is not { IsOpen: false } meta) continue;
            list.Add(new Entry(rec, meta, meta.StartedAt ?? Directory.GetCreationTime(dir)));
        }
        return list.OrderByDescending(e => e.StartedAt).ToList();
    }

    /// By id ("20261026_103238"), folder name, or "latest" (the newest with a transcript).
    public Entry Find(string id)
    {
        id = id.Trim();
        var all = All();
        var found = id.Equals(Latest, StringComparison.OrdinalIgnoreCase)
            ? all.FirstOrDefault(e => e.HasTranscript)
            : all.FirstOrDefault(e => e.Id == id || e.Folder.Name == id);
        return found ?? throw new McpException($"No recording '{id}'. Use list_recordings to see the ids.");
    }

    /// The meeting being recorded. Transcribing: its text is being transcribed as it goes;
    /// Segments: the text so far (none, or what a run turned off earlier left, when it is off).
    /// Earlier: a continued meeting's transcript before this part, with names.
    public sealed record LiveEntry(string Title, DateTime StartedAt, bool Transcribing, IReadOnlyList<TranscriptSegment> Segments, Entry? Earlier = null, string Directory = "", FolderPath? Folder = null, bool Draft = false)
    {
        public bool HasText => Transcribing || Segments.Count > 0;
    }

    public async Task<LiveEntry?> LiveAsync(CancellationToken ct)
    {
        if (live is null) return null;
        LiveMeeting? meeting;
        try
        {
            meeting = await live.GetLiveAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null; // the Host went away: nothing is being recorded
        }
        if (meeting is null) return null;
        var folder = new RecordingFolder(meeting.RecordingDirectory);
        var meta = folder.ReadMetadata();
        var started = meta?.StartedAt ?? Directory.GetCreationTime(folder.Directory);
        var title = meta?.Name ?? "Recording of " + started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var earlier = meta is { IsContinuing: true } && folder.ReadTranscript() is not null ? new Entry(folder, meta, started) : null;
        return new LiveEntry(title, started, meeting.Transcribing, meeting.Segments, earlier, meeting.RecordingDirectory, meta?.Folder, meeting.Draft);
    }

    /// The list, with the meeting being recorded first when there is one and no filter leaves it out.
    public async Task<string> ListAsync(DateTime? since, DateTime? until, string? title, int limit, string? tag, string? folder, CancellationToken ct)
    {
        var list = List(since, until, title, limit, tag, folder);
        if (tag is not null || await LiveAsync(ct) is not { } now) return list;
        if ((since is not null && now.StartedAt.Date < since.Value.Date) || (until is not null && now.StartedAt.Date > until.Value.Date)
            || (!string.IsNullOrWhiteSpace(title) && !TranscriptSearch.Fold(now.Title).Contains(TranscriptSearch.Fold(title.Trim()), StringComparison.Ordinal))
            || !InFolder(now.Folder, folder))
            return list;
        var how = now.HasText
            ? $"being recorded now: get_transcript('{LiveId}') reads what was said so far"
            : $"being recorded now, without live transcription: get_transcript('{LiveId}') says how to turn it on";
        if (now.Draft && now.HasText) how += " (draft)";
        var line = $"- {LiveId} | {Stamp(now.StartedAt)} | {Minutes((DateTime.Now - now.StartedAt).TotalSeconds)} so far | {now.Title}{FolderColumn(now.Folder)} | {how}";
        return list == "No recordings found." ? "Recording now:\n" + line : line + "\n" + list;
    }

    /// get_transcript: "live" is the meeting being recorded; "latest" too, while there is one
    /// with text. Recorded without live transcription, "live" explains how to turn it on, and
    /// "latest" reads the newest finished meeting, saying so.
    public async Task<string> TranscriptAsync(string id, double? fromMinute, double? toMinute, CancellationToken ct)
    {
        id = id.Trim();
        var isLive = id.Equals(LiveId, StringComparison.OrdinalIgnoreCase);
        var isLatest = id.Equals(Latest, StringComparison.OrdinalIgnoreCase);
        var now = isLive || isLatest ? await LiveAsync(ct) : null;
        if (now is { HasText: true }) return LiveTranscript(now, fromMinute, toMinute);
        if (isLive) throw new McpException(now is null
            ? "No meeting is being recorded right now. Use list_recordings for the finished ones."
            : LiveOff(now));
        if (now is null) return Transcript(Find(id), fromMinute, toMinute);
        Entry latest;
        try
        {
            latest = Find(id);
        }
        catch (McpException)
        {
            throw new McpException(LiveOff(now));
        }
        return LiveOff(now) + "\n\nThe newest finished meeting follows.\n\n" + Transcript(latest, fromMinute, toMinute);
    }

    /// Why there is no live text, and what the AI may do about it: ask first, since the user pays
    /// for it in memory and CPU during the meeting.
    static string LiveOff(LiveEntry now) =>
        $"'{now.Title}' is being recorded right now ({Minutes((DateTime.Now - now.StartedAt).TotalSeconds)} so far), but live transcription is off. " +
        "It is turned on per meeting, because it uses the user's machine for as long as the meeting lasts (CPU, and with some settings the GPU and gigabytes of memory). " +
        "If the user wants to follow this meeting as it goes, ask them; when they agree, call start_live_transcription and read get_transcript('live') about 20 s later " +
        "(longer when much was already recorded: it catches up from the start). Otherwise the full transcript, with speakers, comes after the recording stops.";

    /// add_notes: "live" (and "latest" while a meeting is being recorded) is the meeting being
    /// recorded; any other id a finished recording.
    public async Task<string> AddNotesAsync(string id, string? title, string author, string text, CancellationToken ct)
    {
        if (notes is null) throw new McpException("Notes cannot be added here.");
        if (string.IsNullOrWhiteSpace(text)) throw new McpException("text is empty: there is nothing to add.");
        if (text.Length > MeetingNotes.MaxText) throw new McpException($"text is too long ({text.Length:N0} characters): add at most {MeetingNotes.MaxText:N0} at a time.");
        id = id.Trim();
        var isLive = id.Equals(LiveId, StringComparison.OrdinalIgnoreCase);
        var now = isLive || id.Equals(Latest, StringComparison.OrdinalIgnoreCase) ? await LiveAsync(ct) : null;
        if (isLive && now is null) throw new McpException("No meeting is being recorded right now. Use list_recordings for the finished ones.");
        string dir, name;
        DateTime started;
        if (now is not null) (dir, name, started) = (now.Directory, now.Title, now.StartedAt);
        else
        {
            var e = Find(id);
            (dir, name, started) = (e.Folder.Directory, e.Title, e.StartedAt);
        }
        try
        {
            await notes.AddNotesAsync(dir, title, author, text, ct);
        }
        catch (Exception x) when (x is not OperationCanceledException and not McpException)
        {
            throw new McpException("The notes could not be added: " + x.Message);
        }
        return $"Added to the notes of '{name}' ({started.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}), after what was there.";
    }

    /// start_live_transcription: on, for the meeting being recorded.
    public async Task<string> StartLiveAsync(CancellationToken ct)
    {
        var now = await LiveAsync(ct)
            ?? throw new McpException("No meeting is being recorded right now, so there is nothing to transcribe live. Use list_recordings for the finished ones.");
        if (now.Transcribing) return $"Live transcription of '{now.Title}' is already on: get_transcript('{LiveId}') reads what was said so far.";
        try
        {
            await live!.StartLiveAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new McpException("Live transcription could not be turned on: " + e.Message);
        }
        var sofar = Minutes((DateTime.Now - now.StartedAt).TotalSeconds);
        var resumed = now.Segments.Count > 0 ? $"where it stopped ([{Clock(now.Segments[^1].End)}])" : $"the start of the recording ({sofar} so far)";
        return $"Live transcription of '{now.Title}' is on. It catches up from {resumed}, then follows every 10 s: " +
               $"call get_transcript('{LiveId}') in about 20 s, and again for newer lines. Speakers are told apart only after the recording stops. " +
               "The user can turn it off in Witnix.";
    }

    string LiveTranscript(LiveEntry now, double? fromMinute, double? toMinute)
    {
        var sb = new StringBuilder();
        var upTo = now.Segments.Count > 0 ? now.Segments[^1].End : 0;
        sb.AppendLine($"# {now.Title} ({Stamp(now.StartedAt)}, being recorded now, id {LiveId})");
        if (!now.Transcribing)
            sb.AppendLine($"Live transcription was turned off at [{Clock(upTo)}]: no newer lines come until it is on again (start_live_transcription, if the user agrees) or the recording stops.");
        if (now.Draft)
            sb.AppendLine("This is a draft, written as the meeting goes by a lighter engine that makes more mistakes; the final version comes after the recording stops. " +
                          "It may start over in another language, so take each reading as the whole text so far.");
        if (now.Earlier is { } earlier)
        {
            // continued after a break: what was said before, as transcribed then, and the new part so far
            sb.AppendLine($"The meeting was paused and continued: this is part {earlier.Meta.Parts.Count}. Lines up to its start have names; the part being recorded has none yet (speakers are told apart after it ends).");
            sb.AppendLine();
            sb.AppendLine(Transcript(earlier, fromMinute, toMinute, withHeader: false));
            sb.AppendLine();
            sb.AppendLine($"--- {PartLine(earlier.Meta, earlier.Meta.Parts.Count - 1)}, transcribed up to [{Clock(upTo)}] ---");
            if (now.Segments.Count == 0) sb.AppendLine("(nothing transcribed yet)");
        }
        else
        {
            sb.AppendLine($"Partial transcript, transcribed up to [{Clock(upTo)}] while the meeting goes on. Speakers are only told apart after the meeting ends, so lines have no names.");
            sb.AppendLine();
            if (now.Segments.Count == 0) sb.AppendLine("(nothing transcribed yet)");
        }
        var from = (fromMinute ?? 0) * 60;
        var to = toMinute is { } m ? m * 60 : double.MaxValue;
        foreach (var s in now.Segments.Where(s => s.End >= from && s.Start <= to))
            sb.AppendLine($"[{Clock(s.Start)}] {s.Text.Trim()}");
        return sb.ToString().TrimEnd();
    }

    public string List(DateTime? since, DateTime? until, string? title, int limit, string? tag = null, string? folder = null)
    {
        var wanted = tag is null ? null : TranscriptSearch.Fold(tag.Trim().TrimStart('#'));
        var items = All().Where(e => (since is null || e.StartedAt.Date >= since.Value.Date) && (until is null || e.StartedAt.Date <= until.Value.Date)
                                     && (string.IsNullOrWhiteSpace(title) || TranscriptSearch.Fold(e.Title).Contains(TranscriptSearch.Fold(title.Trim()), StringComparison.Ordinal))
                                     && (string.IsNullOrEmpty(wanted) || e.Meta.Tags.Any(t => TranscriptSearch.Fold(t) == wanted))
                                     && InFolder(e.Meta.Folder, folder))
            .ToList();
        if (items.Count == 0) return "No recordings found.";
        var sb = new StringBuilder();
        sb.AppendLine(items.Count > limit ? $"{items.Count} recordings, the {limit} newest:" : $"{items.Count} recordings:");
        foreach (var e in items.Take(limit))
        {
            sb.Append($"- {e.Id} | {Stamp(e.StartedAt)} | {Minutes(e.Meta.Duration ?? 0)} | {e.Title}");
            if (e.Meta.Tags.Count > 0) sb.Append(" | " + string.Join(" ", e.Meta.Tags.Select(t => "#" + t)));
            sb.Append(FolderColumn(e.Meta.Folder));
            if (!e.HasTranscript) sb.Append(" | not transcribed");
            else if (Speakers(e) is { Count: > 0 } speakers) sb.Append(" | " + string.Join(", ", speakers.Select(s => s.Name)));
            if (e.HasTranscript && e.Meta.DraftFrom is not null) sb.Append(" | draft, not the final text");
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    /// Whether a recording is in the folder asked for or in one under it (none asked: any).
    /// Level by level, so "Cli" is not "Clientes". What was asked is not cut to the depth
    /// allowed, as a stored value is: a folder deeper than any holds nothing.
    static bool InFolder(FolderPath? folder, string? asked)
    {
        var names = (asked ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) return true;
        return folder is not null
            && (TranscriptSearch.Fold(folder.ToString()) + "/").StartsWith(TranscriptSearch.Fold(string.Join('/', names)) + "/", StringComparison.Ordinal);
    }

    static string FolderColumn(FolderPath? folder) => folder is null ? "" : $" | folder: {folder}";

    public sealed record Speaker(string Label, string Name, double Seconds);

    /// Who spoke and for how long, most first.
    public List<Speaker> Speakers(Entry e)
    {
        var t = e.Folder.ReadTranscript();
        if (t is null) return [];
        var namer = Namer(e);
        return t.Segments.Where(s => s.Speaker.Length > 0)
            .GroupBy(s => s.Speaker)
            .Select(g => new Speaker(g.Key, namer(g.Key), g.Sum(s => Math.Max(0, s.End - s.Start))))
            .OrderByDescending(s => s.Seconds)
            .ToList();
    }

    /// The name given in the app, or what stands for it. The person recording is marked, so
    /// "what did I promise?" can be answered.
    Func<string, string> Namer(Entry e)
    {
        var names = e.Folder.ReadSpeakerNames();
        var self = SelfSpeaker.Read(e.Folder).Speaker;
        return label =>
        {
            var me = label == self || label == "You";
            var name = names.TryGetValue(label, out var n) && n.Trim().Length > 0 ? n.Trim() : null;
            if (name is not null) return me ? name + " (the user)" : name;
            if (me) return "The user";
            return label switch
            {
                "Remote" => "Remote participant",
                "Unknown" => "Unknown",
                _ when label.StartsWith("SPEAKER_", StringComparison.Ordinal) && int.TryParse(label[8..], out var k) => $"Speaker {k + 1}",
                _ => label,
            };
        };
    }

    public string Details(Entry e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {e.Title}");
        sb.AppendLine($"id: {e.Id}");
        sb.AppendLine($"started: {Stamp(e.StartedAt)}");
        sb.AppendLine($"duration: {Minutes(e.Meta.Duration ?? 0)}");
        if (e.Meta.Tags.Count > 0) sb.AppendLine($"tags: {string.Join(", ", e.Meta.Tags)}");
        if (e.Meta.Folder is { } folder) sb.AppendLine($"folder: {folder}");
        sb.AppendLine($"directory: {e.Folder.Directory}");
        if (e.Folder.ReadTranscript() is { } t)
        {
            if (e.Meta.DraftFrom is { } from)
                sb.AppendLine(from <= 0 ? "transcript: draft, not the final text" : $"transcript: draft from [{Clock(from)}] on, not the final text there");
            if (t.Language.Length > 0) sb.AppendLine($"language: {t.Language}");
            sb.AppendLine($"segments: {t.Segments.Count}");
        }
        else sb.AppendLine("transcript: none yet");
        var speakers = Speakers(e);
        if (speakers.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Speakers");
            foreach (var s in speakers) sb.AppendLine($"- {s.Name}: {Minutes(s.Seconds)}");
        }
        if (Notes(e) is { } notes)
        {
            sb.AppendLine();
            sb.AppendLine("## Notes");
            sb.AppendLine(notes);
        }
        return sb.ToString().TrimEnd();
    }

    static string? Notes(Entry e)
    {
        var path = e.Folder.PathOf(RecordingFolder.NotesFile);
        return File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } n ? n : null;
    }

    /// "[00:12:03] Name: text" per segment; fromMinute/toMinute keep only that stretch.
    public string Transcript(Entry e, double? fromMinute = null, double? toMinute = null, bool withHeader = true)
    {
        var t = e.Folder.ReadTranscript() ?? throw new McpException($"Recording {e.Id} has not been transcribed yet.");
        var namer = Namer(e);
        var sb = new StringBuilder();
        var parts = e.Meta.Parts;
        if (withHeader)
        {
            sb.AppendLine($"# {e.Title} ({Stamp(e.StartedAt)}, {Minutes(e.Meta.Duration ?? 0)}, id {e.Id})");
            if (parts.Count > 1)
                sb.AppendLine($"Paused and continued: {parts.Count} parts, back to back (the [times] leave the breaks out).");
            if (e.Meta.DraftFrom is { } unfinished)
                sb.AppendLine($"DRAFT{(unfinished <= 0 ? "" : $" from [{Clock(unfinished)}] on")}, not the final text: written by a lighter engine while the meeting went on, " +
                              "so it has more mistakes and no speaker names. The final version was not made (transcription was off, cancelled or failed), " +
                              "or is being made now: it replaces this once the recording is transcribed in Witnix.");
            if (Notes(e) is { } notes) sb.AppendLine().AppendLine("Notes (the user's own; blocks under a ── heading were added by an AI with add_notes):").AppendLine(notes);
            sb.AppendLine();
        }
        var from = (fromMinute ?? 0) * 60;
        var to = toMinute is { } m ? m * 60 : double.MaxValue;
        var part = 0;
        // where a draft follows text that is final
        var draftAt = e.Meta.DraftFrom is > 0 and var d ? d : (double?)null;
        foreach (var s in t.Segments.Where(s => s.End >= from && s.Start <= to))
        {
            var now = part;
            while (now + 1 < parts.Count && s.Start >= parts[now + 1].Offset - 0.05) now++;
            if (now != part)
            {
                part = now;
                sb.AppendLine($"--- {PartLine(e.Meta, part)} ---");
            }
            if (s.Start >= draftAt)
            {
                sb.AppendLine("--- draft from here ---");
                draftAt = null;
            }
            var who = s.Speaker.Length > 0 ? namer(s.Speaker) + ": " : "";
            sb.AppendLine($"[{Clock(s.Start)}] {who}{s.Text.Trim()}");
        }
        return sb.ToString().TrimEnd();
    }

    /// "part 2, from 10:12 after a 12 min break"
    static string PartLine(RecordingMetadata meta, int index)
    {
        var parts = meta.Parts;
        var p = parts[index];
        var line = $"part {index + 1}, from {p.StartedAt.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        if (index > 0 && parts[index - 1].StoppedAt is { } stopped && p.StartedAt > stopped)
            line += $" after a {Minutes((p.StartedAt - stopped).TotalSeconds)} break";
        return line;
    }

    public async Task<string> SearchAsync(string query, bool byMeaning, DateTime? since, int limit, CancellationToken ct)
    {
        var entries = All().Where(e => e.HasTranscript && (since is null || e.StartedAt.Date >= since.Value.Date)).ToList();
        string? note = null;
        IReadOnlyList<SearchHit> hits;
        if (byMeaning && semantic is not null)
        {
            try
            {
                hits = await semantic.SearchAsync(query, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                note = $"(search by meaning is unavailable: {ex.Message}; these are exact text matches)";
                hits = TranscriptSearch.Text(entries.Select(e => e.Folder.Directory), query);
            }
        }
        else hits = TranscriptSearch.Text(entries.Select(e => e.Folder.Directory), query);

        var byDir = entries.ToDictionary(e => e.Folder.Directory, StringComparer.OrdinalIgnoreCase);
        var found = hits.Where(h => byDir.ContainsKey(Path.GetFullPath(h.RecordingDirectory))).Take(limit).ToList();
        if (found.Count == 0) return note is null ? "No matches." : note + "\nNo matches.";

        var sb = new StringBuilder();
        if (note is not null) sb.AppendLine(note);
        var drafts = false;
        // grouped by recording, newest first, so the answer can cite each meeting once
        foreach (var group in found.GroupBy(h => byDir[Path.GetFullPath(h.RecordingDirectory)]).OrderByDescending(g => g.Key.StartedAt))
        {
            var e = group.Key;
            var segments = e.Folder.ReadTranscript()!.Segments;
            var namer = Namer(e);
            sb.AppendLine($"## {e.Title} ({Stamp(e.StartedAt)}, id {e.Id})");
            foreach (var h in group.OrderBy(h => h.Start))
            {
                var who = h.SegmentIndex < segments.Count && segments[h.SegmentIndex].Speaker is { Length: > 0 } label ? namer(label) + ": " : "";
                var draft = h.Start >= e.Meta.DraftFrom;
                drafts |= draft;
                sb.AppendLine($"[{Clock(h.Start)}] {(draft ? "(draft) " : "")}{who}{h.Text.Trim()}");
            }
            sb.AppendLine();
        }
        if (drafts) sb.AppendLine("(draft): not the final text, written by a lighter engine while the meeting went on; it has more mistakes.");
        sb.Append("Use get_transcript with the id (and from_minute/to_minute) for the conversation around a match.");
        return sb.ToString();
    }

    static string Stamp(DateTime t) => t.ToString("yyyy-MM-dd HH:mm (ddd)", CultureInfo.InvariantCulture);

    static string Clock(double seconds)
    {
        var s = (int)seconds;
        return $"{s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}";
    }

    static string Minutes(double seconds) => seconds < 60 ? $"{seconds:0} s" : $"{Math.Round(seconds / 60):0} min";
}

/// Search by meaning, done by the Host (its Worker has the embedding model and the cache).
interface ISemanticSearch
{
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct);
}

/// The meeting being recorded (null: none). Transcribing: live transcription is on; Segments:
/// its text so far (what a run turned off earlier left, when it is off).
sealed record LiveMeeting(string RecordingDirectory, bool Transcribing, IReadOnlyList<TranscriptSegment> Segments, bool Draft = false);

/// Adds an agent's notes to a recording, through the Host (the only writer).
interface INotesWriter
{
    Task AddNotesAsync(string recordingDirectory, string? title, string author, string text, CancellationToken ct);
}

/// The meeting being recorded, from the Host, and turning its live transcription on.
interface ILiveTranscripts
{
    Task<LiveMeeting?> GetLiveAsync(CancellationToken ct);

    /// On the user's behalf, after they agreed: it costs memory and CPU for the whole meeting.
    Task StartLiveAsync(CancellationToken ct);
}
