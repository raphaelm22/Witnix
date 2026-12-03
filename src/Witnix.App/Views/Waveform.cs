using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// The recent audio level as mirrored bars scrolling to the left, newest on the right.
public sealed class Waveform : Control
{
    public static readonly StyledProperty<LevelHistory?> HistoryProperty = AvaloniaProperty.Register<Waveform, LevelHistory?>(nameof(History));
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<Waveform, IBrush?>(nameof(Foreground), Brushes.Gray);

    const double Bar = 3, Gap = 2;

    bool queued;

    public LevelHistory? History
    {
        get => GetValue(HistoryProperty);
        set => SetValue(HistoryProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HistoryProperty)
        {
            if (change.OldValue is LevelHistory old) old.Changed -= OnChanged;
            if (change.NewValue is LevelHistory now) now.Changed += OnChanged;
            InvalidateVisual();
        }
        else if (change.Property == ForegroundProperty) InvalidateVisual();
    }

    // levels arrive about 20 times a second; one redraw per frame is enough
    void OnChanged()
    {
        if (queued) return;
        queued = true;
        Dispatcher.UIThread.Post(() =>
        {
            queued = false;
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    public override void Render(DrawingContext context)
    {
        var h = Bounds.Height;
        var mid = h / 2;
        var bars = (int)(Bounds.Width / (Bar + Gap));
        var brush = Foreground ?? Brushes.Gray;
        var history = History;
        for (var i = 0; i < bars; i++)
        {
            // bar i from the right edge shows the i-th newest level
            var index = (history?.Count ?? 0) - 1 - i;
            var level = history is not null && index >= 0 ? history[index] : 0f;
            var half = Math.Max(1.5, level * (h / 2 - 1));
            var x = Bounds.Width - (i + 1) * (Bar + Gap);
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, mid - half, Bar, half * 2), Bar / 2));
        }
    }
}
