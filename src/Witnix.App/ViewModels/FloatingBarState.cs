namespace Witnix.App.ViewModels;

/// When the floating recording bar shows: while a recording is in progress and the main window is
/// minimized or in the tray.
public sealed class FloatingBarState
{
    // a new recording (a continued one too) has a LiveSession of its own, so hiding ends with it
    LiveSession? hidden;

    public bool IsHidden(LiveSession? live) => live is not null && live == hidden;

    public void Hide(LiveSession live) => hidden = live;

    public void Unhide() => hidden = null;

    public bool Shows(bool enabled, LiveSession? live, bool windowAway, bool noticeShown) =>
        enabled && windowAway && !noticeShown && live is { CanDiscard: true } && !IsHidden(live);
}
