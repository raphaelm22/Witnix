using Avalonia;
using Avalonia.Input;

namespace Witnix.App.Views;

/// The key shortcuts are made with, as the platform has it: Ctrl, or Cmd on macOS.
static class Shortcuts
{
    public static KeyModifiers Command => Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    static bool Mac => Command == KeyModifiers.Meta;

    public static KeyGesture Find => new(Key.F, Command);
    public static KeyGesture Undo => new(Key.Z, Command);
    public static KeyGesture Redo => Mac ? new(Key.Z, Command | KeyModifiers.Shift) : new(Key.Y, Command);

    public static string CommandName => Mac ? "⌘" : "Ctrl";

    /// The ones shown as text: "Ctrl+1", "⌘1".
    public static string TimelineTip => Mac ? "⌘1" : "Ctrl+1";
    public static string FoldersTip => Mac ? "⌘2" : "Ctrl+2";
    public static string FilterTip => Mac ? "⇧⌘F" : "Ctrl+Shift+F";
}
