using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.Core.Search;

namespace Witnix.App.Views;

/// A turn's sentences as one paragraph. The sentence under the playhead is tinted and underlined,
/// the find hit and the words of the filter are marked; the one under the mouse shows it can be
/// clicked. A click plays from that sentence, a double click opens it for correction in Editor.
public sealed class TurnText : TextBlock
{
    public static readonly StyledProperty<TurnViewModel?> TurnProperty = AvaloniaProperty.Register<TurnText, TurnViewModel?>(nameof(Turn));
    public static readonly StyledProperty<TextBox?> EditorProperty = AvaloniaProperty.Register<TurnText, TextBox?>(nameof(Editor));

    // from the tints before (0) to the ones now (1)
    static readonly StyledProperty<double> ShiftProperty = AvaloniaProperty.Register<TurnText, double>("Shift", 1);

    // a double click must not also play: the single click waits this long for a second one
    static readonly TimeSpan ClickWait = TimeSpan.FromMilliseconds(260);
    static readonly TimeSpan ShiftTime = TimeSpan.FromMilliseconds(160);
    static readonly Cursor Hand = new(StandardCursorType.Hand);

    /// What is behind a sentence: a brush of the theme, and the playhead's line under it.
    readonly record struct Tint(string? Brush, bool Playing);

    readonly List<(int Start, string Text)> spans = [];
    readonly List<(int Start, int Length)> marks = [];
    readonly DispatcherTimer click = new() { Interval = ClickWait };
    Tint[] was = [], now = [];
    SegmentViewModel? clicked;
    int hovered = -1;

    static TurnText() => AffectsRender<TurnText>(ShiftProperty);

    public TurnText()
    {
        TextWrapping = TextWrapping.Wrap;
        ClipToBounds = false; // the tints go a little past the words
        // without a background only the glyphs take the mouse: the gaps between words and lines fall through
        Background = Brushes.Transparent;
        click.Tick += (_, _) =>
        {
            click.Stop();
            if (clicked is { } s) Turn?.PlaySentence(s);
            clicked = null;
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public TurnViewModel? Turn { get => GetValue(TurnProperty); set => SetValue(TurnProperty, value); }

    /// The box under the paragraph where a sentence is corrected.
    public TextBox? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    /// The text or what is marked in it changed.
    internal event Action? Refreshed;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TurnProperty) return;
        if (change.OldValue is TurnViewModel old) old.Changed -= Refresh;
        if (change.NewValue is TurnViewModel turn) turn.Changed += Refresh;
        hovered = -1;
        now = []; // another turn: nothing to go on from
        Refresh();
    }

    /// The paragraph, a space between two sentences, made again only when its words changed.
    void Refresh()
    {
        var at = 0;
        var texts = new List<(int, string)>();
        foreach (var s in Turn?.Segments ?? [])
        {
            var text = s.Text.Trim();
            texts.Add((at, text));
            at += text.Length + 1;
        }
        if (!texts.SequenceEqual(spans))
        {
            spans.Clear();
            spans.AddRange(texts);
            Inlines = [new Run(string.Join(' ', spans.Select(s => s.Text)))];
        }
        Mark();
        Retint();
        Refreshed?.Invoke();
    }

    /// The words the conversation is filtered by.
    void Mark()
    {
        marks.Clear();
        if (Turn is { Marked.Length: > 0 } turn)
            foreach (var (start, text) in spans)
            {
                var at = start;
                foreach (var part in TranscriptSearch.Highlight(text, turn.Marked))
                {
                    if (part.Hit) marks.Add((at, part.Text.Length));
                    at += part.Text.Length;
                }
            }
        InvalidateVisual();
    }

    void Retint()
    {
        var next = Turn?.Segments.Select((s, i) => TintOf(s, i == hovered)).ToArray() ?? [];
        if (next.SequenceEqual(now)) return;
        was = now;
        now = next;
        Transitions = null;
        if (Motion.Level == MotionLevel.None || was.Length == 0)
        {
            SetValue(ShiftProperty, 1);
            InvalidateVisual();
            return;
        }
        SetValue(ShiftProperty, 0);
        Transitions = [new DoubleTransition { Property = ShiftProperty, Duration = ShiftTime, Easing = Motion.Out }];
        SetValue(ShiftProperty, 1);
    }

