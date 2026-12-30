using System.Text.Json.Nodes;
using Witnix.Core.Integrations;

namespace Witnix.Core.Tests;

public class McpClientsTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("home_").FullName;
    readonly string appData;
    const string Exe = @"C:\Users\x\AppData\Local\Witnix\current\Witnix.Mcp.exe";

    public McpClientsTests()
    {
        appData = Path.Combine(home, "AppData", "Roaming");
        Directory.CreateDirectory(appData);
    }

    public void Dispose() => Directory.Delete(home, recursive: true);

    McpClient Client(string id) => McpClient.All(home, appData).Single(c => c.Id == id);

    [Fact]
    public void A_tool_not_installed_is_not_found_until_its_folder_exists()
    {
        var cursor = Client("cursor");
        Assert.Equal(McpClientStatus.NotFound, cursor.Status(Exe));
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        Assert.Equal(McpClientStatus.Available, cursor.Status(Exe));
    }

    [Fact]
    public void Install_keeps_everything_else_in_the_file_and_backs_it_up_once()
    {
        var claude = Client("claude-code");
        File.WriteAllText(claude.ConfigPath, """{"numStartups": 7, "mcpServers": {"other": {"command": "x"}}}""");

        claude.Install(Exe);

        var root = JsonNode.Parse(File.ReadAllText(claude.ConfigPath))!;
        Assert.Equal(7, (int)root["numStartups"]!);
        Assert.Equal("x", (string)root["mcpServers"]!["other"]!["command"]!);
        Assert.Equal(Exe, (string)root["mcpServers"]!["witnix"]!["command"]!);
        Assert.Equal("stdio", (string)root["mcpServers"]!["witnix"]!["type"]!);
        Assert.Equal(McpClientStatus.Installed, claude.Status(Exe));
        Assert.Contains("numStartups", File.ReadAllText(claude.ConfigPath + ".witnix.bak"));

        claude.Uninstall();
        root = JsonNode.Parse(File.ReadAllText(claude.ConfigPath))!;
        Assert.Null(root["mcpServers"]!["witnix"]);
        Assert.NotNull(root["mcpServers"]!["other"]);
    }

    [Fact]
    public void Vs_code_uses_servers_and_reads_comments()
    {
        var vscode = Client("vscode");
        Directory.CreateDirectory(Path.GetDirectoryName(vscode.ConfigPath)!);
        File.WriteAllText(vscode.ConfigPath, "{\n  // mine\n  \"servers\": {},\n}");
        vscode.Install(Exe);
        Assert.Equal(Exe, (string)JsonNode.Parse(File.ReadAllText(vscode.ConfigPath))!["servers"]!["witnix"]!["command"]!);
    }

    [Fact]
    public void Another_exe_registered_is_outdated()
    {
        var gemini = Client("gemini");
        gemini.Install(@"D:\old\Witnix.Mcp.exe");
        Assert.Equal(McpClientStatus.Outdated, gemini.Status(Exe));
    }

    [Fact]
    public void A_file_that_is_not_json_is_left_alone()
    {
        var desktop = Client("claude-desktop");
        Directory.CreateDirectory(Path.GetDirectoryName(desktop.ConfigPath)!);
        File.WriteAllText(desktop.ConfigPath, "{ broken");
        Assert.Throws<InvalidOperationException>(() => desktop.Install(Exe));
        Assert.Equal("{ broken", File.ReadAllText(desktop.ConfigPath));
    }

    string PrivateAppData => Path.Combine(home, "AppData", "Local", "Packages", "Witnix_x", "LocalCache", "Roaming");

    McpClient Packaged(string id) => McpClient.All(home, appData, PrivateAppData).Single(c => c.Id == id);

    [Theory]
    [InlineData("claude-desktop")]
    [InlineData("vscode")]
    public void From_the_store_package_files_under_appdata_are_written_in_place(string id)
    {
        var tool = Packaged(id);
        var dir = Path.GetDirectoryName(tool.ConfigPath)!;
        Directory.CreateDirectory(dir);
        var before = "{\"theme\": \"" + new string('x', 500) + "\"}";
        File.WriteAllText(tool.ConfigPath, before);
        // held without sharing deletion: a rename over it would fail
        using (new FileStream(tool.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            tool.Install(Exe);

        Assert.Equal(McpClientStatus.Installed, tool.Status(Exe));
        Assert.Equal(tool.ConfigPath, Assert.Single(Directory.GetFiles(dir)));
        Assert.Equal(before, File.ReadAllText(Path.Combine(home, ".witnix", "backup", $"{id}-{Path.GetFileName(tool.ConfigPath)}")));

        // shorter than what was there: nothing of the old text is left at the end
        File.WriteAllText(tool.ConfigPath, File.ReadAllText(tool.ConfigPath) + new string(' ', 500));
        tool.Uninstall();
        Assert.EndsWith("}", File.ReadAllText(tool.ConfigPath));
        Assert.Equal(McpClientStatus.Available, tool.Status(Exe));
    }

    [Theory]
    [InlineData("claude-desktop")]
    [InlineData("vscode")]
    public void From_the_store_package_a_missing_file_under_appdata_is_created(string id)
    {
        var tool = Packaged(id);
        Directory.CreateDirectory(Path.GetDirectoryName(tool.ConfigPath)!);
        tool.Install(Exe);
        Assert.Equal(McpClientStatus.Installed, tool.Status(Exe));
    }

    [Theory]
    [InlineData("claude-desktop")]
    [InlineData("vscode")]
    public void A_file_windows_kept_private_to_the_store_package_is_not_an_install(string id)
    {
        var tool = Packaged(id);
        Directory.CreateDirectory(Path.GetDirectoryName(tool.ConfigPath)!);
        // what Windows does when it keeps the new file to the package
        var hidden = Path.Combine(PrivateAppData, Path.GetRelativePath(appData, tool.ConfigPath));
        Directory.CreateDirectory(Path.GetDirectoryName(hidden)!);
        File.WriteAllText(hidden, "{}");

        Assert.Throws<McpConfigMissingException>(() => tool.Install(Exe));
        Assert.False(File.Exists(hidden));
    }

    [Fact]
    public void From_the_store_package_files_in_the_users_folder_are_still_created()
    {
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        Packaged("cursor").Install(Exe);
        Assert.Equal(McpClientStatus.Installed, Client("cursor").Status(Exe));
    }

    [Fact]
    public void Codex_gets_its_own_toml_table_and_the_rest_stays()
    {
        var codex = Client("codex");
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        const string Before = "model = \"gpt-5\"\n\n[mcp_servers.other]\ncommand = \"x\"\n";
        File.WriteAllText(codex.ConfigPath, Before);

        codex.Install(Exe);
        var text = File.ReadAllText(codex.ConfigPath);
        Assert.StartsWith(Before, text);
        Assert.Contains("[mcp_servers.witnix]\ncommand = \"C:\\\\Users\\\\x", text);
        Assert.Equal(McpClientStatus.Installed, codex.Status(Exe));

        codex.Install(Exe); // again: replaced, not duplicated
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(codex.ConfigPath), @"\[mcp_servers\.witnix\]"));

        codex.Uninstall();
        Assert.Equal(Before, File.ReadAllText(codex.ConfigPath));
    }

    [Fact]
    public void Generic_config_is_the_usual_snippet()
    {
        var node = JsonNode.Parse(McpClient.GenericConfig(Exe))!;
        Assert.Equal(Exe, (string)node["mcpServers"]!["witnix"]!["command"]!);
    }
}
