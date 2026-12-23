using System.Text.RegularExpressions;

namespace Witnix.Core.Recordings;

/// A time written in the notes: where it is in the text, and the place in the audio it says.
public readonly record struct NoteTime(string Text, int Index, double Seconds);

/// The times written in a meeting's notes (mm:ss or h:mm:ss): places in its audio.
public static partial class NoteTimes
{
    // whole tokens only: not a piece of 12:345 or of a longer chain of numbers
    [GeneratedRegex(@"(?<![\d:.])(?:(\d{1,2}):([0-5]\d)|(\d{1,3})):([0-5]\d)(?![\d:])")]
    private static partial Regex Time();

    /// The clock times the meeting was recorded in, a span for each part. One still being
    /// recorded ends at <paramref name="openEnd"/>; without it, or without metadata, none.
    public static IReadOnlyList<(DateTime From, DateTime To)> Spans(RecordingMetadata? meta, DateTime? openEnd = null)
    {
        var spans = new List<(DateTime, DateTime)>();
        foreach (var part in meta?.Parts ?? [])
            if ((part.StoppedAt ?? (part.Duration is { } length ? part.StartedAt.AddSeconds(length) : openEnd)) is { } end)
                spans.Add((part.StartedAt, end));
        return spans;
    }

    /// A position in the audio as written in the notes, in a form that <see cref="Find"/> does
    /// not take for a time of day: mm:ss, else with the hours, else in minutes alone.
    public static string Stamp(double position, IReadOnlyList<(DateTime From, DateTime To)> spans)
    {
        var t = TimeSpan.FromSeconds(Math.Floor(position));
        var (minutes, seconds) = ((int)t.TotalMinutes, t.Seconds);
        var plain = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{seconds:00}" : $"{minutes:00}:{seconds:00}";
        var hours = t.TotalHours >= 1 ? plain : "0:" + plain;
        foreach (var text in (string[])[plain, hours])
            if (Find(text, 0, spans).Count > 0) return text;
        return $"{minutes:000}:{seconds:00}";
    }

    // the written value, read as hours and minutes of the day, is within a minute of a span
    static bool IsTimeOfDay(int hour, int minute, int second, IReadOnlyList<(DateTime From, DateTime To)> spans)
    {
        if (hour > 23 || minute > 59) return false;
        var written = new TimeSpan(hour, minute, second);
        var minuteOfSlack = TimeSpan.FromMinutes(1);
        foreach (var (from, to) in spans)
        {
            var since = written - (from.TimeOfDay - minuteOfSlack);
            while (since < TimeSpan.Zero) since += TimeSpan.FromDays(1); // over midnight
            while (since >= TimeSpan.FromDays(1)) since -= TimeSpan.FromDays(1);
            if (since <= to - from + 2 * minuteOfSlack) return true;
        }
        return false;
    }

    /// In the order written, with where each is in the text; none past <paramref name="duration"/>
    /// (0: not known), nor one that says a time of day the meeting was recorded at (<paramref name="spans"/>).
    public static IReadOnlyList<NoteTime> Find(string notes, double duration, IReadOnlyList<(DateTime From, DateTime To)>? spans = null)
    {
        var found = new List<NoteTime>();
        foreach (Match m in Time().Matches(notes))
        {
            // the headings over added blocks (add_notes, a screenshot) say the time of day
            var line = notes.AsSpan(0, m.Index).LastIndexOfAny('\r', '\n') + 1;
            if (notes.AsSpan(line).TrimStart().StartsWith("──", StringComparison.Ordinal)) continue;
            var seconds = Number(m.Groups[1]) * 3600 + Number(m.Groups[2]) * 60 + Number(m.Groups[3]) * 60 + Number(m.Groups[4]);
            // h:mm:ss reads as that time of day; mm:ss as hours and minutes; 075:00 as neither
            var clock = m.Groups[1].Success ? IsTimeOfDay(Number(m.Groups[1]), Number(m.Groups[2]), Number(m.Groups[4]), spans ?? [])
                : m.Groups[3].Length <= 2 && IsTimeOfDay(Number(m.Groups[3]), Number(m.Groups[4]), 0, spans ?? []);
            if (!clock && (duration <= 0 || seconds <= duration)) found.Add(new NoteTime(m.Value, m.Index, seconds));
        }
        return found;

        static int Number(Group g) => g.Success ? int.Parse(g.ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }
}
