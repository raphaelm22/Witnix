using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// An empty folder made from the sidebar: folders.json only.
public sealed class CreateFolderTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-newfolder-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;

    public CreateFolderTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit);
        core.SaveSettings(new AppSettings { Output = { Directory = Root } });
    }

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    string Root => Path.Combine(home, "recordings");
    string ListFile => Path.Combine(Root, FolderList.FileName);
    IEnumerable<string> Listed() => FolderList.TryRead(Root)!.Select(f => f.ToString());

    [Fact]
    public void The_folder_is_listed_even_before_there_is_a_recordings_folder()
    {
        Assert.False(Directory.Exists(Root));

        Assert.Equal("Clientes/Acme", core.CreateFolder(" Clientes / Acme "));

        Assert.Equal(["Clientes/Acme"], Listed());
        Assert.Equal([ListFile], Directory.GetFileSystemEntries(Root));
    }

    [Fact]
    public void One_that_exists_keeps_its_spelling_and_is_not_listed_twice()
    {
        core.CreateFolder("Clientes/Acme");

        Assert.Equal("Clientes/Acme", core.CreateFolder("clientes/acme"));
        Assert.Equal("Clientes/Acme/Sprints", core.CreateFolder("CLIENTES/acme/Sprints"));

        Assert.Equal(["Clientes/Acme", "Clientes/Acme/Sprints"], Listed());
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\\b")]
    [InlineData("a/b/c/d")]
    [InlineData("a//b")]
    public void A_name_that_breaks_a_rule_is_refused(string typed)
    {
        Assert.Throws<ArgumentException>(() => core.CreateFolder(typed));
        Assert.False(File.Exists(ListFile));
    }

    [Fact]
    public void A_held_list_is_not_written_over()
    {
        core.CreateFolder("Antiga");
        var before = File.ReadAllText(ListFile);
        using (new FileStream(ListFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => core.CreateFolder("Nova"));

        Assert.Equal(before, File.ReadAllText(ListFile));
    }

    [Fact]
    public void A_list_that_cannot_be_understood_is_set_aside()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(ListFile, "not json");

        core.CreateFolder("Nova");

        Assert.Equal(["Nova"], Listed());
        Assert.Contains(Directory.GetFiles(Root), f => f != ListFile && File.ReadAllText(f) == "not json");
    }
}
