namespace Witnix.Core.Recordings;

/// Notes an AI agent adds to a recording's notes (a summary, minutes, action items): a block at
/// the end, under a heading that says what it is, who added it and when. What is there already,
/// the user's own notes included, is never changed.
public static class MeetingNotes
{
    public static string Block(string? title, string author, DateTime at, string text) =>
        $"── {(string.IsNullOrWhiteSpace(title) ? "Notes" : title.Trim())} · {author} · {at:yyyy-MM-dd HH:mm} ──\n{text.Trim()}\n";

    /// The notes with the block after them, a blank line between; the notes themselves as they were.
    public static string Append(string notes, string block) =>
        notes.Length == 0 ? block
        : notes.EndsWith("\n\n", StringComparison.Ordinal) ? notes + block
        : notes.EndsWith('\n') ? notes + "\n" + block
        : notes + "\n\n" + block;
}

/// Blocks agents added in the last moments, per recording, so a save from the app that was
/// already on its way (made from the notes before the block) does not drop one. A block counts
/// for `window`: by then the app has read it, and a save without it is the user removing it.
public sealed class AddedNotes(TimeSpan window)
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(30);

    readonly Dictionary<string, List<(string Block, DateTime At)>> added = new(StringComparer.OrdinalIgnoreCase);

    public void Added(string directory, string block, DateTime now)
    {
        if (!added.TryGetValue(directory, out var list)) added[directory] = list = [];
        list.Add((block, now));
    }

    /// The notes the app saves, with any recent block they lack added back at the end.
    public string Keep(string directory, string notes, DateTime now)
    {
        if (!added.TryGetValue(directory, out var list)) return notes;
        list.RemoveAll(b => now - b.At > window);
        foreach (var (block, _) in list)
            if (!Plain(notes).Contains(Plain(block).TrimEnd(), StringComparison.Ordinal)) notes = MeetingNotes.Append(notes, block);
        if (list.Count == 0) added.Remove(directory);
        return notes;
    }

    // the notes box may write line ends as CR LF
    static string Plain(string s) => s.Replace("\r", "", StringComparison.Ordinal);
}
