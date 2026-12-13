using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

/// What a drag of recordings would do where it is. A null folder is "No folder".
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
}
