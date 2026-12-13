using System.Text.RegularExpressions;

namespace Witnix.Core.Recordings;

/// The times written in a meeting's notes (mm:ss or h:mm:ss): places in its audio.
public static partial class NoteTimes
{
    // whole tokens only: not a piece of 12:345 or of a longer chain of numbers
    [GeneratedRegex(@"(?<![\d:.])(?:(\d{1,2}):([0-5]\d)|(\d{1,3})):([0-5]\d)(?![\d:])")]
    private static partial Regex Time();

    /// Each once, in the order written; none past <paramref name="duration"/> (0: not known).
    public static IReadOnlyList<(string Text, double Seconds)> Find(string notes, double duration)
    {
        var found = new List<(string, double)>();
        var seen = new HashSet<double>();
        foreach (var line in notes.AsSpan().EnumerateLines())
        {
            // the headings over added blocks (add_notes, a screenshot) say the time of day
            if (line.TrimStart().StartsWith("──", StringComparison.Ordinal)) continue;
            foreach (Match m in Time().Matches(line.ToString()))
            {
                var seconds = Number(m.Groups[1]) * 3600 + Number(m.Groups[2]) * 60 + Number(m.Groups[3]) * 60 + Number(m.Groups[4]);
                if ((duration <= 0 || seconds <= duration) && seen.Add(seconds)) found.Add((m.Value, seconds));
            }
        }
        return found;

        static int Number(Group g) => g.Success ? int.Parse(g.ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 0;
    }
}
