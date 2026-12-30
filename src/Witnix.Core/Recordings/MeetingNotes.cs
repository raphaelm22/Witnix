namespace Witnix.Core.Recordings;

/// Notes an AI agent adds to a recording's notes (a summary, minutes, action items): a block at
/// the end, under a heading that says what it is, who added it and when. What is there already,
/// the user's own notes included, is never changed.
public static class MeetingNotes
{
    /// The most an agent adds at a time, in characters.
    public const int MaxText = 100_000;

    /// The heading is one line: a title or a name with line breaks cannot pose as another heading.
    public static string Block(string? title, string author, DateTime at, string text) =>
        $"── {(OneLine(title) is { Length: > 0 } t ? t : "Notes")} · {OneLine(author)} · {at:yyyy-MM-dd HH:mm} ──\n{text.Trim()}\n";

    /// The heading of a block without its frame, "Summary · Claude Code · 2026-12-08 11:40"; null for any other line.
    public static string? TitleIn(string line)
    {
        line = line.Trim();
        return line.Length > 4 && line.StartsWith("──", StringComparison.Ordinal) && line.EndsWith("──", StringComparison.Ordinal)
            ? line.Trim('─', ' ') : null;
    }

    /// The notes with the block after them, a blank line between; the notes themselves as they were.
    public static string Append(string notes, string block) =>
        notes.Length == 0 ? block
        : notes.EndsWith("\n\n", StringComparison.Ordinal) ? notes + block
        : notes.EndsWith('\n') ? notes + "\n" + block
        : notes + "\n\n" + block;

    static string OneLine(string? s) =>
        string.Join(' ', (s ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// Blocks agents added, per recording, until the app has read them. A save from the app made
/// from notes without a block (it was on its way, or the app had not reloaded yet) gets the block
/// back; once the app's notes had it, the user may edit or remove it like any other text.
/// A block is forgotten after `window` in any case.
public sealed class AddedNotes(TimeSpan window)
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(10);

    readonly Dictionary<string, List<(string Block, DateTime At)>> added = new(StringComparer.OrdinalIgnoreCase);

    public void Added(string directory, string block, DateTime now)
    {
        if (!added.TryGetValue(directory, out var list)) added[directory] = list = [];
        list.Add((block, now));
    }

    /// The notes the app saves, with any block it had not read (not in `loaded`) added back at
    /// the end. Without `loaded`, a block the save lacks is added back while it is recent.
    public string Keep(string directory, string notes, string? loaded, DateTime now)
    {
        if (!added.TryGetValue(directory, out var list)) return notes;
        list.RemoveAll(b => now - b.At > window || (loaded is not null && Has(loaded, b.Block)));
        foreach (var (block, _) in list)
            if (!Has(notes, block)) notes = MeetingNotes.Append(notes, block);
        if (list.Count == 0) added.Remove(directory);
        return notes;
    }

    // the notes box may write line ends as CR LF
    static bool Has(string notes, string block) => Plain(notes).Contains(Plain(block).TrimEnd(), StringComparison.Ordinal);

    static string Plain(string s) => s.Replace("\r", "", StringComparison.Ordinal);
}
