using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// A destination of "Move to…". Null: no folder.
public sealed record FolderOption(FolderPath? Destination, string Label, string Context, bool IsCreate, int Depth)
{
    public bool IsNone => Destination is null;
    public bool IsFolder => Destination is not null && !IsCreate;
    public Thickness Indent => new(Depth * 18, 0, 0, 0);

    /// What a screen reader says of the row.
    public override string ToString() => Context.Length > 0 ? Label + ", " + Context : Label;
}

/// "Move to…": the folders, searched as they are typed, and one to make from what was typed.
/// The folders are those of when it was opened: nothing changes under what is being typed.
public sealed partial class MoveViewModel : ObservableObject
{
    readonly IReadOnlyList<FolderPath> folders;

    public MoveViewModel(IReadOnlyList<FolderPath> folders, int count, string? names = null)
    {
        this.folders = folders;
        Names = names;
        Title = Tr.Plural("folder.move.title", count);
        Filter();
    }

    // a folder is being moved: the destinations are the ones it can go to, none is made
    readonly bool movingFolder;
    readonly bool top;

    /// Where a folder goes (null among the targets: the top), each by its whole path.
    public MoveViewModel(FolderPath moving, IReadOnlyList<FolderPath?> targets, string contents)
    {
        movingFolder = true;
        top = targets.Contains(null);
        folders = [.. targets.OfType<FolderPath>()];
        Names = contents;
        Title = Tr.Format("folder.move.folder.title", moving.Display);
        Filter();
    }

    public string Title { get; }

    /// Which recordings will move.
    public string? Names { get; }
    public ObservableCollection<FolderOption> Options { get; } = [];

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial FolderOption? Selected { get; set; }

    /// Why what was typed cannot be a folder; null while there is something to choose.
    [ObservableProperty] public partial string? Hint { get; set; }

    partial void OnQueryChanged(string value) => Filter();

    /// The arrows: the next or the previous destination.
    public void Step(int by)
    {
        if (Options.Count == 0) return;
        var at = Selected is null ? 0 : Math.Clamp(Options.IndexOf(Selected) + by, 0, Options.Count - 1);
        Selected = Options[at];
    }

    void Filter()
    {
        var query = (Query ?? "").Trim();
        var typed = movingFolder ? null : FolderPath.TryCreate(query);
        var none = Tr.Get(movingFolder ? "folder.top" : "folder.none");
        Options.Clear();
        if ((!movingFolder || top) && Matches(none)) Options.Add(new(null, none, "", false, 0));
        foreach (var folder in folders)
        {
            if (!folder.Equals(typed) && !Matches(folder.ToString())) continue;
            if (movingFolder)
            {
                Options.Add(new(folder, folder.Display, "", false, 0));
                continue;
            }
            // the tree while browsing; a flat list saying the parent while searching
            var parents = string.Join(" › ", folder.Segments.SkipLast(1));
            Options.Add(query.Length == 0
                ? new(folder, folder.Name, "", false, folder.Segments.Count - 1)
                : new(folder, folder.Name, parents, false, 0));
        }
        var existing = Options.FirstOrDefault(o => o.Destination is { } d && d.Equals(typed));
        if (existing is null && typed is not null)
        {
            var made = typed.Resolve(folders);
            Options.Add(new(made, Tr.Format("folder.create", made), "", true, 0));
        }
        // with something typed, Enter never takes the recording out of its folder by matching "No folder"
        Selected = existing ?? Options.FirstOrDefault(o => movingFolder || query.Length == 0 || !o.IsNone);
        Hint = Options.Count == 0 ? Tr.Get(movingFolder ? "folder.move.nowhere" : "folder.invalid") : null;

        bool Matches(string text) => Tr.Culture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
    }
}
