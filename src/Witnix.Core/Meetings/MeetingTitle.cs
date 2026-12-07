namespace Witnix.Core.Meetings;

/// Meetings read from the titles of Teams' windows. New Teams ends every title with the
/// organization, the signed-in account and the app:
///   main window:    "Chat | Ana Souza | Contoso | me@contoso.com | Microsoft Teams"
///   meeting window: "Weekly sync | Contoso | me@contoso.com | Microsoft Teams"
/// The main window starts with the section open (Chat, Calendar…); a meeting window starts with
/// the meeting's subject, which may itself contain " | ". The organization is learned from the
/// main window, whose title always has it, so a subject that ends like one is not cut.
public static class MeetingTitle
{
    static readonly HashSet<string> Sections = new(StringComparer.OrdinalIgnoreCase)
    {
        "Activity", "Chat", "Calendar", "Calls", "Teams", "Teams and Channels", "Channels", "OneDrive",
        "Files", "Apps", "Copilot", "Meet", "Communities", "Assignments", "Approvals", "Shifts",
        "People", "Search", "Settings", "Notifications", "Meeting", "Meeting compact view", "Call",
        "Sharing control bar", "Microsoft Teams meeting", "Screen sharing toolbar", "Microsoft Teams",
    };

    /// The names of the meetings whose windows are open, from all of Teams' window titles.
    public static List<string> Meetings(IReadOnlyList<string> windowTitles)
    {
        var split = windowTitles.Select(Split).ToList();
        // the organization: just before the account, in a window that starts with a section
        var orgs = split.Where(p => p.Count >= 3 && Sections.Contains(p[0]))
            .Select(p => p.FindIndex(IsAccount) is var a and >= 2 ? p[a - 1] : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (var parts in split)
        {
            if (parts.Count == 0 || Sections.Contains(parts[0])) continue;
            var account = parts.FindIndex(IsAccount);
            var end = account >= 0 ? account : parts.Count;
            if (end > 1 && orgs.Contains(parts[end - 1])) end--;
            if (end == 0) continue;
            var name = Clean(string.Join(" | ", parts.Take(end)));
            if (name is not null) names.Add(name);
        }
        return names;
    }

    /// The meeting's name in one Teams window title, or null when it is not a meeting window.
    public static string? FromTeamsWindow(string title) => Meetings([title]).FirstOrDefault();

    static List<string> Split(string title) =>
        title.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.Equals("Microsoft Teams", StringComparison.OrdinalIgnoreCase)
                        && !p.StartsWith("Microsoft Teams (", StringComparison.OrdinalIgnoreCase))
            .ToList();

    static bool IsAccount(string part) => part.Contains('@') && !part.Contains(' ');

    static string? Clean(string name)
    {
        foreach (var prefix in new[] { "Meeting in ", "Meeting with " })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) name = name[prefix.Length..];
        name = name.Trim(' ', '"', '“', '”');
        return name.Length == 0 || Sections.Contains(name) ? null : name;
    }
}

/// The meeting name seen most often while recording: windows come and go (a chat popped out,
/// the share toolbar), the meeting's own window stays.
public sealed class MeetingTitleTracker
{
    readonly Dictionary<string, int> seen = new(StringComparer.Ordinal);

    public void Sample(IReadOnlyList<string> windowTitles)
    {
        foreach (var name in MeetingTitle.Meetings(windowTitles))
            seen[name] = seen.GetValueOrDefault(name) + 1;
    }

    public string? Best => seen.Count == 0 ? null : seen.MaxBy(kv => kv.Value).Key;
}
