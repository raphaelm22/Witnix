using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Witnix.App.Theming;
using Witnix.Core.Settings;

namespace Witnix.App.Views;

/// The app in miniature, in the colors of a theme whatever the current one is: they are read from
/// its own dictionary. "System" shows both, split across.
public sealed class ThemePreview : Control
{
    public static readonly StyledProperty<ThemeChoice> OfProperty = AvaloniaProperty.Register<ThemePreview, ThemeChoice>(nameof(Of));

    static ThemePreview() => AffectsRender<ThemePreview>(OfProperty);

    public ThemeChoice Of { get => GetValue(OfProperty); set => SetValue(OfProperty, value); }

    public override void Render(DrawingContext context)
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        if (w <= 0 || h <= 0) return;
        if (Of != ThemeChoice.System)
        {
            Draw(context, Of == ThemeChoice.Hero ? Themes.Hero : Themes.Dracula, w, h);
            return;
        }
        // each in its own half: one over the other would show at the round corners
        using (context.PushGeometryClip(new PolylineGeometry([new(0, 0), new(w * 0.6 + 1, 0), new(w * 0.4 + 1, h), new(0, h)], isFilled: true))) Draw(context, Themes.Dracula, w, h);
        using (context.PushGeometryClip(new PolylineGeometry([new(w * 0.6, 0), new(w, 0), new(w, h), new(w * 0.4, h)], isFilled: true))) Draw(context, Themes.Hero, w, h);
    }

    /// The title bar with the record button, the list with one meeting chosen, two people talking.
    static void Draw(DrawingContext context, ThemeVariant theme, double w, double h)
    {
        var side = Math.Round(w * 0.3);
        const double bar = 16;
        Box("Canvas", 0, 0, w, h);
        Box("Sidebar", 0, bar, side, h - bar);
        Box("TitleBar", 0, 0, w, bar);
        Box("Hairline", 0, bar, w, 1);
        Box("Hairline", side, bar, 1, h - bar);
        Box("Record", w - 28, 4, 20, 8, 4);

        Box("Selection", 6, bar + 8, side - 12, 14, 3);
        Box("Text", 11, bar + 13, side - 30, 4, 2);
        Box("TextFaint", 11, bar + 30, side - 26, 3, 1.5);
        Box("TextFaint", 11, bar + 42, side - 34, 3, 1.5);

        var (x, room) = (side + 12, w - side - 24);
        Box("Text", x, bar + 11, room * 0.45, 5, 2.5);
        for (var i = 0; i < 2; i++)
        {
            var y = bar + 27 + i * 22;
            Box("Speaker" + i, x, y, 10, 10, 5);
            Box("Speaker" + i, x + 16, y, room * 0.22, 3, 1.5);
            Box("TextMuted", x + 16, y + 7, (room - 16) * (i == 0 ? 0.9 : 0.65), 3, 1.5);
        }

        void Box(string color, double left, double top, double width, double height, double radius = 0)
        {
            if (width > 0 && height > 0 && Application.Current!.TryGetResource(color, theme, out var v) && v is IBrush brush)
                context.DrawRectangle(brush, null, new RoundedRect(new Rect(left, top, width, height), radius));
        }
    }
}

/// Its children side by side, all of the same width; the arrow keys of a list go from one to the next.
public sealed class EvenPanel : Panel, INavigableContainer
{
    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<EvenPanel, double>(nameof(Spacing));

    static EvenPanel() => AffectsMeasure<EvenPanel>(SpacingProperty);

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// Whole pixels: rounded up, the last one would lose its right edge.
    double Each(double width) => Math.Max(0, Math.Floor((width - Spacing * (Children.Count - 1)) / Math.Max(1, Children.Count)));

    protected override Size MeasureOverride(Size availableSize)
    {
        var each = new Size(double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Each(availableSize.Width), availableSize.Height);
        var (widest, tallest) = (0.0, 0.0);
        foreach (var child in Children)
        {
            child.Measure(each);
            widest = Math.Max(widest, child.DesiredSize.Width);
            tallest = Math.Max(tallest, child.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? widest * Children.Count + Spacing * Math.Max(0, Children.Count - 1) : availableSize.Width, tallest);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var each = Each(finalSize.Width);
        for (var i = 0; i < Children.Count; i++) Children[i].Arrange(new Rect(i * (each + Spacing), 0, each, finalSize.Height));
        return finalSize;
    }

    public IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var at = from is Control c ? Children.IndexOf(c) : -1;
        var to = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => Children.Count - 1,
            NavigationDirection.Left or NavigationDirection.Up or NavigationDirection.Previous => at - 1,
            NavigationDirection.Right or NavigationDirection.Down or NavigationDirection.Next => at + 1,
            _ => at,
        };
        if (wrap && Children.Count > 0) to = (to + Children.Count) % Children.Count;
        return to >= 0 && to < Children.Count ? Children[to] : null;
    }
}
