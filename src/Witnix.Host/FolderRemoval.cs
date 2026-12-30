
namespace Witnix.Host;

/// A recording's folder leaving the disk, at once or later when something still holds it.
/// Lock: removing protects the folders still to be removed, and their removal against a new
/// capture taking the folder. Under it only RecordingStore's lock is taken (a discarded part's
/// metadata).
static class FolderRemoval
{
    /// What still has a file open (the player, a scanner) often lets go a moment later.
    internal static T Retrying<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 9)
            {
                Thread.Sleep(200);
            }
        }
    }

    internal static bool EnsureNotHeld(IEnumerable<string> files)
    {
        foreach (var file in files)
            new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
        return true;
    }

    /// Deletes a recording's folder. Its files go first, one by one (a read-only mark is cleared),
    /// and what still has one open (the player, a scanner) a moment later. The folder itself can
    /// be refused after its files are gone, when another program has it open: it is then empty, so
    /// no longer a recording, and is removed again later. The log says what refused it.
    internal static void DeleteFolder(string dir)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                DeleteFiles(dir);
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 9)
            {
                Thread.Sleep(200);
            }
        }
        if (TryRemove(dir) is not { } refused) return;
        lock (removing)
            if (removing.Contains(dir)) return; // discarded twice: it is already waited for
        HostLog.Write($"{Path.GetFileName(dir)}: the folder could not be removed, trying again later: {Why(dir, refused)}");
        RemoveLater(dir);
    }

    // the folders still to be removed: one taken again by a new part is not, whatever was planned
    static readonly HashSet<string> removing = new(StringComparer.OrdinalIgnoreCase);

    static void RemoveLater(string dir) =>
        _ = RemoveLater(dir, [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)]);

    internal static Task RemoveLater(string dir, TimeSpan[] waits)
    {
        lock (removing) removing.Add(dir);
        return Task.Run(async () =>
        {
            Exception? refused = null;
            foreach (var wait in waits)
            {
                await Task.Delay(wait);
                lock (removing)
                {
                    if (!removing.Contains(dir)) return;
                    refused = TryRemove(dir);
                    if (refused is not null) continue;
                    removing.Remove(dir);
                }
                HostLog.Write($"{Path.GetFileName(dir)}: folder removed");
                return;
            }
            lock (removing) removing.Remove(dir);
            HostLog.Write($"{Path.GetFileName(dir)}: the folder could not be removed; delete it by hand" + (refused is null ? "" : ": " + Why(dir, refused)));
        });
    }

    /// The folder, empty, for a new capture. A discarded part's has the same name: what is left
    /// of it goes now (throws while something holds it), and is not removed later.
    internal static void TakeFolder(string dir)
    {
        lock (removing)
        {
            if (Directory.Exists(dir)) RemoveFolder(dir);
            removing.Remove(dir);
            Directory.CreateDirectory(dir);
        }
    }

    /// A discarded recording's folder: it never fails the discard. What stays (a file something
    /// still holds) is removed later; without its metadata it is already off the list.
    internal static void DiscardFolder(string dir)
    {
        try
        {
            DeleteFolder(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"discarded {Path.GetFileName(dir)}, but part of it is held ({e.Message}): removing it later");
            RemoveLater(dir);
        }
    }

    /// Left in a discarded continued part's folder until everything else in it is gone.
    internal const string DiscardedMark = "discarded";

    static void DeleteFiles(string dir)
    {
        if (!Directory.Exists(dir)) return;
        // the metadata first: whatever happens next, the folder is no longer a recording
        RecordingStore.Delete(dir);
        var mark = Path.Combine(dir, DiscardedMark);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(file, mark, StringComparison.OrdinalIgnoreCase)) continue;
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        File.Delete(mark);
    }

    /// Windows refuses to remove a folder marked read-only, and that never passes with time. It is
    /// a mark programs put on folders (a sync client, the Explorer on one with its own icon).
    static void RemoveFolder(string dir)
    {
        var folder = new DirectoryInfo(dir);
        foreach (var d in folder.GetDirectories("*", SearchOption.AllDirectories).Prepend(folder))
            if (d.Attributes.HasFlag(FileAttributes.ReadOnly)) d.Attributes &= ~FileAttributes.ReadOnly;
        folder.Delete(recursive: true);
    }

    /// What the log says of a folder that stays: the error, its marks and what is left in it.
    static string Why(string dir, Exception refused)
    {
        var text = $"{refused.GetType().Name} 0x{refused.HResult:X8}: {refused.Message}";
        try
        {
            var left = Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Take(5).Select(f => Path.GetRelativePath(dir, f)).ToList();
            text += $" [{File.GetAttributes(dir)}; {(left.Count == 0 ? "empty" : "left in it: " + string.Join(", ", left))}]";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            text += $" [and it cannot be read: {e.Message}]";
        }
        return text;
    }

    /// Removes the folder (and any empty ones in it): null once it is gone, else what refused it.
    static Exception? TryRemove(string dir)
    {
        try
        {
            // a recursive delete could take the mark and then fail on a held track
            if (File.Exists(Path.Combine(dir, DiscardedMark))) DeleteFiles(dir);
            if (Directory.Exists(dir)) RemoveFolder(dir);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e;
        }
    }
}
