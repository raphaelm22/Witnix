using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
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
/// The text can be selected and copied; links open in the browser.
public sealed class MarkdownView : StackPanel
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();

    public MarkdownView() => Spacing = 8;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty) Render();
    }

    void Render()
    {
        Children.Clear();
        var doc = Markdig.Markdown.Parse(Markdown ?? "", Pipeline);
        foreach (var block in doc) Children.Add(Block(block, 0));
    }

    Control Block(Block block, int depth) => block switch
    {
        HeadingBlock h => Text(h.Inline, size: h.Level switch { 1 => 20, 2 => 17, 3 => 15, _ => 14 }, weight: FontWeight.SemiBold, top: depth == 0 ? 4 : 0),
        ParagraphBlock p when AgentHeading(p) is { } title => AgentTitle(title, p),
        ParagraphBlock p => Text(p.Inline),
        ListBlock l => List(l, depth),
        QuoteBlock q => Quote(q, depth),
        FencedCodeBlock or CodeBlock => Code(string.Join('\n', ((LeafBlock)block).Lines.Lines.Take(((LeafBlock)block).Lines.Count).Select(l => l.ToString()))),
        ThematicBreakBlock => Rule(),
        Table t => TableGrid(t),
        HtmlBlock html => Plain(string.Join('\n', html.Lines.Lines.Take(html.Lines.Count).Select(l => l.ToString()))),
        ContainerBlock c => Stack(c, depth),
        LeafBlock leaf when leaf.Inline is { } inline => Text(inline),
        _ => new Control(),
    };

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

    Control Code(string code) => Themed(new Border
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8),
        Child = new SelectableTextBlock { Text = code.TrimEnd('\n'), FontFamily = Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap },
    }, "SurfaceHover", Border.BackgroundProperty);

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
                var border = Themed(new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 4, 14, 4), Child = content }, "Hairline", Border.BorderBrushProperty);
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
        panel.Children.Add(Themed(new SelectableTextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, "TextMuted"));
        if (p.Inline!.FirstChild!.NextSibling is LineBreakInline { NextSibling: not null } br)
        {
            var rest = Text(null);
            for (var i = br.NextSibling; i is not null; i = i.NextSibling) Add(rest.Inlines!, i, rest);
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
        if (inline is not null) Add(block.Inlines!, inline, block);
        return block;
    }

    void Add(InlineCollection target, ContainerInline container, Control owner)
    {
        foreach (var inline in container) Add(target, inline, owner);
    }

    void Add(InlineCollection target, MdInline inline, Control owner)
    {
        switch (inline)
        {
            case TaskList:
                break; // shown as the item's box
            case LiteralInline l:
                target.Add(new Run(l.Content.ToString()));
                break;
            case LineBreakInline:
                target.Add(new LineBreak());
                break;
            case CodeInline c:
                var code = Themed(new TextBlock { Text = c.Content, FontFamily = Mono, FontSize = 12.5 }, "Text");
                target.Add(Boxed(Themed(new Border { Child = code, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 0) }, "SurfaceHover", Border.BackgroundProperty), 12.5, owner));
                break;
            case EmphasisInline e:
                var span = new Span();
                if (e.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (e.DelimiterCount >= 2) span.FontWeight = FontWeight.SemiBold;
                else span.FontStyle = FontStyle.Italic;
                Add(span.Inlines, e, owner);
                target.Add(span);
                break;
            case AutolinkInline a:
                target.Add(Link(a.Url, a.Url, owner));
                break;
            case LinkInline link:
                var text = string.Concat(link.Descendants<LiteralInline>().Select(x => x.Content.ToString()));
                target.Add(Link(text.Length > 0 ? text : link.Url ?? "", link.Url, owner));
                break;
            case HtmlInline h:
                target.Add(new Run(h.Tag));
                break;
            case ContainerInline c:
                Add(target, c, owner);
                break;
        }
    }

    Avalonia.Controls.Documents.Inline Link(string text, string? url, Control owner)
    {
        var size = (owner as TextBlock)?.FontSize ?? 14;
        var label = Themed(new TextBlock { Text = text, FontSize = size, TextDecorations = TextDecorations.Underline, Cursor = new Cursor(StandardCursorType.Hand) }, "Accent");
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

    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    // colors follow the theme as it changes
    T Themed<T>(T target, string key, AvaloniaProperty? property = null) where T : AvaloniaObject
    {
        property ??= target is TextElement ? TextElement.ForegroundProperty : TextBlock.ForegroundProperty;
        target.Bind(property, this.GetResourceObservable(key));
        return target;
    }
}
