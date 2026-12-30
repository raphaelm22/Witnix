namespace Witnix.Core.Ai;

/// An AI tool with a command line. Its arguments must leave it with no tools and no MCP
/// servers: it reads other people's speech, which must not be able to cause any action. A tool
/// whose documentation does not guarantee that is not listed (Codex CLI and Gemini CLI are not).
public sealed record AiTool(string Id, string Name, string Command, IReadOnlyList<string> Arguments);

public sealed record InstalledAiTool(AiTool Tool, string Path);

public static class AiTools
{
    public static IReadOnlyList<AiTool> All { get; } =
    [
        // --safe-mode (and not --bare, which needs an API key) keeps the user's sign-in while
        // leaving out their hooks, plugins, CLAUDE.md and MCP servers
        new("claude-code", "Claude Code", "claude",
        [
            "-p", "--safe-mode", "--tools", "", "--disallowedTools", "*", "mcp__*", "--strict-mcp-config", "--setting-sources", "",
            "--permission-prompts", "none", "--no-session-persistence", "--disable-slash-commands", "--output-format", "text",
        ]),
    ];

    /// The tools whose executable is in one of the folders: a config folder left behind does not count.
    public static IReadOnlyList<InstalledAiTool> Installed(IReadOnlyList<string> directories)
    {
        string[] extensions = OperatingSystem.IsWindows() ? [".exe", ".cmd"] : [""];
        var found = new List<InstalledAiTool>();
        foreach (var tool in All)
        {
            var path = directories.Where(d => d.Length > 0)
                .SelectMany(d => extensions.Select(x => System.IO.Path.Combine(d, tool.Command + x)))
                .FirstOrDefault(File.Exists);
            if (path is not null) found.Add(new(tool, path));
        }
        return found;
    }

    /// PATH, then where the installers put them: an app started by the system can have a short PATH.
    public static IReadOnlyList<string> SearchDirectories(string? pathVariable, string home, string appData) =>
    [
        .. (pathVariable ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        System.IO.Path.Combine(home, ".local", "bin"),
        System.IO.Path.Combine(appData, "npm"),
        .. OperatingSystem.IsWindows() ? [] : new[] { "/opt/homebrew/bin", "/usr/local/bin" },
    ];

    public static IReadOnlyList<string> CurrentSearchDirectories() => SearchDirectories(Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
}
