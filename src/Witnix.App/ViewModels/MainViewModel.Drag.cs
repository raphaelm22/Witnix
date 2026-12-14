using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// What a drag would do where it is. A null folder is "No folder" for recordings and the top
/// level for a folder.
public sealed partial class MainViewModel
{
    /// Those a drop there would move.
    public static IReadOnlyList<RecordingItem> Movable(IReadOnlyList<RecordingItem> items, FolderPath? folder) =>
        [.. items.Where(i => !Equals(i.Folder, folder))];

    public static string DragWhat(IReadOnlyList<RecordingItem> items) =>
        items.Count == 1 ? items[0].Title : Tr.Plural("count.recordings", items.Count);

    /// The whole path: two folders may have the same name.
    public static string DragWhere(IReadOnlyList<RecordingItem> items, FolderPath? folder) =>
        Tr.Format(Movable(items, folder).Count > 0 ? "drag.to" : "drag.already", folder?.Display ?? Tr.Get("folder.none"));

    /// Why the folder cannot be dropped there; null when it can, as "Move folder to…" would offer.
    public string? FolderDropRefusal(FolderPath folder, FolderPath? into)
    {
        if (into?.IsIn(folder) == true) return Tr.Get("drag.folder.self");
        if (Equals(into, folder.Parent)) return Tr.Format("drag.already", into?.Display ?? Tr.Get("folder.top"));
        return MoveTargets(folder).Contains(into) ? null : Tr.Format("drag.folder.deep", FolderPath.MaxDepth);
    }

    public static string FolderDragWhere(FolderPath? into) => Tr.Format("drag.to", into?.Display ?? Tr.Get("folder.top"));
}
