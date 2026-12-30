using System.Collections.Specialized;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Witnix.App.Theming;

namespace Witnix.App.Views;

/// The fill behind the chosen one of a few options (views, speeds, categories), which goes from
/// one to the next. Put it behind them, over the same area, and name them in Of: the row of a
/// list that is selected, or the button with the class "active".
public sealed class SlidingThumb : Control
{
    public static readonly StyledProperty<Control?> OfProperty = AvaloniaProperty.Register<SlidingThumb, Control?>(nameof(Of));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<SlidingThumb, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<SlidingThumb, double>(nameof(Radius), 8);

    // where it is drawn: numbers of its own, so that moving it is a redraw and never a layout
    static readonly StyledProperty<double> AtXProperty = AvaloniaProperty.Register<SlidingThumb, double>("AtX");
    static readonly StyledProperty<double> AtYProperty = AvaloniaProperty.Register<SlidingThumb, double>("AtY");
    static readonly StyledProperty<double> WideProperty = AvaloniaProperty.Register<SlidingThumb, double>("Wide");
    static readonly StyledProperty<double> HighProperty = AvaloniaProperty.Register<SlidingThumb, double>("High");

    static readonly StyledProperty<double>[] place = [AtXProperty, AtYProperty, WideProperty, HighProperty];

    readonly Dictionary<Button, NotifyCollectionChangedEventHandler> watched = [];
    Rect target;
    long movingUntil;

    static SlidingThumb() => AffectsRender<SlidingThumb>(FillProperty, RadiusProperty, AtXProperty, AtYProperty, WideProperty, HighProperty);

    public SlidingThumb() => IsHitTestVisible = false;

    public Control? Of { get => GetValue(OfProperty); set => SetValue(OfProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public double Radius { get => GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    /// Where it goes, for tests.
    internal Rect Target => target;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != OfProperty) return;
        if (change.OldValue is ListBox old) old.SelectionChanged -= OnChosen;
        if (change.NewValue is ListBox list) list.SelectionChanged += OnChosen;
        Forget();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LayoutUpdated += OnLayout;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnLayout;
        Forget();
        target = default;
        base.OnDetachedFromVisualTree(e);
    }

    void Forget()
    {
        foreach (var (button, handler) in watched) ((INotifyCollectionChanged)button.Classes).CollectionChanged -= handler;
        watched.Clear();
    }

    // the options may be made after it, and take other places as the window changes: then it is
    // simply there. It goes in sight only when the choice changes
    void OnLayout(object? sender, EventArgs e)
    {
        if (Of is not null and not ListBox)
            foreach (var button in Of.GetVisualDescendants().OfType<Button>())
            {
                if (watched.ContainsKey(button)) continue;
                NotifyCollectionChangedEventHandler handler = (_, _) => OnChosen(button, EventArgs.Empty);
                watched[button] = handler;
                ((INotifyCollectionChanged)button.Classes).CollectionChanged += handler;
            }
        Place();
    }

    void OnChosen(object? sender, EventArgs e)
    {
        // the chosen one's name turns bold, and the layout after that aims it again on its way
        if (target.Width > 0) movingUntil = Environment.TickCount64 + (long)Motion.Base.TotalMilliseconds;
        Place();
    }

    void Place()
    {
        var chosen = Of switch
        {
            ListBox list => list.SelectedIndex < 0 ? null : list.ContainerFromIndex(list.SelectedIndex),
            { } options => watched.Keys.FirstOrDefault(b => b.Classes.Contains("active") && b.IsEffectivelyVisible && b.IsAttachedToVisualTree()),
            _ => null,
        };
        // between two choices there is a moment with none: it waits where it is
        if (chosen is null || chosen.Bounds.Width <= 0 || chosen.TranslatePoint(default, this) is not { } at) return;
        var to = new Rect(at, chosen.Bounds.Size);
        if (to == target) return;
        target = to;
        var moves = Motion.Level == MotionLevel.Full && Environment.TickCount64 < movingUntil;
        if (!moves) Transitions = null;
        else if (Transitions is null)
        {
            var all = new Transitions();
            foreach (var p in place) all.Add(new DoubleTransition { Property = p, Duration = Motion.Base, Easing = Motion.Out });
            Transitions = all;
        }
        SetValue(AtXProperty, to.X);
        SetValue(AtYProperty, to.Y);
        SetValue(WideProperty, to.Width);
        SetValue(HighProperty, to.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (Fill is not { } fill || GetValue(WideProperty) <= 0) return;
        context.DrawRectangle(fill, null, new RoundedRect(new Rect(GetValue(AtXProperty), GetValue(AtYProperty), GetValue(WideProperty), GetValue(HighProperty)), Radius));
    }
}
