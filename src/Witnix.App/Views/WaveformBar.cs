using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Witnix.App.Views;

/// A whole recording's loudness as bars, the part already played in color, with the playhead.
/// Clicking or dragging runs SeekCommand with the place as 0–1.
public sealed class WaveformBar : Control
{
    public static readonly StyledProperty<float[]?> PeaksProperty = AvaloniaProperty.Register<WaveformBar, float[]?>(nameof(Peaks));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<WaveformBar, double>(nameof(Progress));
    public static readonly StyledProperty<IBrush?> PlayedProperty = AvaloniaProperty.Register<WaveformBar, IBrush?>(nameof(Played), Brushes.CornflowerBlue);
    public static readonly StyledProperty<IBrush?> RestProperty = AvaloniaProperty.Register<WaveformBar, IBrush?>(nameof(Rest), Brushes.Gray);
    public static readonly StyledProperty<IBrush?> HeadProperty = AvaloniaProperty.Register<WaveformBar, IBrush?>(nameof(Head), Brushes.White);
    public static readonly StyledProperty<double[]?> MarksProperty = AvaloniaProperty.Register<WaveformBar, double[]?>(nameof(Marks));
    public static readonly StyledProperty<ICommand?> SeekCommandProperty = AvaloniaProperty.Register<WaveformBar, ICommand?>(nameof(SeekCommand));

    const double Bar = 3, Gap = 2;

    static WaveformBar()
    {
        AffectsRender<WaveformBar>(PeaksProperty, ProgressProperty, PlayedProperty, RestProperty, HeadProperty, MarksProperty);
    }

    public WaveformBar() => Cursor = new Cursor(StandardCursorType.Hand);

    public float[]? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public IBrush? Played { get => GetValue(PlayedProperty); set => SetValue(PlayedProperty, value); }
    public IBrush? Rest { get => GetValue(RestProperty); set => SetValue(RestProperty, value); }
    public IBrush? Head { get => GetValue(HeadProperty); set => SetValue(HeadProperty, value); }
    public ICommand? SeekCommand { get => GetValue(SeekCommandProperty); set => SetValue(SeekCommandProperty, value); }

    /// Where the parts of a continued meeting start (0–1): a thin line across the bars.
    public double[]? Marks { get => GetValue(MarksProperty); set => SetValue(MarksProperty, value); }

    bool dragging;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        dragging = true;
        e.Pointer.Capture(this);
        Seek(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragging) Seek(e.GetPosition(this).X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        dragging = false;
        e.Pointer.Capture(null);
    }

    void Seek(double x)
    {
        var fraction = Bounds.Width > 0 ? Math.Clamp(x / Bounds.Width, 0, 1) : 0;
        if (SeekCommand?.CanExecute(fraction) == true) SeekCommand.Execute(fraction);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        // painted, the gaps between bars take clicks too
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var peaks = Peaks;
        var bars = (int)(w / (Bar + Gap));
        if (bars <= 0) return;
        var head = Math.Clamp(Progress, 0, 1) * w;
        var mid = h / 2;
        for (var i = 0; i < bars; i++)
        {
            // each bar shows the loudest of the peaks it covers
            float level = 0;
            if (peaks is { Length: > 0 })
            {
                var from = i * peaks.Length / bars;
                var to = Math.Max(from + 1, (i + 1) * peaks.Length / bars);
                for (var p = from; p < to && p < peaks.Length; p++) level = Math.Max(level, peaks[p]);
            }
            var half = Math.Max(1.5, Math.Sqrt(level) * (h / 2 - 1)); // square root: quiet speech still shows
            var x = i * (Bar + Gap);
            var brush = x + Bar / 2 <= head ? Played : Rest;
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, mid - half, Bar, half * 2), Bar / 2));
        }
        foreach (var m in Marks ?? [])
        {
            var x = Math.Clamp(m, 0, 1) * w;
            context.FillRectangle(Rest ?? Brushes.Gray, new Rect(Math.Min(x, w - 1) - 0.5, -3, 1, h + 6));
            context.DrawEllipse(Head ?? Brushes.White, null, new Point(Math.Min(x, w - 1), -3), 2.5, 2.5);
        }
        if (Progress > 0) context.FillRectangle(Head ?? Brushes.White, new Rect(Math.Min(head, w - 2), 0, 2, h));
    }
}
