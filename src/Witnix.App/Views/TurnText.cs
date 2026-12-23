using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Witnix.App.Theming;
using Witnix.App.ViewModels;

namespace Witnix.App.Views;

/// A turn's sentences as one paragraph. The sentence under the playhead is tinted, the find hit
/// too; the one under the mouse shows it can be clicked. A click plays from that sentence, a
/// double click opens it for correction in Editor.
public sealed class TurnText : TextBlock
{
    public static readonly StyledProperty<TurnViewModel?> TurnProperty = AvaloniaProperty.Register<TurnText, TurnViewModel?>(nameof(Turn));
    public static readonly StyledProperty<TextBox?> EditorProperty = AvaloniaProperty.Register<TurnText, TextBox?>(nameof(Editor));

    // a double click must not also play: the single click waits this long for a second one
    static readonly TimeSpan ClickWait = TimeSpan.FromMilliseconds(260);

    readonly List<(int Start, int Length)> spans = [];
    readonly List<Run> runs = [];
    readonly DispatcherTimer click = new() { Interval = ClickWait };
    SegmentViewModel? clicked;
    int hovered = -1;

    public TurnText()
    {
        TextWrapping = TextWrapping.Wrap;
        // without a background only the glyphs take the mouse: the gaps between words and lines fall through
        Background = Brushes.Transparent;
        click.Tick += (_, _) =>
        {
            click.Stop();
            if (clicked is { } s) Turn?.PlaySentence(s);
            clicked = null;
        };
        ActualThemeVariantChanged += (_, _) => Build();
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    public TurnViewModel? Turn { get => GetValue(TurnProperty); set => SetValue(TurnProperty, value); }

    /// The box under the paragraph where a sentence is corrected.
    public TextBox? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TurnProperty) return;
        if (change.OldValue is TurnViewModel old) old.Changed -= Build;
        if (change.NewValue is TurnViewModel now) now.Changed += Build;
        hovered = -1;
        Build();
    }

    /// The paragraph: one run per sentence, a space between them.
    void Build()
    {
        var inlines = new InlineCollection();
        spans.Clear();
        runs.Clear();
        var at = 0;
        if (Turn is { } turn)
            for (var i = 0; i < turn.Segments.Count; i++)
            {
                var s = turn.Segments[i];
                if (i > 0)
                {
                    inlines.Add(new Run(" "));
                    at++;
                }
                var text = s.Text.Trim();
                var run = new Run(text) { Background = Tint(s, i) };
                inlines.Add(run);
                runs.Add(run);
                spans.Add((at, text.Length));
                at += text.Length;
            }
        Inlines = inlines;
    }

    /// The hover moved: only the tints change, so the text keeps its layout.
    void Retint()
    {
        if (Turn is not { } turn || turn.Segments.Count != runs.Count) { Build(); return; }
        for (var i = 0; i < runs.Count; i++) runs[i].Background = Tint(turn.Segments[i], i);
    }

    IBrush? Tint(SegmentViewModel s, int index) =>
        s.IsFound ? Themes.Brush("Mark")
        : s.IsCurrent ? Themes.Brush("AccentSoft")
        : index == hovered ? Themes.Brush("SurfaceHover")
        : null;

    /// Where a sentence is in the control; null when it is not in this turn.
    internal Rect? BoundsOf(SegmentViewModel segment)
    {
        for (var i = 0; Turn is { } turn && i < turn.Segments.Count && i < spans.Count; i++)
            if (turn.Segments[i] == segment)
                return TextLayout.HitTestTextRange(spans[i].Start, spans[i].Length).Aggregate((Rect?)null, (all, r) => all?.Union(r) ?? r)
                    ?.Translate(new Vector(Padding.Left, Padding.Top));
        return null;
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
            if (pos >= spans[i].Start && pos < spans[i].Start + spans[i].Length) return i;
        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var i = SentenceAt(e.GetPosition(this));
        if (i == hovered) return;
        hovered = i;
        Cursor = i >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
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
