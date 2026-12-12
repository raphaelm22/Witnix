using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// Who was in a recording: overlapping initials in each speaker's colors, then "+3" for those
/// that do not fit. One control that draws, rather than a tree of them in every row of the list.
public sealed class AvatarStack : Control
{
    const double Size = 17, Step = 14, Edge = 1.5;
    const int Most = 4;

    public static readonly StyledProperty<IReadOnlyList<Voice>?> VoicesProperty =
        AvaloniaProperty.Register<AvatarStack, IReadOnlyList<Voice>?>(nameof(Voices));

    /// What is behind: it separates one avatar from the next.
    public static readonly StyledProperty<IBrush?> RingProperty =
        AvaloniaProperty.Register<AvatarStack, IBrush?>(nameof(Ring));

    static AvatarStack()
    {
        AffectsRender<AvatarStack>(VoicesProperty, RingProperty);
        AffectsMeasure<AvatarStack>(VoicesProperty);
    }

    public AvatarStack() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public IReadOnlyList<Voice>? Voices { get => GetValue(VoicesProperty); set => SetValue(VoicesProperty, value); }
    public IBrush? Ring { get => GetValue(RingProperty); set => SetValue(RingProperty, value); }

    /// How many are drawn, and how many are only counted, with room for so many circles.
    public static (int Shown, int More) Fit(int count, int room = Most + 1)
    {
        if (room <= 0) return (0, 0);
        if (count <= Math.Min(Most, room)) return (count, 0);
        var shown = Math.Min(Most, room - 1);
        return (shown, count - shown);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (shown, more) = Fit(Voices?.Count ?? 0);
        var slots = shown + (more > 0 ? 1 : 0);
        return slots == 0 ? default : new Size((slots - 1) * Step + Size + 2 * Edge, Size);
    }

    public override void Render(DrawingContext context)
    {
        if (Voices is not { Count: > 0 } voices) return;
        // a narrow row: whole circles only
        var (shown, more) = Fit(voices.Count, (int)Math.Floor((Bounds.Width - Size - 2 * Edge) / Step + 1.01));
        for (var i = 0; i < shown; i++)
        {
            var v = voices[i];
            var initial = v.Name.FirstOrDefault(char.IsLetterOrDigit, '?');
            Draw(context, i, char.ToUpper(initial, Tr.Culture).ToString(),
                v.Color < 0 ? Themes.Brush("SpeakerSoftUnknown") : Themes.SpeakerAvatarBrush(v.Color),
                v.Color < 0 ? Themes.Brush("SpeakerUnknown") : Themes.SpeakerBrush(v.Color));
        }
        if (more > 0) Draw(context, shown, "+" + more.ToString(CultureInfo.InvariantCulture), Themes.Brush("Surface"), Themes.Brush("TextMuted"));
    }

    void Draw(DrawingContext context, int slot, string text, IBrush fill, IBrush ink)
    {
        var center = new Point(Edge + slot * Step + Size / 2, Bounds.Height / 2);
        if (Ring is { } ring) context.DrawEllipse(ring, null, center, Size / 2 + Edge, Size / 2 + Edge);
        context.DrawEllipse(fill, null, center, Size / 2, Size / 2);
        var letters = new FormattedText(text, Tr.Culture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), FontStyle.Normal, FontWeight.Bold), 9, ink);
        context.DrawText(letters, new Point(center.X - letters.Width / 2, center.Y - letters.Height / 2));
    }
}
