namespace Witnix.Core.Meetings;

/// One app's microphone use, as Windows records it in its privacy store.
/// LastUsedTimeStop == 0 with a start means "using the microphone now".
public readonly record struct MicUsage(string KeyName, bool Packaged, long LastUsedStart, long LastUsedStop);

/// Which meeting apps hold the microphone. A conferencing app holds it for the whole call,
/// muted or not, and releases it on leaving; that is a better end-of-meeting signal than audio
/// (loopback stops delivering packets when the call ends, and Teams keeps its audio sessions
/// open afterwards). Port of the Python app's app/recording/meeting_end.py.
public static class MeetingApps
{
    // Store (MSIX) apps, by package family name prefix
    static readonly (string Prefix, string Name)[] Packaged =
    [
        ("MSTeams_", "Microsoft Teams"), ("MicrosoftTeams_", "Microsoft Teams"),
        ("Microsoft.SkypeApp_", "Skype"), ("Zoom.Zoom_", "Zoom"),
    ];

    // macOS apps, by bundle id; not prefixes, as "com.google.Chrome" is one of other Chromes
    static readonly Dictionary<string, string> Bundles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.microsoft.teams2"] = "Microsoft Teams", ["com.microsoft.teams"] = "Microsoft Teams",
        ["us.zoom.xos"] = "Zoom",
        ["Cisco-Systems.Spark"] = "Webex", ["com.webex.meetingmanager"] = "Webex", ["com.cisco.webexmeetingsapp"] = "Webex",
        ["com.tinyspeck.slackmacgap"] = "Slack",
        ["com.google.Chrome"] = "Google Chrome", ["com.microsoft.edgemac"] = "Microsoft Edge", ["org.mozilla.firefox"] = "Firefox",
        ["com.brave.Browser"] = "Brave", ["com.apple.Safari"] = "Safari",
    };

    // desktop apps, by executable; browsers count (Meet, Teams and Zoom on the web)
    static readonly Dictionary<string, string> Desktop = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ms-teams.exe"] = "Microsoft Teams", ["teams.exe"] = "Microsoft Teams",
        ["zoom.exe"] = "Zoom", ["cpthost.exe"] = "Zoom",
        ["webex.exe"] = "Webex", ["ciscocollabhost.exe"] = "Webex",
        ["slack.exe"] = "Slack",
        ["chrome.exe"] = "Google Chrome", ["msedge.exe"] = "Microsoft Edge", ["firefox.exe"] = "Firefox", ["brave.exe"] = "Brave",
    };

    /// The meeting app behind a privacy-store key (or a macOS bundle id), or null. Desktop keys are exe paths with '#'
    /// for '\'. This app itself also holds the microphone while recording, and is not listed.
    public static string? Name(string keyName, bool packaged)
    {
        if (packaged && Bundles.TryGetValue(keyName, out var mac)) return mac;
        if (packaged) return Packaged.FirstOrDefault(p => keyName.StartsWith(p.Prefix, StringComparison.Ordinal)).Name;
        var exe = keyName.Replace('#', '\\');
        exe = exe[(exe.LastIndexOf('\\') + 1)..];
        return Desktop.GetValueOrDefault(exe);
    }

    public static HashSet<string> UsingMicrophone(IEnumerable<MicUsage> entries) =>
        entries.Where(e => e.LastUsedStart != 0 && e.LastUsedStop == 0)
            .Select(e => Name(e.KeyName, e.Packaged))
            .OfType<string>()
            .ToHashSet();
}

/// Decides when to ask "did the meeting end?" during one recording. Arms when a meeting app is
/// seen on the microphone (so a recording started before joining works, and an app that was
/// never in a call cannot end one). Fires once when every armed app has been off the
/// microphone for the grace period (Teams drops and retakes it when the device changes), then
/// disarms until an app takes the microphone again. No data never means a stop.
public sealed class MeetingEndWatcher(TimeSpan grace)
{
    public static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(20);

    /// Can change mid-recording (the setting); an app already off the microphone keeps its time.
    public TimeSpan Grace { get; set; } = grace;

    readonly HashSet<string> armed = [];
    DateTime? releasedAt;

    public bool Armed => armed.Count > 0;

    /// Feeds the apps on the microphone now; returns the apps that ended the meeting, or null.
    public IReadOnlyList<string>? Update(IReadOnlySet<string> appsUsingMic, DateTime now)
    {
        if (appsUsingMic.Count > 0)
        {
            armed.UnionWith(appsUsingMic);
            releasedAt = null;
            return null;
        }
        if (armed.Count == 0) return null;
        releasedAt ??= now;
        if (now - releasedAt < Grace) return null;
        var ended = armed.Order(StringComparer.Ordinal).ToList();
        armed.Clear();
        releasedAt = null;
        return ended;
    }
}
