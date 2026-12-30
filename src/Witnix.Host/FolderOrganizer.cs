using System.Text.Json.Nodes;
using Witnix.Contracts;
using Witnix.Core.IO;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// Creating, renaming, moving and removing folders. Only the "folder" key of metadata.json and
/// folders.json change; no recording is deleted and no file of one is touched otherwise.
/// Lock: none of its own. folders.json and metadata.json are changed under RecordingStore's lock.
sealed class FolderOrganizer(Func<AppSettings> settings, Action<string> announce)
{
    AppSettings Settings => settings();

    public FolderChange MoveToFolder(IReadOnlyList<string> dirs, string? folder)
    {
        var root = Settings.Output.Directory;
        FolderPath? target = null;
        var added = false;
        if (folder is not null)
        {
            target = FolderPath.TryCreate(folder) ?? throw new ArgumentException("Not a folder name.", nameof(folder));
            target = target.Resolve(FolderList.TryRead(root) ?? []);
            // listed before any recording says it is there; the move happens even when it cannot be
            added = TryFolderList("add", () => RecordingStore.AddFolder(root, target));
        }

        var moved = new List<FolderMove>();
        var failed = 0;
        foreach (var dir in dirs)
        {
            string? previous = null;
            var changed = false;
            if (!TryMove(dir, m =>
            {
                previous = m.StoredFolder;
                changed = !Equals(m.Folder, target);
                if (changed) m.Folder = target;
            })) failed++;
            else if (changed)
            {
                moved.Add(new FolderMove(dir, previous));
                announce(dir);
            }
        }

        if (added && failed == dirs.Count)
        {
            TryFolderList("remove", () => { RecordingStore.RemoveFolders(root, [target!]); return true; });
            added = false;
        }
        return new FolderChange(target?.ToString(), moved, added ? [target!.ToString()] : [], failed);
    }

    /// An empty folder, in folders.json alone. One that is there already is returned as spelled.
    public string CreateFolder(string folder)
    {
        var target = FolderPath.TryCreate(folder) ?? throw new ArgumentException("Not a folder name.", nameof(folder));
        var root = Settings.Output.Directory;
        Directory.CreateDirectory(root);
        target = target.Resolve(FolderList.TryRead(root) ?? []);
        RecordingStore.AddFolder(root, target);
        // nothing to add is also "false": what counts is that it is listed now
        if (FolderList.TryRead(root)?.Contains(target) != true) throw new IOException($"{FolderList.FileName} could not be written.");
        return target.ToString();
    }

    public int UndoMove(FolderChange change)
    {
        var target = FolderPath.Parse(change.Folder);
        var failed = 0;
        foreach (var (dir, previous) in change.Moved)
        {
            var restored = false;
            // only what is still where the move put it: a later move is not taken back
            if (!TryMove(dir, m =>
            {
                restored = Equals(m.Folder, target);
                if (restored) m.StoredFolder = previous;
            })) failed++;
            else if (restored) announce(dir);
        }
        var added = change.AddedFolders.Select(FolderPath.Parse).OfType<FolderPath>().ToList();
        if (failed == 0 && added.Count > 0)
            TryFolderList("remove", () => { RecordingStore.RemoveFolders(Settings.Output.Directory, added); return true; });
        return failed;
    }

