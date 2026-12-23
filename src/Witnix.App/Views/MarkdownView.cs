using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Witnix.App.Localization;
using Witnix.Core.Recordings;
using MdInline = Markdig.Syntax.Inlines.Inline;

namespace Witnix.App.Views;

/// Notes shown as Markdown: headings, emphasis, lists (task lists too), quotes, code, tables,
/// links and rules. A line break is a line break, as people write notes. A line framed by
/// "──" (the heading of what an AI agent added) shows as a small section title over a rule.
/// The view selects as one text: a drag selects from where it was pressed (on the text or
/// beside it) across the blocks, Shift+click extends, Ctrl+A selects all, Ctrl+C or the
/// menu copies. Links open in the browser and a time of the meeting plays it from there
/// (PlayTime); a click elsewhere (not a drag) raises EditAt
/// with the place in the Markdown text nearest it, to type there.
public sealed class MarkdownView : StackPanel
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    /// Where relative image paths start (the recording's folder); an image outside it is not shown.
    public static readonly StyledProperty<string?> BaseDirectoryProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(BaseDirectory));

    /// The times in a piece of text that are places in the audio; without it, times are only text.
    public static readonly StyledProperty<Func<string, IReadOnlyList<NoteTime>>?> FindTimesProperty =
        AvaloniaProperty.Register<MarkdownView, Func<string, IReadOnlyList<NoteTime>>?>(nameof(FindTimes));

    /// Runs with the seconds of the time clicked.
    public static readonly StyledProperty<ICommand?> PlayTimeProperty =
        AvaloniaProperty.Register<MarkdownView, ICommand?>(nameof(PlayTime));

    public static readonly RoutedEvent<EditAtEventArgs> EditAtEvent =
        RoutedEvent.Register<MarkdownView, EditAtEventArgs>(nameof(EditAt), RoutingStrategies.Bubble);

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public string? BaseDirectory
    {
        get => GetValue(BaseDirectoryProperty);
        set => SetValue(BaseDirectoryProperty, value);
    }

    public Func<string, IReadOnlyList<NoteTime>>? FindTimes
    {
        get => GetValue(FindTimesProperty);
        set => SetValue(FindTimesProperty, value);
    }

    public ICommand? PlayTime
    {
        get => GetValue(PlayTimeProperty);
        set => SetValue(PlayTimeProperty, value);
    }

    public event EventHandler<EditAtEventArgs>? EditAt
    {
        add => AddHandler(EditAtEvent, value);
        remove => RemoveHandler(EditAtEvent, value);
    }

    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .UsePreciseSourceLocation()
        .Build();

    /// A piece of a text block's text, what it copies as, and where it is in the Markdown, from
    /// Source to SourceEnd; exact when it is the same characters there, so any one of them maps.
    /// A time that plays has its place in the audio.
    sealed record Piece(int Start, int Length, int Source, int SourceEnd, bool Exact, string Text, double? Seconds = null);

    /// What one text block is being built from: its pieces, and the length of its text so far.
    sealed class Built(SelectableTextBlock block)
    {
        public readonly SelectableTextBlock Block = block;
        public readonly List<Piece> Pieces = [];
        public int Length;

        public void Add(int length, int source, int sourceEnd, bool exact, string text, double? seconds = null)
        {
            Pieces.Add(new Piece(Length, length, source, sourceEnd, exact, text, seconds));
            Length += length;
        }
    }

    readonly Dictionary<SelectableTextBlock, List<Piece>> pieces = [];

    /// Where the last block an agent added starts.
    public Control? LastAdded { get; private set; }

    /// The text blocks in reading order: what a selection runs through.
    readonly List<SelectableTextBlock> texts = [];

    public MarkdownView()
    {
        Spacing = 8;
        Focusable = true;
        FocusAdorner = null;
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += (_, _) => Hover(null);
        AddHandler(PointerCaptureLostEvent, (_, _) => pressed = null, RoutingStrategies.Bubble, handledEventsToo: true);
        var copy = new MenuItem { Header = Tr.Get("notes.copy"), InputGesture = new KeyGesture(Key.C, Shortcuts.Command) };
        copy.Click += async (_, _) => await CopyAsync();
        var all = new MenuItem { Header = Tr.Get("notes.select_all"), InputGesture = new KeyGesture(Key.A, Shortcuts.Command) };
        all.Click += (_, _) => SelectAll();
        ContextMenu = new ContextMenu { Items = { copy, all } };
        ContextMenu.Opening += (_, _) => copy.IsEnabled = SelectedText().Length > 0;
    }

    void Register(SelectableTextBlock block, List<Piece> list)
    {
        block.ContextFlyout = null; // the view's menu, copying the whole selection
        if (list.Count == 0) return; // nothing to select (an empty heading)
        pieces[block] = list;
        texts.Add(block);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == BaseDirectoryProperty || change.Property == FindTimesProperty) Render();
    }

    void Render()
    {
        Children.Clear();
        LastAdded = null;
        pieces.Clear();
        texts.Clear();
        anchor = caret = null;
        pressed = null;
        hovered = null;
        var doc = Markdig.Markdown.Parse(Markdown ?? "", Pipeline);
        foreach (var block in doc) Children.Add(Block(block, 0));
    }

    Control Block(Block block, int depth)
    {
        Control control = block switch
        {
            HeadingBlock h => Text(h.Inline, size: h.Level switch { 1 => 20, 2 => 17, 3 => 15, _ => 14 }, weight: FontWeight.SemiBold, top: depth == 0 ? 4 : 0),
            ParagraphBlock p when AgentHeading(p) is { } title => AgentTitle(title, p),
            ParagraphBlock p when ImagesOnly(p) is { Count: > 0 } images => Pictures(images),
            ParagraphBlock p => Text(p.Inline),
            ListBlock l => List(l, depth),
            QuoteBlock q => Quote(q, depth),
            FencedCodeBlock or CodeBlock => Code((LeafBlock)block),
            ThematicBreakBlock => Rule(),
            Table t => TableGrid(t),
            HtmlBlock html => Plain(string.Join('\n', html.Lines.Lines.Take(html.Lines.Count).Select(l => l.ToString())), html.Span),
            ContainerBlock c => Stack(c, depth),
            LeafBlock leaf when leaf.Inline is { } inline => Text(inline),
            _ => new Control(),
        };
        return control;
    }

    /// The images of a paragraph that is only images (one to a line), else null.
    static List<LinkInline>? ImagesOnly(ParagraphBlock p) => ImagesFrom(p.Inline?.FirstChild);

    static List<LinkInline>? ImagesFrom(MdInline? first)
    {
        var images = new List<LinkInline>();
        for (var i = first; i is not null; i = i.NextSibling)
        {
            if (i is LinkInline { IsImage: true } image) images.Add(image);
            else if (i is not LineBreakInline) return null;
        }
        return images;
    }

    /// Pictures saved with the recording (a screenshot): shown at the width of the notes, a click
    /// opens one in the viewer. One that is missing, or outside the recording's folder, is a note.
    StackPanel Pictures(List<LinkInline> images)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var image in images)
        {
            var path = ImagePath(image.Url);
            Control shown;
            if (path is not null && TryLoad(path) is { } bitmap)
            {
                var picture = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = 520, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
                var frame = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = picture, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Cursor = new Cursor(StandardCursorType.Hand) };
                frame.Classes.Add(LinkClass);
                ToolTip.SetTip(frame, Path.GetFileName(path));
                frame.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(frame).Properties.IsLeftButtonPressed) return;
                    e.Handled = true;
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
                };
                shown = frame;
            }
            else
            {
                shown = Themed(new TextBlock { Text = string.Concat(image.Descendants<LiteralInline>().Select(x => x.Content.ToString())) is { Length: > 0 } alt ? alt : image.Url ?? "", FontSize = 13, FontStyle = FontStyle.Italic }, "TextMuted");
            }
            panel.Children.Add(shown);
        }
        return panel;
    }

    string? ImagePath(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || BaseDirectory is not { Length: > 0 } baseDir) return null;
        try
        {
            var root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(url)));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    static Avalonia.Media.Imaging.Bitmap? TryLoad(string path)
    {
        try
        {
            return new Avalonia.Media.Imaging.Bitmap(path);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    StackPanel Stack(ContainerBlock c, int depth)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var b in c) panel.Children.Add(Block(b, depth + 1));
        return panel;
    }

    Control List(ListBlock list, int depth)
    {
        var panel = new StackPanel { Spacing = 4 };
        var n = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var task = item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList t } ? t : null;
            var marker = task is not null ? (task.Checked ? "☑" : "☐") : list.IsOrdered ? $"{n++}." : depth % 2 == 0 ? "•" : "◦";
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
            var bullet = Themed(new TextBlock { Text = marker, FontSize = 14, LineHeight = 22, MinWidth = list.IsOrdered ? 18 : 10 }, "TextMuted");
            row.Children.Add(bullet);
            var body = Stack(item, depth);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            panel.Children.Add(row);
        }
        return panel;
    }

    Control Quote(QuoteBlock q, int depth) => Themed(new Border
    {
        BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(10, 2, 0, 2),
        Child = Stack(q, depth),
    }, "Hairline", Border.BorderBrushProperty);

    /// A code block, a line of the text for each line of the Markdown.
    Control Code(LeafBlock code)
    {
        var text = new SelectableTextBlock { FontFamily = Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        var built = new Built(text);
        var lines = code.Lines.Lines.Take(code.Lines.Count).ToList();
        while (lines.Count > 0 && lines[^1].Slice.Length == 0) lines.RemoveAt(lines.Count - 1);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) AddBreak(text.Inlines!, built, lines[i - 1].Position + lines[i - 1].Slice.Length);
            var line = lines[i].Slice.ToString();
            text.Inlines!.Add(new Run(line));
            built.Add(line.Length, lines[i].Position, lines[i].Position + line.Length, exact: true, line);
        }
        Register(text, built.Pieces);
        return Themed(new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8), Child = text }, "SurfaceHover", Border.BackgroundProperty);
    }

    Control Rule() => Themed(new Border { Height = 1, Margin = new Thickness(0, 4) }, "Hairline", Border.BackgroundProperty);

    Control TableGrid(Table table)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Repeat("Auto", columns))) };
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < rows[r].Count; c++)
            {
                var cell = (TableCell)rows[r][c];
                var content = new StackPanel();
                foreach (var b in cell) content.Children.Add(b is ParagraphBlock p ? Text(p.Inline, weight: rows[r].IsHeader ? FontWeight.SemiBold : FontWeight.Normal) : Block(b, 1));
                var border = Themed(new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 4, 14, 4), Child = content, Background = Brushes.Transparent }, "Hairline", Border.BorderBrushProperty);
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        return new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = grid };
    }

    /// "── Summary · Claude Code · 2026-12-08 11:40 ──": the title between the frames.
    static string? AgentHeading(ParagraphBlock p)
    {
        if (p.Inline?.FirstChild is not LiteralInline { NextSibling: null or LineBreakInline } literal) return null; // the heading is its own line
        return MeetingNotes.TitleIn(literal.Content.ToString());
    }

    /// The title over a rule, then the rest of the paragraph (the block's first lines).
    Control AgentTitle(string title, ParagraphBlock p)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        LastAdded = panel;
        panel.Children.Add(Rule());
        var heading = Themed(new SelectableTextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, "TextMuted");
        Register(heading, [new Piece(0, title.Length, p.Span.Start, p.Inline!.FirstChild!.Span.End + 1, false, title)]);
        panel.Children.Add(heading);
        if (p.Inline!.FirstChild!.NextSibling is LineBreakInline { NextSibling: not null } br)
        {
            if (ImagesFrom(br.NextSibling) is { Count: > 0 } images)
            {
                panel.Children.Add(Pictures(images)); // a screenshot: the block is a title over its picture
                return panel;
            }
            var rest = Text(null);
            var built = new Built(rest);
            for (var i = br.NextSibling; i is not null; i = i.NextSibling) Add(rest.Inlines!, i, built);
            Register(rest, built.Pieces);
            panel.Children.Add(rest);
        }
        return panel;
    }

    SelectableTextBlock Plain(string text, SourceSpan source)
    {
        var block = Themed(new SelectableTextBlock { Text = text, FontSize = 14, LineHeight = 22, TextWrapping = TextWrapping.Wrap }, "Text");
        Register(block, [new Piece(0, text.Length, source.Start, source.End + 1, false, text)]);
        return block;
    }

    SelectableTextBlock Text(ContainerInline? inline, double size = 14, FontWeight? weight = null, double top = 0)
    {
        var block = Themed(new SelectableTextBlock
        {
            FontSize = size,
            LineHeight = Math.Round(size * 1.55),
            FontWeight = weight ?? FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, top, 0, 0),
        }, "Text");
        if (inline is not null)
        {
            var built = new Built(block);
            foreach (var i in inline) Add(block.Inlines!, i, built);
            Register(block, built.Pieces);
        }
        return block;
    }

    // a line break is NewLine in the text block's text
    static void AddBreak(InlineCollection target, Built built, int source)
    {
        target.Add(new LineBreak());
        built.Add(Environment.NewLine.Length, source, source + 1, exact: false, Environment.NewLine);
    }

    void Add(InlineCollection target, MdInline inline, Built built)
    {
        switch (inline)
        {
            case TaskList:
                break; // shown as the item's box
            case LiteralInline l:
                var text = l.Content.ToString();
                // an escape (\*) or an entity is more characters in the Markdown than shown
                var exact = l.Span.Length == text.Length;
                var done = 0;
                foreach (var time in FindTimes?.Invoke(text) ?? [])
                {
                    AddRun(done, time.Index);
                    AddRun(time.Index, time.Index + time.Text.Length, time.Seconds);
                }
                AddRun(done, text.Length);
                break;

                void AddRun(int from, int to, double? seconds = null)
                {
                    done = to;
                    if (from == to) return;
                    var part = text[from..to];
                    var run = new Run(part);
                    target.Add(seconds is null ? run : Themed(run, "Accent"));
                    built.Add(part.Length, l.Span.Start + (exact ? from : 0), exact ? l.Span.Start + to : l.Span.End + 1, exact, part, seconds);
                }
            case LineBreakInline br:
                target.Add(new LineBreak());
                built.Add(Environment.NewLine.Length, br.Span.Start, br.Span.End + 1, exact: false, Environment.NewLine);
                break;
            case CodeInline c:
                var code = Themed(new TextBlock { Text = c.Content, FontFamily = Mono, FontSize = 12.5 }, "Text");
                target.Add(Boxed(Themed(new Border { Child = code, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0) }, "SurfaceHover", Border.BackgroundProperty), 12.5, built.Block));
                built.Add(1, c.Span.Start, c.Span.End + 1, exact: false, c.Content);
                break;
            case EmphasisInline e:
                var span = new Span();
                if (e.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (e.DelimiterCount >= 2) span.FontWeight = FontWeight.SemiBold;
                else span.FontStyle = FontStyle.Italic;
                foreach (var child in e) Add(span.Inlines, child, built);
                target.Add(span);
                break;
            case AutolinkInline a:
                target.Add(Link(a.Url, a.Url, built.Block));
                built.Add(1, a.Span.Start, a.Span.End + 1, exact: false, a.Url);
                break;
            case LinkInline link:
                var label = string.Concat(link.Descendants<LiteralInline>().Select(x => x.Content.ToString()));
                var shown = label.Length > 0 ? label : link.Url ?? "";
                target.Add(Link(shown, link.Url, built.Block));
                built.Add(1, link.Span.Start, link.Span.End + 1, exact: false, shown);
                break;
            case HtmlInline h:
                target.Add(new Run(h.Tag));
                built.Add(h.Tag.Length, h.Span.Start, h.Span.End + 1, exact: h.Span.Length == h.Tag.Length, h.Tag);
                break;
            case ContainerInline c:
                foreach (var child in c) Add(target, child, built);
                break;
        }
    }

    const string LinkClass = "md-link";

    Avalonia.Controls.Documents.Inline Link(string text, string? url, Control owner)
    {
        var size = (owner as TextBlock)?.FontSize ?? 14;
        var label = Themed(new TextBlock { Text = text, FontSize = size, TextDecorations = TextDecorations.Underline, Cursor = new Cursor(StandardCursorType.Hand) }, "Accent");
        label.Classes.Add(LinkClass);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
        {
            ToolTip.SetTip(label, uri.ToString());
            label.PointerPressed += async (_, e) =>
            {
                if (!e.GetCurrentPoint(label).Properties.IsLeftButtonPressed || TopLevel.GetTopLevel(this) is not { } top) return;
                e.Handled = true;
                await top.Launcher.LaunchUriAsync(uri);
            };
        }
        return Boxed(label, size, owner);
    }

    /// A control in the line: it stands on the baseline, so it goes down by its font's descent
    /// and the line's extra leading to sit where the text around it does.
    static InlineUIContainer Boxed(Control child, double fontSize, Control owner)
    {
        var (size, line) = owner is TextBlock t ? (t.FontSize, double.IsNaN(t.LineHeight) ? t.FontSize * 1.21 : t.LineHeight) : (14, 22);
        // a negative bottom margin, not a render shift: the line keeps room for it, nothing is clipped
        child.Margin = new Thickness(0, 0, 0, -Math.Round(Math.Max(0, line - size * 1.21) / 2 + fontSize * 0.24));
        return new InlineUIContainer(child) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    /// A place in the view's text: a text block (its index in reading order) and a character in it.
    readonly record struct Place(int Block, int At) : IComparable<Place>
    {
        public int CompareTo(Place other) => Block != other.Block ? Block.CompareTo(other.Block) : At.CompareTo(other.At);
    }

    // the selection runs from where it was pressed (anchor) to where the pointer is (caret)
    Place? anchor, caret;
    // a press not yet a drag: where it was, to tell a click (types there) from a drag (selects)
    Point? pressed;
    bool dragged;

    void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        pressed = null;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || e.Source is not Visual source || OnLinkOrScrollBar(source)) return;
        if (PlaceAt(e.GetPosition(this)) is not { } at) return;
        e.Handled = true; // the view selects, not a text block on its own
        Focus();
        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && anchor is not null;
        if (!extend) anchor = at;
        caret = at;
        Show();
        pressed = e.GetPosition(this);
        dragged = extend;
        e.Pointer.Capture(this);
    }

    void OnMoved(object? sender, PointerEventArgs e)
    {
        if (pressed is not { } from || e.Pointer.Captured != this)
        {
            Hover(TimeAt(e.GetPosition(this)));
            return;
        }
        var to = e.GetPosition(this);
        if (!dragged && Math.Abs(to.X - from.X) <= 4 && Math.Abs(to.Y - from.Y) <= 4) return;
        dragged = true;
        if (PlaceAt(to) is { } at)
        {
            caret = at;
            Show();
        }
        e.Handled = true;
    }

    void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (pressed is not { } from || e.InitialPressMouseButton != MouseButton.Left) return;
        pressed = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (dragged || caret is not { } at) return;
        // a click: no selection, and the time there plays, or the text at that place, to type there
        anchor = caret = null;
        Show();
        if (TimeAt(from) is { Time.Seconds: { } seconds })
        {
            PlayTime?.Execute(seconds);
            return;
        }
        var line = texts[at.Block].TextLayout.HitTestTextPosition(at.At).Center + new Point(0, texts[at.Block].Padding.Top);
        RaiseEvent(new EditAtEventArgs(EditAtEvent, Map(pieces[texts[at.Block]], at.At), texts[at.Block].TranslatePoint(line, this)?.Y ?? from.Y));
    }

    static readonly Cursor Hand = new(StandardCursorType.Hand);

    // the time under the pointer: a hand and a tip, as on a link
    (SelectableTextBlock Block, Piece Time)? hovered;

    void Hover((SelectableTextBlock Block, Piece Time)? over)
    {
        if (over == hovered) return;
        if (hovered is { } old && old.Block != over?.Block)
        {
            old.Block.ClearValue(CursorProperty);
            ToolTip.SetTip(old.Block, null);
        }
        hovered = over;
        if (over is not var (block, time)) return;
        block.Cursor = Hand;
        ToolTip.SetTip(block, Tr.Format("notes.time.tip", time.Text));
    }

    /// The time that plays right under a point of the view (not the nearest one).
    (SelectableTextBlock Block, Piece Time)? TimeAt(Point p)
    {
        foreach (var block in texts)
        {
            if (!block.IsEffectivelyVisible || block.TranslatePoint(default, this) is not { } origin || !new Rect(origin, block.Bounds.Size).Contains(p)) continue;
            var at = p - origin - new Point(block.Padding.Left, block.Padding.Top);
            foreach (var piece in pieces[block])
                if (piece.Seconds is not null && block.TextLayout.HitTestTextRange(piece.Start, piece.Length).Any(r => r.Contains(at))) return (block, piece);
        }
        return null;
    }

    bool OnLinkOrScrollBar(Visual source)
    {
        for (var v = source; v is not null && v != this; v = v.GetVisualParent())
            if (v is Control c && c.Classes.Contains(LinkClass) || v is Avalonia.Controls.Primitives.ScrollBar) return true;
        return false;
    }

    /// The place in the text nearest a point of the view: in the text block under it, or the
    /// nearest one (beside a line, between paragraphs); above a block, its start; below, its end.
    Place? PlaceAt(Point p)
    {
        int best = -1;
        Rect box = default;
        double bestY = double.MaxValue, bestX = double.MaxValue;
        for (var i = 0; i < texts.Count; i++)
        {
            var t = texts[i];
            if (!t.IsEffectivelyVisible || t.TranslatePoint(default, this) is not { } origin) continue;
            var r = new Rect(origin, t.Bounds.Size);
            var dy = p.Y < r.Top ? r.Top - p.Y : p.Y > r.Bottom ? p.Y - r.Bottom : 0;
            var dx = p.X < r.Left ? r.Left - p.X : p.X > r.Right ? p.X - r.Right : 0;
            if (dy < bestY || dy == bestY && dx < bestX) (best, box, bestY, bestX) = (i, r, dy, dx);
        }
        if (best < 0) return null;
        var text = texts[best];
        var length = Length(best);
        if (p.Y < box.Top) return new Place(best, 0);
        if (p.Y > box.Bottom) return new Place(best, length);
        var hit = text.TextLayout.HitTestPoint(p - box.Position - new Point(text.Padding.Left, text.Padding.Top));
        return new Place(best, Math.Clamp(hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength, 0, length));
    }

    int Length(int block) => pieces[texts[block]] is { Count: > 0 } list ? list[^1].Start + list[^1].Length : 0;

    (Place From, Place To)? Range() =>
        anchor is { } a && caret is { } c && a.CompareTo(c) != 0 ? (a.CompareTo(c) < 0 ? (a, c) : (c, a)) : null;

    /// The selection, shown on each text block it runs through.
    void Show()
    {
        var range = Range();
        for (var i = 0; i < texts.Count; i++)
        {
            var (start, end) = range is var (from, to) && i >= from.Block && i <= to.Block
                ? (i == from.Block ? from.At : 0, i == to.Block ? to.At : Length(i))
                : (0, 0);
            texts[i].SelectionStart = start;
            texts[i].SelectionEnd = end;
        }
    }

    public void SelectAll()
    {
        if (texts.Count == 0) return;
        anchor = new Place(0, 0);
        caret = new Place(texts.Count - 1, Length(texts.Count - 1));
        Show();
    }

    /// Where what is selected is in the Markdown; null for nothing.
    public (int Start, int End)? SelectedRange()
    {
        if (Range() is not var (from, to)) return null;
        // from the piece that starts there, to the one that ends there: not into the markup between two
        var start = pieces[texts[from.Block]].FirstOrDefault(p => p.Start + p.Length > from.At) ?? pieces[texts[from.Block]][^1];
        var end = pieces[texts[to.Block]].LastOrDefault(p => p.Start < to.At) ?? pieces[texts[to.Block]][0];
        return (start.Exact ? start.Source + Math.Clamp(from.At - start.Start, 0, start.Length) : start.Source,
            to.At <= end.Start ? end.Source : end.Exact ? end.Source + Math.Clamp(to.At - end.Start, 0, end.Length) : end.SourceEnd);
    }

    /// The selected text as it reads (a link as its words, a line between blocks).
    public string SelectedText()
    {
        if (Range() is not var (from, to)) return "";
        var parts = new List<string>();
        for (var i = from.Block; i <= to.Block; i++)
        {
            var (start, end) = (i == from.Block ? from.At : 0, i == to.Block ? to.At : Length(i));
            var part = new System.Text.StringBuilder();
            foreach (var piece in pieces[texts[i]])
            {
                var s = Math.Max(start, piece.Start);
                var e = Math.Min(end, piece.Start + piece.Length);
                if (s >= e) continue;
                part.Append(piece.Text.Length == piece.Length ? piece.Text.AsSpan(s - piece.Start, e - s) : piece.Text);
            }
            parts.Add(part.ToString());
        }
        return string.Join(Environment.NewLine, parts);
    }

    // called from async void handlers: an exception here would end the app, and the clipboard
    // can be held by another program (COMException), so the copy simply does not happen then
    async Task CopyAsync()
    {
        var text = SelectedText();
        if (text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
        if (e.Key == Key.A)
        {
            e.Handled = true;
            SelectAll();
        }
        else if (e.Key == Key.C)
        {
            e.Handled = true;
            await CopyAsync();
        }
    }

    static int Map(List<Piece> list, int at)
    {
        var piece = list.LastOrDefault(p => p.Start <= at) ?? list[0];
        if (!piece.Exact) return piece.Source;
        return piece.Source + Math.Clamp(at - piece.Start, 0, piece.Length);
    }

    internal static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    // colors follow the theme as it changes
    T Themed<T>(T target, string key, AvaloniaProperty? property = null) where T : AvaloniaObject
    {
        property ??= target is TextElement ? TextElement.ForegroundProperty : TextBlock.ForegroundProperty;
        target.Bind(property, this.GetResourceObservable(key));
        return target;
    }
}

/// Where the user clicked: the place in the Markdown text, and how far down its line is in the view.
public sealed class EditAtEventArgs(RoutedEvent routedEvent, int offset, double y) : RoutedEventArgs(routedEvent)
{
    public int Offset { get; } = offset;
    public double Y { get; } = y;
}
