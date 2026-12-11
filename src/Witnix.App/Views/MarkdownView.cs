using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdInline = Markdig.Syntax.Inlines.Inline;

namespace Witnix.App.Views;

/// Notes shown as Markdown: headings, emphasis, lists (task lists too), quotes, code, tables,
/// links and rules. A line break is a line break, as people write notes. A line framed by
/// "──" (the heading of what an AI agent added) shows as a small section title over a rule.
/// Links open in the browser; a click elsewhere (not a drag, which selects) raises EditAt
/// with the place in the Markdown text that was clicked, to type there.
public sealed class MarkdownView : StackPanel
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    /// Where relative image paths start (the recording's folder); an image outside it is not shown.
    public static readonly StyledProperty<string?> BaseDirectoryProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(BaseDirectory));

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

    /// Where in the Markdown a control's content starts (a bullet, a rule, a block).
    readonly Dictionary<Control, int> origins = [];

    /// A piece of a text block's text and where it is in the Markdown; exact when it is the
    /// same characters there, so any one of them maps.
    sealed record Piece(int Start, int Length, int Source, bool Exact);

    /// What one text block is being built from: its pieces, and the length of its text so far.
    sealed class Built(SelectableTextBlock block)
    {
        public readonly SelectableTextBlock Block = block;
        public readonly List<Piece> Pieces = [];
        public int Length;

        public void Add(int length, int source, bool exact)
        {
            Pieces.Add(new Piece(Length, length, source, exact));
            Length += length;
        }
    }

    readonly Dictionary<SelectableTextBlock, List<Piece>> pieces = [];

    public MarkdownView()
    {
        Spacing = 8;
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == BaseDirectoryProperty) Render();
    }

    void Render()
    {
        Children.Clear();
        origins.Clear();
        pieces.Clear();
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
            HtmlBlock html => Plain(string.Join('\n', html.Lines.Lines.Take(html.Lines.Count).Select(l => l.ToString()))),
            ContainerBlock c => Stack(c, depth),
            LeafBlock leaf when leaf.Inline is { } inline => Text(inline),
            _ => new Control(),
        };
        origins.TryAdd(control, block.Span.Start);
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
            origins.TryAdd(shown, image.Span.Start);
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
            origins[bullet] = item.Span.Start;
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
            if (i > 0) AddBreak(text.Inlines!, built);
            var line = lines[i].Slice.ToString();
            text.Inlines!.Add(new Run(line));
            built.Add(line.Length, lines[i].Position, exact: true);
        }
        pieces[text] = built.Pieces;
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
                origins[content] = cell.Span.Start;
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
        var line = literal.Content.ToString().Trim();
        return line.Length > 4 && line.StartsWith("──", StringComparison.Ordinal) && line.EndsWith("──", StringComparison.Ordinal)
            ? line.Trim('─', ' ') : null;
    }

    /// The title over a rule, then the rest of the paragraph (the block's first lines).
    Control AgentTitle(string title, ParagraphBlock p)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(Rule());
        var heading = Themed(new SelectableTextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, "TextMuted");
        origins[heading] = p.Span.Start;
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
            pieces[rest] = built.Pieces;
            origins[rest] = br.NextSibling!.Span.Start;
            panel.Children.Add(rest);
        }
        return panel;
    }

    SelectableTextBlock Plain(string text) =>
        Themed(new SelectableTextBlock { Text = text, FontSize = 14, LineHeight = 22, TextWrapping = TextWrapping.Wrap }, "Text");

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
            pieces[block] = built.Pieces;
            origins[block] = inline.Span.Start;
        }
        return block;
    }

    // a line break is NewLine in the text block's text
    static void AddBreak(InlineCollection target, Built built)
    {
        target.Add(new LineBreak());
        built.Length += Environment.NewLine.Length;
    }

    void Add(InlineCollection target, MdInline inline, Built built)
    {
        switch (inline)
        {
            case TaskList:
                break; // shown as the item's box
            case LiteralInline l:
                var text = l.Content.ToString();
                target.Add(new Run(text));
                // an escape (\*) or an entity is more characters in the Markdown than shown
                built.Add(text.Length, l.Span.Start, exact: l.Span.Length == text.Length);
                break;
            case LineBreakInline br:
                target.Add(new LineBreak());
                built.Add(Environment.NewLine.Length, br.Span.Start, exact: false);
                break;
            case CodeInline c:
                var code = Themed(new TextBlock { Text = c.Content, FontFamily = Mono, FontSize = 12.5 }, "Text");
                target.Add(Boxed(Themed(new Border { Child = code, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0) }, "SurfaceHover", Border.BackgroundProperty), 12.5, built.Block));
                built.Add(1, c.Span.Start, exact: false);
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
                built.Add(1, a.Span.Start, exact: false);
                break;
            case LinkInline link:
                var label = string.Concat(link.Descendants<LiteralInline>().Select(x => x.Content.ToString()));
                target.Add(Link(label.Length > 0 ? label : link.Url ?? "", link.Url, built.Block));
                built.Add(1, link.Span.Start, exact: false);
                break;
            case HtmlInline h:
                target.Add(new Run(h.Tag));
                built.Add(h.Tag.Length, h.Span.Start, exact: h.Span.Length == h.Tag.Length);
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

    // a click, not a drag (that selects text to copy) nor a link (that opens it)
    Point? pressedAt;

    void OnPressed(object? sender, PointerPressedEventArgs e) =>
        pressedAt = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1 ? e.GetPosition(this) : null;

    void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (pressedAt is not { } from) return;
        pressedAt = null;
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        var to = e.GetPosition(this);
        if (Math.Abs(to.X - from.X) > 4 || Math.Abs(to.Y - from.Y) > 4) return;
        if (e.Source is not Visual source || OffsetAt(source, e) is not { } offset) return;
        RaiseEvent(new EditAtEventArgs(EditAtEvent, offset));
    }

    /// The place in the Markdown under the pointer: in a text, the character clicked; anywhere
    /// else, where the thing clicked starts.
    int? OffsetAt(Visual source, PointerEventArgs e)
    {
        for (var v = source; v is not null && v != this; v = v.GetVisualParent())
        {
            if (v is Control { } link && link.Classes.Contains(LinkClass)) return null;
            if (v is SelectableTextBlock text && pieces.TryGetValue(text, out var list) && list.Count > 0)
            {
                var hit = text.TextLayout.HitTestPoint(e.GetPosition(text) - new Point(text.Padding.Left, text.Padding.Top));
                var at = hit.CharacterHit.FirstCharacterIndex + hit.CharacterHit.TrailingLength;
                return Map(list, at);
            }
            if (v is Control c && origins.TryGetValue(c, out var start)) return start;
        }
        return Markdown?.Length;
    }

    static int Map(List<Piece> list, int at)
    {
        var piece = list.LastOrDefault(p => p.Start <= at) ?? list[0];
        if (!piece.Exact) return piece.Source;
        return piece.Source + Math.Clamp(at - piece.Start, 0, piece.Length);
    }

    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    // colors follow the theme as it changes
    T Themed<T>(T target, string key, AvaloniaProperty? property = null) where T : AvaloniaObject
    {
        property ??= target is TextElement ? TextElement.ForegroundProperty : TextBlock.ForegroundProperty;
        target.Bind(property, this.GetResourceObservable(key));
        return target;
    }
}

/// Where in the Markdown text the user clicked.
public sealed class EditAtEventArgs(RoutedEvent routedEvent, int offset) : RoutedEventArgs(routedEvent)
{
    public int Offset { get; } = offset;
}
