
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
    /// and what still has one open (the player, a scanner) a moment later. A folder inside a
    /// synced one (OneDrive) can be refused for a while after its files are gone, as the sync
    /// client holds it: it is then empty, so no longer a recording, and is removed again later.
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
        if (TryRemove(dir)) return;
        HostLog.Write($"{Path.GetFileName(dir)} is empty but the folder is held (a sync client?): removing it later");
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
            foreach (var wait in waits)
            {
                await Task.Delay(wait);
                lock (removing)
                {
                    if (!removing.Contains(dir)) return;
                    if (!TryRemove(dir)) continue;
                    removing.Remove(dir);
                }
                HostLog.Write($"{Path.GetFileName(dir)}: folder removed");
                return;
            }
            lock (removing) removing.Remove(dir);
            HostLog.Write($"{Path.GetFileName(dir)}: the empty folder could not be removed; delete it by hand");
        });
    }

    /// The folder, empty, for a new capture. A discarded part's has the same name: what is left
    /// of it goes now (throws while something holds it), and is not removed later.
    internal static void TakeFolder(string dir)
    {
        lock (removing)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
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

    /// Removes the folder (and any empty ones in it); false if it is refused.
    static bool TryRemove(string dir)
    {
        try
        {
            // a recursive delete could take the mark and then fail on a held track
            if (File.Exists(Path.Combine(dir, DiscardedMark))) DeleteFiles(dir);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