    /// False when the recording is gone or its metadata cannot be read or written.
    static bool TryMove(string dir, Action<RecordingMetadata> change)
    {
        try
        {
            return RecordingStore.Update(new RecordingFolder(dir), change) is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"could not move {Path.GetFileName(dir)}: {e.Message}");
            return false;
        }
    }

    static bool TryFolderList(string what, Func<bool> write)
    {
        try
        {
            return write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"could not {what} a folder in {FolderList.FileName}: {e.Message}");
            return false;
        }
    }

    public FolderTreeChange RelocateFolder(string folder, string destination, bool merge)
    {
        var source = FolderPath.Parse(folder) ?? throw new ArgumentException("Not a folder name.", nameof(folder));
        var target = FolderPath.TryCreate(destination) ?? throw new ArgumentException("Not a folder name.", nameof(destination));
        return Reshape(source, target, merge);
    }

    public FolderTreeChange RemoveFolder(string folder)
    {
        var source = FolderPath.Parse(folder) ?? throw new ArgumentException("Not a folder name.", nameof(folder));
        return Reshape(source, target: null, merge: true, remove: true);
    }

    /// The new paths are listed before any recording says it is in one, and the old ones leave
    /// the list only when every recording did: stopping halfway, running it again completes it.
    FolderTreeChange Reshape(FolderPath source, FolderPath? target, bool merge, bool remove = false)
    {
        var root = Settings.Output.Directory;
        var change = RecordingStore.Exclusive(() =>
        {
            if (!Directory.Exists(root)) return Refused(FolderOutcome.Done);
            var file = JsonFile.Read(Path.Combine(root, FolderList.FileName)); // throws while held
            var entries = file is null ? null : FolderList.Entries(file);
            var listed = entries is null ? [] : FolderList.Folders(entries);

            var recordings = new List<(string Directory, FolderPath? Folder)>();
            var unreadable = new List<string>();
            foreach (var dir in Directory.GetDirectories(Path.GetFullPath(root), RecordingFolder.Prefix + "*"))
            {
                try
                {
                    if (new RecordingFolder(dir).LoadMetadata() is { } metadata) recordings.Add((dir, metadata.Folder));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    HostLog.Write($"{Path.GetFileName(dir)} could not be read: {e.Message}");
                    unreadable.Add(dir);
                }
            }
            if (unreadable.Count > 0) return Refused(FolderOutcome.Unreadable) with { Unreadable = unreadable };

            var all = FolderPath.Union(listed, recordings.Select(r => r.Folder).OfType<FolderPath>());
            var old = all.Where(f => f.IsIn(source)).ToList();
            if (old.Count == 0) return Refused(FolderOutcome.Done); // done already

            var others = all.Where(f => !f.IsIn(source)).ToList();
            var parent = source.Parent is { } above ? above.Resolve(all) : null;
            if (remove) target = parent;
            else
            {
                if (!target!.Equals(source))
                {
                    if (target.IsIn(source)) return Refused(FolderOutcome.IntoItself);
                    if (others.Contains(target) && !merge && !Pending(file, source, target)) return Refused(FolderOutcome.Exists);
                }
                // the levels above as they are spelled; the name itself as typed, unless merging
                var names = target.Parent is { } over ? over.Resolve(others) + "/" + target.Name : target.Name;
                target = others.FirstOrDefault(target.Equals) ?? FolderPath.Parse(names)!;
            }

            var map = new Dictionary<FolderPath, FolderPath?>();
            foreach (var path in old)
            {
                var (to, tooDeep) = path.Rebase(source, target);
                if (tooDeep) return Refused(FolderOutcome.TooDeep);
                map[path] = to?.Resolve(others);
            }

            // the parent stays, even when nothing else is in it any more
            var made = map.Values.OfType<FolderPath>().Concat(parent is null ? [] : [parent]).Distinct().ToList();
            var had = file?.ToJsonString();
            List<string> added = [], removed = [];
            RecordingStore.EditFolderList(root, (list, entries) =>
            {
                foreach (var path in made)
                {
                    var spelled = false;
                    for (var i = entries.Count - 1; i >= 0; i--)
                    {
                        if (FolderList.Folder(entries[i]) is not { } entry || !entry.Equals(path)) continue;
                        if (entry.ToString() == path.ToString()) spelled = true;
                        else
                        {
                            removed.Add(entry.ToString());
                            entries.RemoveAt(i);
                        }
                    }
                    if (spelled) continue;
                    entries.Add((JsonNode)JsonValue.Create(path.ToString())!);
                    added.Add(path.ToString());
                }
                if (!remove && !target!.Equals(source)) SetPending(list, p => p.From.Equals(source), (source, target));
            });

            var moved = new List<FolderTreeMove>();
            var failed = 0;
            foreach (var (dir, current) in recordings)
            {
                if (current is null || !current.IsIn(source)) continue;
                var to = map[current];
                if (current.ToString() == to?.ToString()) continue;
                string? previous = null;
                if (TryMove(dir, m =>
                {
                    previous = m.StoredFolder;
                    m.Folder = to;
                })) moved.Add(new FolderTreeMove(dir, previous, to?.ToString()));
                else failed++;
            }

            if (failed > 0 && moved.Count == 0)
            {
                // nothing changed: the list goes back to what it was
                TryFolderList("restore", () =>
                {
                    var path = Path.Combine(root, FolderList.FileName);
                    if (had is null) File.Delete(path);
                    else JsonFile.Write(path, JsonNode.Parse(had)!);
                    return true;
                });
                return Refused(FolderOutcome.Done) with { Failed = failed };
            }

            var listNotUpdated = false;
            if (failed == 0)
            {
                var gone = old.Where(f => !made.Contains(f)).ToList();
                listNotUpdated = !TryFolderList("remove", () =>
                {
                    RecordingStore.EditFolderList(root, (list, entries) =>
                    {
                        for (var i = entries.Count - 1; i >= 0; i--)
                            if (FolderList.Folder(entries[i]) is { } entry && gone.Contains(entry))
                            {
                                removed.Add(entry.ToString());
                                entries.RemoveAt(i);
                            }
                        SetPending(list, p => p.From.IsIn(source) || p.To.IsIn(source), null);
                    });
                    return true;
                });
            }
            return new FolderTreeChange(FolderOutcome.Done, moved, added, removed, failed, ListNotUpdated: listNotUpdated,
                Source: remove ? null : source.ToString());
        });
        foreach (var move in change.Moved) announce(move.RecordingDirectory);
        return change;

        static FolderTreeChange Refused(FolderOutcome why) => new(why, [], [], []);
    }

    public FolderUndo UndoFolderChange(FolderTreeChange change)
    {
        var restored = new List<string>();
        var undone = RecordingStore.Exclusive(() =>
        {
            var failed = 0;
            foreach (var (dir, previous, given) in change.Moved)
            {
                var back = false;
                // only what is still where the change put it: a later move is not taken back
                if (!TryMove(dir, m =>
                {
                    back = m.StoredFolder == given;
                    if (back) m.StoredFolder = previous;
                })) failed++;
                else if (back) restored.Add(dir);
            }
            var source = FolderPath.Parse(change.Source);
            var listed = TryFolderList("restore", () =>
            {
                RecordingStore.EditFolderList(Settings.Output.Directory, (list, entries) =>
                {
                    for (var i = entries.Count - 1; i >= 0 && failed == 0; i--)
                        if (entries[i] is JsonValue v && v.TryGetValue<string>(out var added) && change.AddedFolders.Contains(added))
                            entries.RemoveAt(i);
                    foreach (var path in change.RemovedFolders)
                        if (!entries.Any(e => e is JsonValue v && v.TryGetValue<string>(out var s) && s == path))
                            entries.Add((JsonNode)JsonValue.Create(path)!);
                    // taken back, it is no longer to be completed: the name is a clash again
                    SetPending(list, p => p.From.Equals(source), null);
                });
                return true;
            });
            return new FolderUndo(failed, ListNotUpdated: !listed);
        });
        foreach (var dir in restored) announce(dir);
        return undone;
    }

    // "pending" in folders.json: the renames and moves started and not finished, so that asking
    // for one again is not taken for a clash with the folder it was already making
    static IEnumerable<(FolderPath From, FolderPath To)> PendingIn(JsonNode? list) =>
        list is JsonObject o && o["pending"] is JsonArray a
            ? a.OfType<JsonObject>()
                .Select(p => (From: FolderList.Folder(p["from"]), To: FolderList.Folder(p["to"])))
                .Where(p => p is { From: not null, To: not null }).Select(p => (p.From!, p.To!))
            : [];

    static bool Pending(JsonNode? list, FolderPath from, FolderPath to) =>
        PendingIn(list).Any(p => p.From.Equals(from) && p.To.Equals(to));

    static void SetPending(JsonObject list, Func<(FolderPath From, FolderPath To), bool> drop, (FolderPath From, FolderPath To)? add)
    {
        var kept = PendingIn(list).Where(p => !drop(p)).ToList();
        if (add is { } started) kept.Add(started);
        if (kept.Count == 0) list.Remove("pending");
        else list["pending"] = new JsonArray(kept.Select(p => (JsonNode?)new JsonObject { ["from"] = p.From.ToString(), ["to"] = p.To.ToString() }).ToArray());
    }
}
