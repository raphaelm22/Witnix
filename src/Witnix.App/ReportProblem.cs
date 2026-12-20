namespace Witnix.App;

/// The "report a problem" link: a new GitHub issue from the AI-content template, with the
/// version filled in. Nothing from the user's meetings is sent; they write what they choose.
static class ReportProblem
{
    const string NewIssue = "https://github.com/raphaelm22/Witnix/issues/new";

    public static string Url(string? version)
    {
        var url = $"{NewIssue}?template=ai_output.yml&title={Uri.EscapeDataString("AI content: ")}";
        return string.IsNullOrWhiteSpace(version) ? url : $"{url}&version={Uri.EscapeDataString(version)}";
    }

    /// The running app's version ("1.1.0"), or null in a development build.
    public static string? CurrentVersion =>
        typeof(ReportProblem).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : null;
}
