using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// Who spoke how much: one stretch per person, in their color, side by side.
public sealed class TalkBar : Control
{
    public static readonly StyledProperty<IReadOnlyList<TalkShare>?> SharesProperty =
        AvaloniaProperty.Register<TalkBar, IReadOnlyList<TalkShare>?>(nameof(Shares));

    const double Gap = 2;

    static TalkBar() => AffectsRender<TalkBar>(SharesProperty);

    public IReadOnlyList<TalkShare>? Shares
    {
        get => GetValue(SharesProperty);
        set => SetValue(SharesProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Shares is not { } shares) return;
        var spoke = shares.Where(s => s.Seconds > 0).ToList();
        var total = spoke.Sum(s => s.Seconds);
        var room = Bounds.Width - Gap * (spoke.Count - 1);
        if (total <= 0 || room <= 0) return;
        using var round = context.PushClip(new RoundedRect(new Rect(Bounds.Size), Bounds.Height / 2));
        var x = 0.0;
        foreach (var s in spoke)
        {
            var width = room * s.Seconds / total;
            context.FillRectangle(s.Color, new Rect(x, 0, width, Bounds.Height));
            x += width + Gap;
        }
    }
}
