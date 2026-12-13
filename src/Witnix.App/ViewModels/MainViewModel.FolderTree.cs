using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// Renaming, moving and removing a folder. What is about to change is said with the folder's
/// whole path and how much is in it, as two folders may have the same name.
public sealed partial class MainViewModel
{
    FolderRow? editing;
    bool renaming;

    /// A row's name is to be typed over, or the row given the focus back.
    public event Action<FolderRow>? FolderEditRequested;
    public event Action<FolderRow>? FolderFocusRequested;

    public void BeginRename(FolderRow row)
    {
        CancelRename();
        editing = row;
        row.Draft = row.Name;
        row.EditError = null;
        row.IsEditing = true;
        FolderEditRequested?.Invoke(row);
    }

    public void CancelRename()
    {
        if (editing is not { } row || renaming) return;
        editing = null;
        row.IsEditing = false;
        row.EditError = null;
    }

    /// Enter in the row's box. What is wrong stays in the row, with what was typed.
    public async Task CommitRenameAsync(FolderRow row)
    {
        if (row != editing || renaming) return;
        var name = row.Draft.Trim();
        var parent = row.Path.Parent;
        var error = name.Length == 0 ? "error.folder.name.empty"
            : name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl) ? "error.folder.name.chars"
            : name.Length > FolderPath.MaxName ? "error.folder.name.long"
            // a folder by this name at the top would read as the pane of those in none
            : parent is null && string.Equals(name, Tr.Get("folder.none"), StringComparison.CurrentCultureIgnoreCase) ? "folder.exists"
            : null;
        if (error is not null)
        {
            row.EditError = Tr.Get(error);
            return;
        }
        if (name == row.Name)
        {
            CancelRename();
            FolderFocusRequested?.Invoke(row);
            return;
        }
        var destination = FolderPath.TryCreate(parent is null ? name : $"{parent}/{name}")!;
        renaming = true;
        try
        {
            var outcome = await RelocateAsync(row.Path, destination, merge: false,
                Tr.Format("folder.renamed", row.Path.Display, destination.Display));
            if (outcome == FolderOutcome.Exists)
            {
                row.EditError = Tr.Get("folder.exists");
                return;
            }
        }
        finally
        {
            renaming = false;
        }
        CancelRename();
        if (folderRows.GetValueOrDefault(destination) is { } renamed && TreeRows.Contains(renamed)) FolderFocusRequested?.Invoke(renamed);
    }

    /// "3 recordings and 1 subfolder": all of it, whatever the tag filter shows.
    public string FolderContents(FolderPath folder)
    {
        var inside = Recordings.Where(r => r.Folder?.IsIn(folder) == true).ToList();
        var below = Folders().Count(f => f.IsIn(folder) && !f.Equals(folder));
        var text = Tr.Format("folder.contents", Tr.Plural("count.recordings", inside.Count), Tr.Plural("count.subfolders", below));
        return inside.Any(IsBeingRecorded) ? text + ". " + Tr.Get("folder.contents.live") : text;
    }

    /// Where a folder can go (null: the top): not into itself, not where it is, not past the
    /// levels there may be.
    public IReadOnlyList<FolderPath?> MoveTargets(FolderPath folder)
    {
        var folders = Folders();
        var height = folders.Where(f => f.IsIn(folder)).Select(f => f.Segments.Count).DefaultIfEmpty(folder.Segments.Count).Max()
            - folder.Segments.Count + 1;
        var targets = folders.Where(f => !f.IsIn(folder) && !f.Equals(folder.Parent) && f.Segments.Count + height <= FolderPath.MaxDepth)
            .Cast<FolderPath?>().ToList();
        if (folder.Parent is not null) targets.Insert(0, null);
        return targets;
    }

    static FolderPath Under(FolderPath folder, FolderPath? into) =>
        FolderPath.Parse(into is null ? folder.Name : $"{into}/{folder.Name}")!;

    /// The folder of the same name that moving there would merge with; null when there is none.
    FolderPath? Clash(FolderPath folder, FolderPath? into)
    {
        var destination = Under(folder, into);
        return Folders().FirstOrDefault(destination.Equals);
    }

    /// What to ask before the move, and whether a yes to it is a yes to merging.
    public (string Text, bool Merge) MoveFolderQuestion(FolderPath folder, FolderPath? into)
    {
        var text = Tr.Format("folder.move.confirm", folder.Display, Under(folder, into).Display, FolderContents(folder));
        return Clash(folder, into) is { } same ? (text + "\n\n" + Tr.Format("folder.merge", same.Display), true) : (text, false);
    }

    /// The question was answered: `merge` is what it said, not what is there by now.
    public Task MoveFolderAsync(FolderPath folder, FolderPath? into, bool merge)
    {
        var destination = Under(folder, into);
        return RelocateOrSayAsync(folder, destination, merge,
            Tr.Format("folder.moved_folder", folder.Display, destination.Display));
    }

    public string DeleteFolderQuestion(FolderPath folder)
    {
        var text = Tr.Format("folder.delete.text", folder.Display, FolderContents(folder));
        text += "\n\n" + (folder.Parent is { } parent ? Tr.Format("folder.delete.up", parent.Display) : Tr.Get("folder.delete.root"));
        var folders = Folders();
        var merged = folders.Where(f => f.IsIn(folder) && !f.Equals(folder))
            .Select(f => f.Rebase(folder, folder.Parent).Path!)
            .Select(to => folders.FirstOrDefault(f => !f.IsIn(folder) && f.Equals(to)))
            .OfType<FolderPath>().Select(f => f.Display).ToList();
        return merged.Count == 0 ? text : text + "\n\n" + Tr.Format("folder.delete.merge", string.Join(", ", merged));
    }

    public Task DeleteFolderAsync(FolderPath folder) => ReshapeAsync(folder, folder.Parent,
        () => host.RemoveFolderAsync(folder.ToString()), () => DeleteFolderAsync(folder), Tr.Format("folder.deleted", folder.Display));

    // trying again asks the same: the Host knows the destination it left half made, and one made
    // by someone else meanwhile is not merged with unasked
    Task<FolderOutcome?> RelocateAsync(FolderPath folder, FolderPath destination, bool merge, string done) => ReshapeAsync(folder, destination,
        () => host.RelocateFolderAsync(folder.ToString(), destination.ToString(), merge),
        () => RelocateOrSayAsync(folder, destination, merge, done), done);

    // where there is no row to say it in
    async Task RelocateOrSayAsync(FolderPath folder, FolderPath destination, bool merge, string done)
    {
        if (await RelocateAsync(folder, destination, merge, done) == FolderOutcome.Exists) Error = Tr.Get("folder.exists");
    }

    /// Asks the Host and says what came of it. Null: it could not be asked.
    async Task<FolderOutcome?> ReshapeAsync(FolderPath folder, FolderPath? to, Func<Task<FolderTreeChange>> ask, Func<Task> again, string done)
    {
        DismissMoveNotice();
        var open = expanded.ToList();
        FolderTreeChange change;
        try
        {
            change = await ask();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = Tr.Format("error.tree", folder.Display, e.Message);
            return null;
        }
        switch (change.Outcome)
        {
            case FolderOutcome.Unreadable:
                Error = Tr.Format("error.tree.unreadable", string.Join(", ", (change.Unreadable ?? []).Select(NameOf)));
                return change.Outcome;
            case FolderOutcome.TooDeep:
                Error = Tr.Get("error.tree.deep");
                return change.Outcome;
            case FolderOutcome.IntoItself:
                Error = Tr.Get("error.tree.into");
                return change.Outcome;
            case FolderOutcome.Exists:
                return change.Outcome;
        }

        // what was open stays open where it went
        foreach (var path in open.Where(p => p.IsIn(folder)))
            if (path.Rebase(folder, to) is { Path: { } moved }) expanded.Add(moved);
        if (FoldersView) RebuildEntries();

        var changed = change.Moved.Count > 0 || change.AddedFolders.Count > 0 || change.RemovedFolders.Count > 0;
        var partial = change.Failed > 0 || change.ListNotUpdated;
        if (change.Failed > 0)
            Error = Tr.Format(change.Failed == 1 ? "error.tree.failed.one" : "error.tree.failed.other", change.Failed, folder.Display, change.Moved.Count);
        else if (change.ListNotUpdated) Error = Tr.Format("error.tree.list", folder.Display);
        if (!changed && !partial) return change.Outcome;

        Notify(!changed ? Tr.Format("folder.unchanged", folder.Display) : partial ? Tr.Format("folder.partial", folder.Display) : done,
            undo: !changed ? null : () => UndoTreeAsync(folder, change, open),
            retry: partial ? again : null);
        return change.Outcome;
    }

    /// Takes a change back. With the list not written it says so and offers it again, which
    /// completes it. Returns how many recordings could not be written and are still to be told.
    async Task<int> UndoTreeAsync(FolderPath folder, FolderTreeChange change, IReadOnlyList<FolderPath> open)
    {
        var undone = await host.UndoFolderChangeAsync(change);
        foreach (var path in open) expanded.Add(path);
        if (FoldersView) RebuildEntries();
        if (undone.ListNotUpdated)
        {
            Error = Tr.Format("error.tree.undo_list", folder.Display);
            Notify(Tr.Format("folder.undo_partial", folder.Display), retry: async () =>
            {
                try
                {
                    var failed = await UndoTreeAsync(folder, change, open);
                    if (failed > 0) Error = Tr.Plural("error.move_some", failed);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Error = Tr.Format("error.tree", folder.Display, e.Message);
                }
            });
            // both went wrong: one message, or the recordings' would hide why to try again
            if (undone.Failed > 0) Error += " " + Tr.Plural("error.move_some", undone.Failed);
            return 0;
        }
        return undone.Failed;
    }

    string NameOf(string directory) =>
        Find(directory) is { } item ? $"“{item.Title}” ({Path.GetFileName(directory)})" : Path.GetFileName(directory);
}
