using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Witnix.Core.IO;

namespace Witnix.Core.Integrations;

public enum McpClientStatus
{
    /// The tool does not seem to be installed.
    NotFound,
    Available,
    Installed,
    /// Registered, but pointing at another Witnix.Mcp.exe (a moved or older install).
    Outdated,
}

/// An AI tool that can run MCP servers, and how Witnix is registered in its config file.
/// Each keeps its servers in its own file and shape; everything else in the file is kept.
public abstract class McpClient(string id, string name)
{
    public const string ServerName = "witnix";

    public string Id { get; } = id;
    public string Name { get; } = name;

    /// The file Witnix is written to.
    public abstract string ConfigPath { get; }

    protected abstract bool Detected { get; }

    /// The command registered for Witnix, or null when it is not registered.
    public abstract string? RegisteredCommand();

    public abstract void Install(string serverExe);

    public abstract void Uninstall();

    public McpClientStatus Status(string serverExe)
    {
        var registered = RegisteredCommand();
        if (registered is not null)
            return string.Equals(Path.GetFullPath(registered), Path.GetFullPath(serverExe), StringComparison.OrdinalIgnoreCase)
                ? McpClientStatus.Installed
                : McpClientStatus.Outdated;
        return Detected ? McpClientStatus.Available : McpClientStatus.NotFound;
    }

    /// The tools the app knows. home: the user's folder; appData: %APPDATA% (both for tests).
    public static IReadOnlyList<McpClient> All(string home, string appData) =>
    [
        new JsonMcpClient("claude-code", "Claude Code", Path.Combine(home, ".claude"), Path.Combine(home, ".claude.json"), "mcpServers", withType: true),
        new JsonMcpClient("claude-desktop", "Claude Desktop", Path.Combine(appData, "Claude"), Path.Combine(appData, "Claude", "claude_desktop_config.json"), "mcpServers", withType: false),
        new JsonMcpClient("vscode", "VS Code (Copilot)", Path.Combine(appData, "Code", "User"), Path.Combine(appData, "Code", "User", "mcp.json"), "servers", withType: true),
        new JsonMcpClient("cursor", "Cursor", Path.Combine(home, ".cursor"), Path.Combine(home, ".cursor", "mcp.json"), "mcpServers", withType: false),
        new JsonMcpClient("windsurf", "Windsurf", Path.Combine(home, ".codeium", "windsurf"), Path.Combine(home, ".codeium", "windsurf", "mcp_config.json"), "mcpServers", withType: false),
        new CodexMcpClient(Path.Combine(home, ".codex")),
        new JsonMcpClient("gemini", "Gemini CLI", Path.Combine(home, ".gemini"), Path.Combine(home, ".gemini", "settings.json"), "mcpServers", withType: false),
    ];

    public static IReadOnlyList<McpClient> ForCurrentUser() =>
        All(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

    /// The usual "mcpServers" snippet, for any other tool.
    public static string GenericConfig(string serverExe) => new JsonObject
    {
        ["mcpServers"] = new JsonObject { [ServerName] = new JsonObject { ["command"] = serverExe, ["args"] = new JsonArray() } },
    }.ToJsonString(Indented);

    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// A copy of the file as it was before Witnix first touched it.
    protected static void BackupOnce(string path)
    {
        var backup = path + ".witnix.bak";
        if (File.Exists(path) && !File.Exists(backup)) File.Copy(path, backup);
    }
}

/// A JSON file with the servers under one key: {"mcpServers": {"witnix": {"command": ...}}}.
sealed class JsonMcpClient(string id, string name, string detectDir, string file, string serversKey, bool withType) : McpClient(id, name)
{
    // VS Code's file may have comments and trailing commas (they are not kept on write)
    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public override string ConfigPath => file;

    protected override bool Detected => Directory.Exists(detectDir) || File.Exists(file);

    JsonObject? Read()
    {
        if (!File.Exists(file)) return null;
        var text = File.ReadAllText(file);
        if (text.Trim().Length == 0) return null;
        try
        {
            return JsonNode.Parse(text, documentOptions: Lenient) as JsonObject
                ?? throw new InvalidOperationException($"{file} is not a JSON object");
        }
        catch (JsonException e)
        {
            // never overwrite a file we cannot read
            throw new InvalidOperationException($"{file} is not valid JSON: {e.Message}", e);
        }
    }

    public override string? RegisteredCommand() =>
        Read()?[serversKey]?[ServerName]?["command"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public override void Install(string serverExe)
    {
        var root = Read() ?? new JsonObject();
        if (root[serversKey] is not JsonObject servers) root[serversKey] = servers = new JsonObject();
        var entry = new JsonObject();
        if (withType) entry["type"] = "stdio";
        entry["command"] = serverExe;
        entry["args"] = new JsonArray();
        servers[ServerName] = entry;
        Write(root);
    }

    public override void Uninstall()
    {
        if (Read() is not { } root || root[serversKey] is not JsonObject servers || !servers.Remove(ServerName)) return;
        Write(root);
    }

    void Write(JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        BackupOnce(file);
        AtomicFile.WriteAllText(file, root.ToJsonString(Indented));
    }
}

/// Codex keeps its servers in TOML: a [mcp_servers.witnix] table in ~/.codex/config.toml.
/// Only that table is written; the rest of the file stays byte for byte.
sealed partial class CodexMcpClient(string dir) : McpClient("codex", "Codex")
{
    const string Header = "[mcp_servers." + ServerName + "]";

    public override string ConfigPath => Path.Combine(dir, "config.toml");

    protected override bool Detected => Directory.Exists(dir);

    string Text => File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "";

    /// The lines of the file, and where our table starts and ends (-1 when absent).
    static (List<string> Lines, int Start, int End) Find(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var start = lines.FindIndex(l => l.Trim() == Header);
        if (start < 0) return (lines, -1, -1);
        var end = start + 1;
        while (end < lines.Count && !lines[end].TrimStart().StartsWith('[')) end++;
        return (lines, start, end);
    }

    public override string? RegisteredCommand()
    {
        var (lines, start, end) = Find(Text);
        if (start < 0) return null;
        foreach (var line in lines[(start + 1)..end])
            if (CommandLine().Match(line) is { Success: true } m)
                return m.Groups["q"].Value == "'" ? m.Groups["v"].Value : m.Groups["v"].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
        return "";
    }

    public override void Install(string serverExe)
    {
        var (lines, start, end) = Find(Text);
        if (start >= 0) lines.RemoveRange(start, end - start);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count > 0) lines.Add("");
        lines.Add(Header);
        lines.Add($"command = \"{serverExe.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"");
        lines.Add("args = []");
        Write(lines);
    }

    public override void Uninstall()
    {
        var (lines, start, end) = Find(Text);
        if (start < 0) return;
        lines.RemoveRange(start, end - start);
        Write(lines);
    }

    void Write(List<string> lines)
    {
        Directory.CreateDirectory(dir);
        BackupOnce(ConfigPath);
        var text = string.Join("\n", lines).TrimEnd('\n') + "\n";
        AtomicFile.WriteAllText(ConfigPath, text);
    }

    [GeneratedRegex("""^\s*command\s*=\s*(?<q>["'])(?<v>(?:\\.|[^\\])*?)\k<q>""")]
    private static partial Regex CommandLine();
}