    static Tint TintOf(SegmentViewModel s, bool hovered) =>
        new(s.IsFound || s.IsHinted ? "Mark" : s.IsCurrent ? "AccentSoft" : hovered ? "SurfaceHover" : null, s.IsCurrent);

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        var shift = GetValue(ShiftProperty);
        for (var i = 0; i < now.Length && i < spans.Count; i++)
        {
            var before = i < was.Length ? was[i] : default;
            if (before != now[i] && shift < 1) Draw(i, before, 1 - shift);
            Draw(i, now[i], before == now[i] ? 1 : shift);
        }
        foreach (var (start, length) in marks)
            foreach (var r in Lines(start, length))
                context.DrawRectangle(Themes.Brush("Mark"), null, new RoundedRect(r.Translate(origin).Deflate(new Thickness(0, 2)), 2));
        base.RenderTextLayout(context, origin);

        void Draw(int sentence, Tint tint, double opacity)
        {
            if (tint == default || opacity <= 0) return;
            using var _ = context.PushOpacity(opacity);
            foreach (var r in Lines(spans[sentence].Start, spans[sentence].Text.Length))
            {
                var box = r.Translate(origin).Inflate(new Thickness(3, -1));
                using var __ = context.PushClip(new RoundedRect(box, 4));
                if (tint.Brush is { } brush) context.FillRectangle(Themes.Brush(brush), box);
                if (tint.Playing) context.FillRectangle(Themes.Brush("Accent"), new Rect(box.X, box.Bottom - 2, box.Width, 2));
            }
        }
    }

    /// Where a stretch of the text is, a rectangle for each line of it, without the space a line ends in.
    IEnumerable<Rect> Lines(int start, int length)
    {
        foreach (var r in TextLayout.HitTestTextRange(start, length))
        {
            var top = 0.0;
            foreach (var line in TextLayout.TextLines)
            {
                if (r.Center.Y < top + line.Height)
                {
                    var right = Math.Min(r.Right, line.Start + line.Width);
                    if (right > r.X) yield return new Rect(r.X, top, right - r.X, line.Height);
                    break;
                }
                top += line.Height;
            }
        }
    }

    /// The sentences on a brush of the theme.
    internal IEnumerable<string> On(string brush) => now.Zip(spans).Where(s => s.First.Brush == brush).Select(s => s.Second.Text);

    /// Where a sentence is in the control; null when it is not in this turn.
    internal Rect? BoundsOf(SegmentViewModel segment)
    {
        for (var i = 0; Turn is { } turn && i < turn.Segments.Count && i < spans.Count; i++)
            if (turn.Segments[i] == segment)
                return TextLayout.HitTestTextRange(spans[i].Start, spans[i].Text.Length).Aggregate((Rect?)null, (all, r) => all?.Union(r) ?? r)
                    ?.Translate(new Vector(Padding.Left, Padding.Top));
        return null;
    }

    /// How far down the line is that a sentence starts in.
    internal double LineOf(SegmentViewModel segment)
    {
        var i = Turn?.Segments.Index().FirstOrDefault(s => s.Item == segment).Index ?? 0;
        return i < spans.Count ? TextLayout.HitTestTextPosition(spans[i].Start).Y : 0;
    }

    /// The sentence at a point of the control, or -1.
    internal int SentenceAt(Point p)
    {
        // line by line: TextLayout.HitTestPoint misses every line after the first when the text wraps
        var x = p.X - Padding.Left;
        var y = p.Y - Padding.Top;
        var pos = -1;
        foreach (var line in TextLayout.TextLines)
        {
            if (y >= line.Height) { y -= line.Height; continue; }
            if (y < 0 || x < line.Start || x > line.Start + line.Width) return -1;
            var hit = line.GetCharacterHitFromDistance(x - line.Start);
            pos = hit.FirstCharacterIndex;
            break;
        }
        for (var i = 0; i < spans.Count; i++)
            if (pos >= spans[i].Start && pos < spans[i].Start + spans[i].Text.Length) return i;
        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var i = SentenceAt(e.GetPosition(this));
        if (i == hovered) return;
        hovered = i;
        Cursor = i >= 0 ? Hand : Cursor.Default;
        Retint();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hovered < 0) return;
        hovered = -1;
        Retint();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Turn is not { } turn || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var i = SentenceAt(e.GetPosition(this));
        if (i < 0) return;
        e.Handled = true;
        click.Stop();
        if (e.ClickCount >= 2)
        {
            clicked = null;
            turn.Edit(turn.Segments[i]);
            if (Editor is { } box)
                Dispatcher.UIThread.Post(() =>
                {
                    box.Focus();
                    box.SelectAll();
                }, DispatcherPriority.Background);
            return;
        }
        clicked = turn.Segments[i];
        click.Start();
    }
}
