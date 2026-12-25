using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Witnix.App.Views;

/// One of Witnix's own line icons (design/icons): a geometry on a 24-unit grid, stroked with
/// round caps in the inherited Foreground, scaled to the control's size. A 1.5 stroke at 24
/// becomes 1 px at 16. Every icon in the app goes through here; there are no font glyphs.
public sealed class IconView : Control
{
    const double Grid = 24;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<IconView, Geometry?>(nameof(Data));

    /// Small solid details (a sparkle, a dot), filled rather than stroked.
    public static readonly StyledProperty<Geometry?> FillDataProperty =
        AvaloniaProperty.Register<IconView, Geometry?>(nameof(FillData));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<IconView>();

    /// In grid units, so it scales with the icon.
    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<IconView, double>(nameof(StrokeThickness), 1.5);

    /// Degrees, clockwise, around its middle. Not a RenderTransform: an animation of one, in a style
    /// chosen by class, takes that property over in every control the style could ever match.
    public static readonly StyledProperty<double> TurnProperty =
        AvaloniaProperty.Register<IconView, double>(nameof(Turn));

    static IconView() =>
        AffectsRender<IconView>(DataProperty, FillDataProperty, ForegroundProperty, StrokeThicknessProperty, TurnProperty);

    public IconView()
    {
        Width = 16;
        Height = 16;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public Geometry? FillData { get => GetValue(FillDataProperty); set => SetValue(FillDataProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Turn { get => GetValue(TurnProperty); set => SetValue(TurnProperty, value); }
    public double StrokeThickness { get => GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }

    public override void Render(DrawingContext context)
    {
        var brush = Foreground;
        if (brush is null) return;
        var side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0) return;
        var scale = side / Grid;
        var offset = new Vector((Bounds.Width - side) / 2, (Bounds.Height - side) / 2);
        var turn = Matrix.CreateTranslation(-Grid / 2, -Grid / 2) * Matrix.CreateRotation(Turn * Math.PI / 180) * Matrix.CreateTranslation(Grid / 2, Grid / 2);
        using (context.PushTransform(turn * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset)))
        {
            if (FillData is { } fill) context.DrawGeometry(brush, null, fill);
            // never thinner than one device pixel: small icons (a 12 px close) stay crisp instead of fading
            var thickness = Math.Max(StrokeThickness, 1 / scale);
            if (Data is { } data)
                context.DrawGeometry(null, new Pen(brush, thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), data);
        }
    }
}
