using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Rendering.Composition;

namespace Witnix.App.Theming;

/// Everything that opens over the window (menus, panels, drop-downs, tips) grows a little out of
/// what it belongs to. Panels and menus put away fade; a menu one chose from is gone at once, as
/// the focus goes on to what was chosen.
public static partial class Motion
{
    static readonly AttachedProperty<bool> ChosenProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Chosen", typeof(Motion));

    // on their way out, each with what closes it for good
    static readonly Dictionary<object, Action> closing = [];

    static void WirePopups()
    {
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, e) =>
        {
            if (e.GetNewValue<bool>()) Open(popup);
        });
        FlyoutBase.IsOpenProperty.Changed.AddClassHandler<PopupFlyoutBase>((flyout, e) =>
        {
            flyout.Closing -= OnFlyoutClosing;
            if (flyout.IsOpen) flyout.Closing += OnFlyoutClosing;
            else closing.Remove(flyout);
        });
        MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) =>
        {
            menu.SetValue(ChosenProperty, false);
            menu.Closing -= OnMenuClosing;
            menu.Closing += OnMenuClosing;
        });
        MenuItem.ClickEvent.AddClassHandler<MenuItem>((item, _) =>
        {
            foreach (var menu in item.GetLogicalAncestors().OfType<Control>())
                if (menu is ContextMenu or MenuFlyoutPresenter) menu.SetValue(ChosenProperty, true);
        });
        // a menu asked for while one is on its way out: that one goes now, it may be the same
        InputElement.ContextRequestedEvent.AddClassHandler<Control>((_, _) => FinishClosing());
    }

    static void Open(Popup popup)
    {
        if (popup.Child is not { } child || !CanMove(child) || ElementComposition.GetElementVisual(child) is not { } visual) return;
        child.SetValue(ChosenProperty, false);
        Animate(visual, nameof(visual.Opacity), 0f, 1f, Fast, Out);
        if (Level != MotionLevel.Full || child is ToolTip) return;
        var size = child.Bounds.Size;
        var (x, y) = popup.Placement switch
        {
            PlacementMode.BottomEdgeAlignedRight => (1.0, 0.0),
            PlacementMode.Bottom => (0.5, 0.0),
            PlacementMode.Top => (0.5, 1.0),
            PlacementMode.TopEdgeAlignedLeft => (0.0, 1.0),
            PlacementMode.TopEdgeAlignedRight => (1.0, 1.0),
            PlacementMode.Left or PlacementMode.LeftEdgeAlignedTop => (1.0, 0.0),
            _ => (0.0, 0.0), // under the pointer, or beside what it belongs to
        };
        visual.CenterPoint = new Vector3D(size.Width * x, size.Height * y, 0);
        Animate(visual, nameof(visual.Scale), new Vector3D(0.96, 0.96, 1), new Vector3D(1, 1, 1), Base, Out);
    }

    static void OnFlyoutClosing(object? sender, CancelEventArgs e)
    {
        if (sender is PopupFlyoutBase flyout && Presenter(flyout) is { } presenter) FadeFirst(flyout, presenter, e, flyout.Hide);
    }

    static void OnMenuClosing(object? sender, CancelEventArgs e)
    {
                // its own Close does nothing the second time: it has taken itself for closed since the first
        if (sender is ContextMenu menu) FadeFirst(menu, menu, e, () => (menu.GetLogicalParent() as Popup)?.Close());
    }

    static Control? Presenter(PopupFlyoutBase flyout) => flyout.Popup.Child;

    static void FadeFirst(object owner, Control shown, CancelEventArgs e, Action close)
    {
        // asked again while it fades: now
        if (closing.Remove(owner) || e.Cancel || shown.GetValue(ChosenProperty) || !CanMove(shown)) return;
        e.Cancel = true;
        closing[owner] = close;
        Leave(shown, Entrance.Fade, () => Finish(owner));
    }

    static void Finish(object owner)
    {
        if (closing.TryGetValue(owner, out var close)) close();
    }

    static void FinishClosing()
    {
        foreach (var owner in closing.Keys.ToList()) Finish(owner);
    }
}
