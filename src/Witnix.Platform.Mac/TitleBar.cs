namespace Witnix.Platform.Mac;

/// The window buttons macOS draws, in a top bar that is the app's own. On the UI thread.
public static class TitleBar
{
    /// Centers the buttons in a top bar of 52 points.
    public static void Unify(nint window) => Native.UnifiedTitleBar(window);

    /// The system's "About" panel.
    public static void ShowAbout() => Native.About();
}
