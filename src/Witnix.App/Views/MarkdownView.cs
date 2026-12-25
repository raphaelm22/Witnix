using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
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
/// with the place in the Markdown text nearest it, to type there: NotesEditor takes the view's
/// place, so all is laid out as the editor (Mavalonia) does it, and the text stays where it is.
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

    // the editor's measures: the lines are as high as the font makes them, and these are around the blocks
    const double TextSize = 15, CodeSize = 0.93, Gap = TextSize, GapOverHeading = TextSize * 1.5, GapInList = 3 * Scale, Indent = 24 * Scale, GapAfterMarker = 5 * Scale, Scale = TextSize / 14;

    /// A piece of a text block's text, what it copies as, and where it is in the Markdown, from
    /// Source to SourceEnd; exact when it is the same characters there, so any one of them maps.
    /// A time that plays has its place in the audio, a link where it leads.
    sealed record Piece(int Start, int Length, int Source, int SourceEnd, bool Exact, string Text, double? Seconds = null, Uri? Link = null, Run? Run = null);

    /// What one text block is being built from: its pieces, and the length of its text so far.
    sealed class Built(SelectableTextBlock block)
    {
        public readonly SelectableTextBlock Block = block;
        public readonly List<Piece> Pieces = [];
        public int Length;

        /// Inside a link: where it leads, when that is a place to open.
        public bool InLink;
        public Uri? Link;

        public void Add(int length, int source, int sourceEnd, bool exact, string text, double? seconds = null, Run? run = null)
        {
            Pieces.Add(new Piece(Length, length, source, sourceEnd, exact, text, seconds, Link, run));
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
        UseLayoutRounding = false; // a fraction of a pixel to a line is a line, down long notes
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
        Light(null);
        Fill(this, Markdig.Markdown.Parse(Markdown ?? "", Pipeline));
    }

    /// The blocks, one under the other.
    T Fill<T>(T panel, ContainerBlock blocks) where T : Panel
    {
        Block? before = null;
        foreach (var block in blocks)
        {
            if (block is LinkReferenceDefinitionGroup) continue;
            var control = Block(block);
            if (before is not null) control.Margin = new Thickness(control.Margin.Left, control.Margin.Top + GapBetween(LastIn(before), FirstIn(block)), control.Margin.Right, control.Margin.Bottom);
            panel.Children.Add(control);
            before = block;
        }
        return panel;
    }

    static double GapBetween(Block before, Block after)
    {
        var item = after as ListItemBlock ?? after.Parent as ListItemBlock;
        if (item is not null && ItemsAround(before) is { Count: > 0 } items && !items.Contains(item)) return GapInList;
        return after is HeadingBlock ? GapOverHeading : Gap;
    }

    static Block FirstIn(Block block) => block is ContainerBlock { Count: > 0 } c and not Table ? FirstIn(c[0]) : block;
    static Block LastIn(Block block) => block is ContainerBlock { Count: > 0 } c and not Table ? LastIn(c[^1]) : block;

    static List<ListItemBlock> ItemsAround(Block block)
    {
        var items = new List<ListItemBlock>();
        for (var b = block; b is not null; b = b.Parent)
            if (b is ListItemBlock item) items.Add(item);
        return items;
    }

    Control Block(Block block) => block switch
    {
        HeadingBlock h => Text(h.Inline, size: h.Level == 1 ? 20 : TextSize, weight: FontWeight.Bold),
        ParagraphBlock p when AgentHeading(p) is { } title => AgentTitle(title, p),
        ParagraphBlock p when ImagesOnly(p) is { Count: > 0 } images => Pictures(images),
        ParagraphBlock { Inline.FirstChild: TaskList task } p => Task(task, p),
        ParagraphBlock p => Text(p.Inline),
        ListBlock l => List(l),
        QuoteBlock q => Quote(q),
        FencedCodeBlock or CodeBlock => Code((LeafBlock)block),
        ThematicBreakBlock => Rule(),
        Table t => TableGrid(t),
        HtmlBlock html => Plain(string.Join('\n', html.Lines.Lines.Take(html.Lines.Count).Select(l => l.ToString())), html.Span),
        ContainerBlock c => Fill(new StackPanel(), c),
        LeafBlock leaf when leaf.Inline is { } inline => Text(inline),
        _ => new Control(),
    };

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
                frame.Classes.Add(PictureClass);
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

    StackPanel List(ListBlock list)
    {
        var panel = new StackPanel();
        var n = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        var bullet = (ItemsAround(list).Count % 3) switch { 0 => "•", 1 => "◦", _ => "▪" };
        ListItemBlock? before = null;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var isTask = item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList }; // it has its box
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto) { MinWidth = Indent }, new ColumnDefinition(1, GridUnitType.Star) } };
            if (before is not null) row.Margin = new Thickness(0, GapBetween(LastIn(before), FirstIn(item)), 0, 0);
            var marker = list.IsOrdered ? $"{n++}{list.OrderedDelimiter}" : isTask ? "" : bullet;
            row.Children.Add(Themed(new TextBlock { Text = marker, FontSize = TextSize, Margin = new Thickness(0, 0, GapAfterMarker, 0), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right }, "TextFaint"));
            var body = Fill(new StackPanel(), item);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            panel.Children.Add(row);
            before = item;
        }
        return panel;
    }

    Grid Task(TaskList task, ParagraphBlock p)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(Themed(new TaskBox(this, task.Checked), task.Checked ? "Accent" : "TextFaint"));
        var text = Text(p.Inline);
        if (task.Checked) // done: there to be found, not to be read again
        {
            Themed(text, "TextFaint");
            text.TextDecorations = TextDecorations.Strikethrough;
        }
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    /// The box of a task and the space after it, as big as the editor's; read aloud as its character.
    sealed class TaskBox : TextBlock
    {
        const double Side = TextSize * 0.9;
        readonly MarkdownView view;
        readonly bool done;

        public TaskBox(MarkdownView view, bool done)
        {
            this.view = view;
            this.done = done;
            Text = done ? "☑" : "☐";
        }

        protected override Type StyleKeyOverride => typeof(TextBlock);

        TextLayout Space() => new(" ", new Typeface(FontFamily), TextSize, null);

        protected override Size MeasureOverride(Size availableSize)
        {
            using var space = Space();
            return new Size(Side + space.WidthIncludingTrailingWhitespace, space.Height);
        }

        protected override void RenderTextLayout(DrawingContext context, Point origin)
        {
            using var space = Space();
            var at = new Point(0, space.Baseline - Side * 0.85);
            var pen = new Pen(Foreground, Side / 11);
            var box = new RoundedRect(new Rect(at, new Size(Side, Side)).Deflate(Side / 22), Side / 4);
            context.DrawRectangle(done ? Foreground : null, pen, box);
            if (!done) return;
            pen = new Pen(view.Brush("OnAccent"), Side / 9, lineCap: PenLineCap.Round);
            context.DrawLine(pen, Inside(0.26, 0.52), Inside(0.44, 0.70));
            context.DrawLine(pen, Inside(0.44, 0.70), Inside(0.76, 0.30));

            Point Inside(double x, double y) => at + new Point(Side * x, Side * y);
        }
    }

    Border Quote(QuoteBlock q) => Themed(new Border
    {
        Margin = new Thickness(2 * Scale, 0, 0, 0),
        BorderThickness = new Thickness(3 * Scale, 0, 0, 0),
        Padding = new Thickness(11 * Scale, 0, 0, 0),
        Child = Fill(new StackPanel(), q),
    }, "HairlineStrong", Border.BorderBrushProperty);

    /// A code block, a line of the text for each line of the Markdown.
    Control Code(LeafBlock code)
    {
        var text = new SelectableTextBlock { FontFamily = Mono, FontSize = TextSize, TextWrapping = TextWrapping.Wrap }; // its lines are as high as the text's
        var built = new Built(text);
        var lines = code.Lines.Lines.Take(code.Lines.Count).ToList();
        while (lines.Count > 0 && lines[^1].Slice.Length == 0) lines.RemoveAt(lines.Count - 1);
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) AddBreak(text.Inlines!, built, lines[i - 1].Position + lines[i - 1].Slice.Length);
            var line = lines[i].Slice.ToString();
            text.Inlines!.Add(new Run(line) { FontSize = TextSize * CodeSize });
            built.Add(line.Length, lines[i].Position, lines[i].Position + line.Length, exact: true, line);
        }
        Register(text, built.Pieces);
        return Themed(new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(8 * Scale), Child = text }, "SurfaceHover", Border.BackgroundProperty);
    }

    /// A line in the middle of an empty line of text.
    Panel Rule() => new()
    {
        Children = { EmptyLine(), Themed(new Border { Height = 1, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, "HairlineStrong", Border.BackgroundProperty) },
    };

    /// As high as a line of text, with nothing to see or to read aloud.
    static TextBlock EmptyLine()
    {
        var line = new TextBlock { Text = "\u200B", FontSize = TextSize };
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(line, Avalonia.Automation.AccessibilityView.Raw);
        return line;
    }

    TablePanel TableGrid(Table table)
    {
        var panel = new TablePanel();
        foreach (var (r, row) in table.OfType<TableRow>().Index())
            foreach (var (c, cell) in row.OfType<TableCell>().Index())
            {
                var content = new StackPanel();
                foreach (var b in cell) content.Children.Add(b is ParagraphBlock p ? Text(p.Inline, weight: row.IsHeader ? FontWeight.Bold : FontWeight.Normal) : Block(b));
                if (cell.Count == 0) content.Children.Add(EmptyLine());
                // each border is over the one of the cell before: see TablePanel
                var border = Themed(new Border { BorderThickness = new Thickness(1), Padding = new Thickness(9 * Scale - 1, 4 * Scale - 1, 9 * Scale, 4 * Scale), Child = content }, "HairlineStrong", Border.BorderBrushProperty);
                if (row.IsHeader) Themed(border, "SurfaceHover", Border.BackgroundProperty);
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                panel.Children.Add(border);
            }
        return panel;
    }

    /// The cells of a table by their Grid.Row and Grid.Column: a column is as wide as its widest
    /// cell or, where they do not all fit, the wider ones are as wide as each other. A cell goes
    /// one pixel into the next, so that there is one line between them.
    sealed class TablePanel : Panel
    {
        double[] widths = [], heights = [];

        protected override Size MeasureOverride(Size availableSize)
        {
            widths = new double[Children.Count == 0 ? 0 : Children.Max(Grid.GetColumn) + 1];
            heights = new double[Children.Count == 0 ? 0 : Children.Max(Grid.GetRow) + 1];
            foreach (var cell in Children)
            {
                cell.Measure(Size.Infinity);
                widths[Grid.GetColumn(cell)] = Math.Max(widths[Grid.GetColumn(cell)], cell.DesiredSize.Width);
            }
            var left = availableSize.Width;
            foreach (var (i, width) in widths.Order().Index())
            {
                var share = Math.Max(0, left / (widths.Length - i));
                if (width > share)
                {
                    widths = [.. widths.Select(w => Math.Min(w, share))];
                    break;
                }
                left -= width;
            }
            foreach (var cell in Children)
            {
                cell.Measure(new Size(widths[Grid.GetColumn(cell)] + 1, double.PositiveInfinity));
                heights[Grid.GetRow(cell)] = Math.Max(heights[Grid.GetRow(cell)], cell.DesiredSize.Height - 1);
            }
            return new Size(widths.Sum(), heights.Sum());
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (var cell in Children)
            {
                var (r, c) = (Grid.GetRow(cell), Grid.GetColumn(cell));
                cell.Arrange(new Rect(widths.Take(c).Sum(), heights.Take(r).Sum(), widths[c] + 1, heights[r] + 1));
            }
            return finalSize;
        }
    }

    /// "── Summary · Claude Code · 2026-12-08 11:40 ──": the title between the frames.
    static string? AgentHeading(ParagraphBlock p)
    {
        if (p.Inline?.FirstChild is not LiteralInline { NextSibling: null or LineBreakInline } literal) return null; // the heading is its own line
        return MeetingNotes.TitleIn(literal.Content.ToString());
    }

    /// The title over a rule, then the rest of the paragraph (the block's first lines). The title
    /// takes the room of its line as it is written, which the editor shows; the rule, that of the gap over it.
    StackPanel AgentTitle(string title, ParagraphBlock p)
    {
        var panel = new StackPanel();
        LastAdded = panel;
        var written = new TextBlock { Text = ((LiteralInline)p.Inline!.FirstChild!).Content.ToString(), FontSize = TextSize, TextWrapping = TextWrapping.Wrap, Opacity = 0, IsHitTestVisible = false };
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(written, Avalonia.Automation.AccessibilityView.Raw);
        var heading = Themed(new SelectableTextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) }, "TextMuted");
        Register(heading, [new Piece(0, title.Length, p.Span.Start, p.Inline!.FirstChild!.Span.End + 1, false, title)]);
        var shown = new StackPanel { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom, Children = { heading } };
        if (p.Parent is not MarkdownDocument notes || notes[0] != p)
            shown.Children.Insert(0, Themed(new Border { Height = 1, Margin = new Thickness(0, -7, 0, 6) }, "HairlineStrong", Border.BackgroundProperty));
        panel.Children.Add(new Panel { Children = { written, shown } });
        if (p.Inline!.FirstChild!.NextSibling is LineBreakInline { NextSibling: not null } br)
        {
            if (ImagesFrom(br.NextSibling) is { Count: > 0 } images)
            {
                var pictures = Pictures(images); // a screenshot: the block is a title over its picture
                pictures.Margin = new Thickness(0, 8, 0, 0);
                panel.Children.Add(pictures);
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
        var block = Themed(new SelectableTextBlock { Text = text, FontFamily = Mono, FontSize = TextSize * CodeSize, TextWrapping = TextWrapping.Wrap }, "TextFaint");
        Register(block, [new Piece(0, text.Length, source.Start, source.End + 1, false, text)]);
        return block;
    }

    /// Text with the times in it that play each on a chip, which takes no room of its own: the
    /// letters stay where the editor has them.
    sealed class TimedText(MarkdownView view) : SelectableTextBlock
    {
        static readonly Thickness around = new(2, 0);

        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        protected override void RenderTextLayout(DrawingContext context, Point origin)
        {
            foreach (var piece in view.pieces.GetValueOrDefault(this) ?? [])
            {
                if (piece.Seconds is null) continue;
                var fill = view.Brush(view.IsLit(this, piece) ? "Accent" : "AccentSoft");
                foreach (var r in TextLayout.HitTestTextRange(piece.Start, piece.Length))
                    context.DrawRectangle(fill, null, new RoundedRect(r.Translate(origin).Inflate(around), 4));
            }
            base.RenderTextLayout(context, origin);
        }
    }

    IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) ? found as IBrush : null;

    /// The time under the pointer, or the one just gone to.
    bool IsLit(SelectableTextBlock block, Piece piece) => lit?.Piece == piece && lit?.Block == block || hovered?.Piece == piece && hovered?.Block == block;

    (SelectableTextBlock Block, Piece Piece)? lit;
    IDisposable? unlight;

    /// Where the notes say a time comes into sight, and its chip lights up for a moment.
    public void ShowTime(double seconds)
    {
        foreach (var block in texts)
            foreach (var piece in pieces[block])
            {
                if (piece.Seconds != seconds) continue;
                Light((block, piece));
                unlight = DispatcherTimer.RunOnce(() => Light(null), TimeSpan.FromSeconds(1.6));
                if (Parent is not ScrollViewer scroll || block.TranslatePoint(block.TextLayout.HitTestTextPosition(piece.Start).TopLeft, scroll) is not { } at) return;
                const double edge = 24;
                if (at.Y < edge || at.Y + TextSize > scroll.Viewport.Height - edge) Theming.Motion.ScrollTo(scroll, scroll.Offset.Y + at.Y - scroll.Viewport.Height / 3);
                return;
            }
    }

    void Light((SelectableTextBlock Block, Piece Piece)? time)
    {
        unlight?.Dispose();
        unlight = null;
        var was = lit;
        lit = time;
        if (was is { } old) Paint(old.Block, old.Piece);
        if (lit is { } now) Paint(now.Block, now.Piece);
    }

    /// A time's letters over its chip, lit or not.
    void Paint(SelectableTextBlock block, Piece piece)
    {
        if (piece.Run is not { } run) return;
        Themed(run, IsLit(block, piece) ? "OnAccent" : "Accent");
        block.InvalidateVisual();
    }

    SelectableTextBlock Text(ContainerInline? inline, double size = TextSize, FontWeight? weight = null)
    {
        var block = Themed<SelectableTextBlock>(new TimedText(this) { FontSize = size, FontWeight = weight ?? FontWeight.Normal, TextWrapping = TextWrapping.Wrap }, "Text");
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
                var source = l.Span.Start;
                if (l.PreviousSibling is TaskList && text.StartsWith(' ')) // the box has the space after it
                {
                    text = text[1..];
                    source++;
                }
                var done = 0;
                foreach (var time in built.InLink ? [] : FindTimes?.Invoke(text) ?? [])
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
                    built.Add(part.Length, source + (exact ? from : 0), exact ? source + to : l.Span.End + 1, exact, part, seconds, seconds is null ? null : run);
                }
            case LineBreakInline br:
                target.Add(new LineBreak());
                built.Add(Environment.NewLine.Length, br.Span.Start, br.Span.End + 1, exact: false, Environment.NewLine);
                break;
            case CodeInline c:
                var code = Themed(new Run(c.Content) { FontFamily = Mono, FontSize = built.Block.FontSize * CodeSize }, "SurfaceHover", TextElement.BackgroundProperty);
                target.Add(code);
                var isAsWritten = c.Span.Length == c.Content.Length + 2 * c.DelimiterCount;
                var ticks = isAsWritten ? c.DelimiterCount : 0;
                built.Add(c.Content.Length, c.Span.Start + ticks, c.Span.End + 1 - ticks, isAsWritten, c.Content);
                break;
            case EmphasisInline e:
                var span = new Span();
                if (e.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (e.DelimiterCount >= 2) span.FontWeight = FontWeight.Bold;
                else span.FontStyle = FontStyle.Italic;
                foreach (var child in e) Add(span.Inlines, child, built);
                target.Add(span);
                break;
            case AutolinkInline a:
                AddLink(a.Url, into =>
                {
                    into.Add(new Run(a.Url));
                    built.Add(a.Url.Length, a.Span.Start, a.Span.End + 1, exact: false, a.Url);
                });
                break;
            case LinkInline link:
                AddLink(link.Url, into =>
                {
                    var from = built.Length;
                    foreach (var child in link) Add(into, child, built);
                    if (built.Length > from || link.Url is not { Length: > 0 } url) return;
                    into.Add(new Run(url));
                    built.Add(url.Length, link.Span.Start, link.Span.End + 1, exact: false, url);
                });
                break;

                void AddLink(string? url, Action<InlineCollection> addTo)
                {
                    var shown = Themed(new Span { TextDecorations = TextDecorations.Underline }, "Accent");
                    var (wasIn, was) = (built.InLink, built.Link);
                    built.InLink = true;
                    built.Link = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri : null;
                    addTo(shown.Inlines);
                    (built.InLink, built.Link) = (wasIn, was);
                    target.Add(shown);
                }
            case HtmlInline h:
                target.Add(Themed(new Run(h.Tag) { FontFamily = Mono, FontSize = built.Block.FontSize * CodeSize }, "TextFaint"));
                built.Add(h.Tag.Length, h.Span.Start, h.Span.End + 1, exact: h.Span.Length == h.Tag.Length, h.Tag);
                break;
            case ContainerInline c:
                foreach (var child in c) Add(target, child, built);
                break;
        }
    }

    const string PictureClass = "md-picture";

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
        if (!point.Properties.IsLeftButtonPressed || e.Source is not Visual source || OnPicture(source)) return;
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
            Hover(ActsAt(e.GetPosition(this)));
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
        // a click: no selection, and the time there plays, the link opens, or the text at that place, to type there
        anchor = caret = null;
        Show();
        if (ActsAt(from) is { } hit)
        {
            if (hit.Piece.Seconds is { } seconds) PlayTime?.Execute(seconds);
            else if (hit.Piece.Link is { } uri) _ = OpenLink?.Invoke(uri) ?? TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(uri);
            return;
        }
        var line = texts[at.Block].TextLayout.HitTestTextPosition(at.At).Center + new Point(0, texts[at.Block].Padding.Top);
        RaiseEvent(new EditAtEventArgs(EditAtEvent, Map(pieces[texts[at.Block]], at.At), texts[at.Block].TranslatePoint(line, this)?.Y ?? from.Y));
    }

    static readonly Cursor Hand = new(StandardCursorType.Hand);

    // the time or the link under the pointer: a hand and a tip
    (SelectableTextBlock Block, Piece Piece)? hovered;

    void Hover((SelectableTextBlock Block, Piece Piece)? over)
    {
        if (over == hovered) return;
        if (hovered is { } old && old.Block != over?.Block)
        {
            old.Block.ClearValue(CursorProperty);
            ToolTip.SetTip(old.Block, null);
        }
        var was = hovered;
        hovered = over;
        if (was is { } left) Paint(left.Block, left.Piece);
        if (over is not var (block, piece)) return;
        Paint(block, piece);
        block.Cursor = Hand;
        ToolTip.SetTip(block, piece.Link is { } link ? link.ToString() : Tr.Format("notes.time.tip", piece.Text));
    }

    /// The time that plays, or the link that opens, right under a point of the view (not the nearest one).
    (SelectableTextBlock Block, Piece Piece)? ActsAt(Point p)
    {
        foreach (var block in texts)
        {
            if (!block.IsEffectivelyVisible || block.TranslatePoint(default, this) is not { } origin || !new Rect(origin, block.Bounds.Size).Contains(p)) continue;
            var at = p - origin - new Point(block.Padding.Left, block.Padding.Top);
            foreach (var piece in pieces[block])
                if ((piece.Seconds is not null || piece.Link is not null) && block.TextLayout.HitTestTextRange(piece.Start, piece.Length).Any(r => r.Contains(at))) return (block, piece);
        }
        return null;
    }

    /// The tests put here one that opens nothing.
    internal Func<Uri, Task<bool>>? OpenLink { get; set; }

    static bool OnPicture(Visual source)
    {
        for (var v = source; v is not null and not MarkdownView; v = v.GetVisualParent())
            if (v is Control c && c.Classes.Contains(PictureClass)) return true;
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
