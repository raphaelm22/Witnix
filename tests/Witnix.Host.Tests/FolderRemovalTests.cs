using System.Diagnostics;

namespace Witnix.Host.Tests;

/// A recording's folder leaves the disk: what may keep it there, and that the log says why.
[Collection("HostLog")]
public sealed class FolderRemovalTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-removal-").FullName;

    public void Dispose()
    {
        foreach (var d in Directory.EnumerateDirectories(home, "*", SearchOption.AllDirectories)) File.SetAttributes(d, FileAttributes.Directory);
        Directory.Delete(home, recursive: true);
    }

    string Folder(string name)
    {
        var dir = Path.Combine(home, name);
        Directory.CreateDirectory(Path.Combine(dir, "screenshots"));
        File.WriteAllText(Path.Combine(dir, "metadata.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "screenshots", "a.png"), "x");
        return dir;
    }

    [Fact]
    public void A_folder_marked_read_only_is_removed_at_once()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "the mark only keeps a folder from being removed on Windows");
        var dir = Folder("recording_20261228_100000");
        File.SetAttributes(Path.Combine(dir, "screenshots"), FileAttributes.Directory | FileAttributes.ReadOnly);
        File.SetAttributes(dir, FileAttributes.Directory | FileAttributes.ReadOnly);

        FolderRemoval.DiscardFolder(dir);

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task A_folder_another_program_has_open_goes_once_it_lets_go_and_the_log_says_why_it_stayed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows refuses to remove a folder in use");
        var logs = Path.Combine(home, "logs");
        HostLog.Init(logs);
        var dir = Folder("recording_20261228_110000");
        // a program whose current folder is that one has it open, as a terminal does
        using var holder = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause")
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        await holder.StandardOutput.ReadAsync(new char[1], TestContext.Current.CancellationToken); // it is running

        FolderRemoval.DiscardFolder(dir);
        FolderRemoval.DiscardFolder(dir); // as a discard by the user does

        Assert.True(Directory.Exists(dir));
        Assert.Empty(Directory.EnumerateFileSystemEntries(dir));
        var said = Assert.Single(Directory.GetFiles(logs).SelectMany(File.ReadAllLines), l => l.Contains("recording_20261228_110000"));
        Assert.Contains("0x80070020", said); // ERROR_SHARING_VIOLATION
        Assert.Contains("empty", said);

        holder.StandardInput.Close();
        await holder.WaitForExitAsync(TestContext.Current.CancellationToken);
        // its console lets go a moment after it
        await FolderRemoval.RemoveLater(dir, [TimeSpan.Zero, TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)]);
        Assert.False(Directory.Exists(dir));
    }
}
