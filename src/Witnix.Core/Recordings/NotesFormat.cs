using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Witnix.Core.Recordings;

public enum NoteStyle { Text, Title, Subtitle }

public enum NoteList { Bullets, Numbers, Tasks }

/// What the lines selected in the notes are, for the formatting bar to show. A null Style is a
/// mix; without CanFormat there is only what has no style (code, a table, a rule).
public sealed record NotesFormatState(bool CanFormat, NoteStyle? Style, bool Bullets, bool Numbers, bool Tasks, bool Quote);

/// A piece of the notes to replace. Edits come in the order of the text and do not overlap.
public readonly record struct TextEdit(int Start, int Length, string Text);

/// A link of the notes: where it is, its words as Markdown and as they read, and its address.
public sealed record NotesLink(int Start, int Length, string Label, string Text, string Url);

/// Text of the notes that leads somewhere though it is not written as a link: an address, or a
/// time, which has its place in the audio.
public readonly record struct NotesTextLink(int Start, int Length, string Url, double? Seconds = null);

/// The line over what was added to the notes ("── Summary · Claude Code · 2026-12-08 11:40 ──"),
/// and its words without the frame.
public readonly record struct NotesTitle(int Start, int Length, string Text);

/// A task: where its box is ("[x]"), and the text after it.
public readonly record struct NotesTask(int Box, int Start, int Length, bool Done, bool Numbered);

/// What the formatting bar does to the notes' Markdown, a line at a time: people write notes in
/// lines, whether a blank one parts them or not. A line is one thing: a title is in no list. The
/// lines around it stay what they are, which can take a blank line, as text right after a list
/// item would become part of it, or less indentation, as an item can not be inside a paragraph.
/// Bold, italics and the like are the editor's own.
public static partial class NotesFormat
{
    // as the editor reads the notes: no heading by underlining, no code by indenting
    static readonly MarkdownPipeline Pipeline = MakePipeline();

    static MarkdownPipeline MakePipeline()
    {
        var builder = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).UsePreciseSourceLocation();
        builder.BlockParsers.Find<Markdig.Parsers.ParagraphBlockParser>()!.ParseSetextHeadings = false;
        builder.BlockParsers.TryRemove<Markdig.Parsers.IndentedCodeBlockParser>();
        return builder.Build();
    }

    enum Kind { Text, Heading, Item, Rule, Table, Html, Code }

    /// A line: "&gt; " for each quote it is in, spaces, then what it is, then its content.
    sealed class Line
    {
        public int Start, End, Next;     // the text is [Start, End), the next line starts at Next
        public string Quotes = "";       // the quotes' marks, as written
        public int Quoted;               // how many quotes
        public int Indent;               // spaces after them
        public string Between = "";      // containers inside a list item on the same line ("- > "), left alone
        public string Marker = "";       // "- ", "1. "
        public string Box = "";          // "[ ] "
        public string Marks = "";        // "## "
        public int Content;              // where its content starts
        public Kind Kind;
        public bool InList;              // some list has it
        public bool Fixed;               // has no style: code, a table, a rule, an added block's title
        public bool Blank;
        public int ItemEnd;              // the last line of the item that starts here

        // what it becomes
        public int NewIndent;
        public string NewQuotes = "", NewMarker = "", NewBox = "", NewMarks = "";
        public Kind NewKind;
        public bool Removed, BlankBefore;
        public bool NewInItem;           // an item, or text that goes on with one

        public int ContentColumn => Indent + Marker.Length;
        public int NewContentColumn => NewIndent + NewMarker.Length;
        public int NewQuoted => NewQuotes.Count(c => c == '>');
        public bool Numbered => Marker.Length > 0 && char.IsAsciiDigit(Marker[0]);
        public bool NewNumbered => NewMarker.Length > 0 && char.IsAsciiDigit(NewMarker[0]);
        public int Level => Marks.TrimEnd().Length;
        public string Prefix => Quotes + new string(' ', Indent) + Between + Marker + Box + Marks;
        public string NewPrefix => NewQuotes + new string(' ', NewIndent) + Between + NewMarker + NewBox + NewMarks;
        public bool Empty => Content >= End;
    }

    [GeneratedRegex(@"\G(?:[-*+]|\d{1,9}[.)])(?:[ \t]{1,4}(?![ \t])|[ \t]|(?=\r|\n|$))")]
    private static partial Regex MarkerAt();

    [GeneratedRegex(@"\G\[[ xX]\][ \t]")]
    private static partial Regex BoxAt();

    [GeneratedRegex(@"\G#{1,6}(?:[ \t]+|(?=\r|\n|$))")]
    private static partial Regex MarksAt();

    static List<Line> Read(string notes)
    {
        var lines = new List<Line>();
        for (var at = 0; ;)
        {
            var end = notes.AsSpan(at).IndexOfAny('\r', '\n') is var n && n < 0 ? notes.Length : at + n;
            var next = end == notes.Length ? end : notes[end] == '\r' && end + 1 < notes.Length && notes[end + 1] == '\n' ? end + 2 : end + 1;
            lines.Add(new Line { Start = at, End = end, Next = next });
            if (end == notes.Length) break;
            at = next;
        }

        var document = Markdown.Parse(notes, Pipeline);
        int LineOf(int offset)
        {
            int low = 0, high = lines.Count - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (lines[middle].Start <= offset) low = middle;
                else high = middle - 1;
            }
            return low;
        }
        (int First, int Last) LinesOf(Block block) => (LineOf(block.Span.Start), LineOf(Math.Max(block.Span.Start, Math.Min(block.Span.End, notes.Length - 1))));

        var items = new Dictionary<int, int>(); // where a marker is: the last line of its item
        var headings = new HashSet<int>();
        var quoted = new int[lines.Count];
        foreach (var block in document.Descendants<Block>())
        {
            if (block.Span.IsEmpty && block is not HeadingBlock and not ListItemBlock) continue;
            var (first, last) = LinesOf(block);
            switch (block)
            {
                case QuoteBlock:
                    for (var i = first; i <= last; i++) quoted[i]++;
                    break;
                case ListBlock:
                    for (var i = first; i <= last; i++) lines[i].InList = true;
                    break;
                case ListItemBlock item:
                    items[item.Span.Start] = last;
                    break;
                case HeadingBlock heading:
                    headings.Add(heading.Span.Start);
                    break;
                case FencedCodeBlock or Table or HtmlBlock or ThematicBreakBlock:
                    for (var i = first; i <= last; i++)
                    {
                        lines[i].Fixed = true;
                        lines[i].Kind = block switch { Table => Kind.Table, HtmlBlock => Kind.Html, ThematicBreakBlock => Kind.Rule, _ => Kind.Code };
                    }
                    break;
            }
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var at = line.Start;
            var left = quoted[i];
            void Spaces()
            {
                while (at < line.End && notes[at] == ' ') at++;
            }
            // the quotes around everything else, then the lists and what is in them
            for (var from = at; ; from = at)
            {
                Spaces();
                if (left > 0 && at < line.End && notes[at] == '>')
                {
                    left--;
                    at++;
                    line.Quoted++;
                    if (at < line.End && notes[at] == ' ') at++;
                    line.Quotes = notes[line.Start..at];
                    continue;
                }
                line.Indent = at - from;
                break;
            }
            var inner = at;
            while (items.TryGetValue(at, out var last) && MarkerAt().Match(notes, at) is { Success: true } marker)
            {
                line.Between = notes[inner..at];
                line.Marker = marker.Value;
                line.ItemEnd = last;
                line.Kind = Kind.Item;
                at += marker.Length;
                var after = at;
                Spaces();
                if (left > 0 && at < line.End && notes[at] == '>') // "- > a": what is quoted there is left alone
                {
                    line.Fixed = true;
                    break;
                }
                if (!items.ContainsKey(at)) at = after;
            }
            if (line.Kind == Kind.Item && !line.Fixed && BoxAt().Match(notes, at) is { Success: true } box)
            {
                line.Box = box.Value;
                at += box.Length;
            }
            if (headings.Contains(at) && MarksAt().Match(notes, at) is { Success: true } marks)
            {
                line.Marks = marks.Value;
                at += marks.Length;
                if (line.Kind == Kind.Text) line.Kind = Kind.Heading;
            }
            line.Content = at;
            line.Blank = line.Kind == Kind.Text && line.Empty;
            line.Fixed |= MeetingNotes.TitleIn(notes[line.Content..line.End]) is not null;
            (line.NewIndent, line.NewQuotes, line.NewMarker, line.NewBox, line.NewMarks, line.NewKind) =
                (line.Indent, line.Quotes, line.Marker, line.Box, line.Marks, line.Kind);
        }
        return lines;
    }

    /// The lines selected that have a style. The one that a selection only reaches the start of
    /// is not in it, and a blank one only counts alone.
    static List<Line> Selected(List<Line> lines, int start, int end)
    {
        var selected = lines.Where(l => l.Start <= end && l.End >= start).ToList();
        if (selected.Count > 1 && end <= selected[^1].Content) selected.RemoveAt(selected.Count - 1);
        if (selected.Count > 1 && start >= selected[0].End && start > selected[0].Content) selected.RemoveAt(0);
        if (selected.Any(l => !l.Blank)) selected.RemoveAll(l => l.Blank);
        else if (selected.Count > 1) selected.RemoveRange(1, selected.Count - 1);
        selected.RemoveAll(l => l.Fixed);
        return selected;
    }

    static bool Is(Line l, NoteList list) => l.Kind == Kind.Item && list switch
    {
        NoteList.Tasks => l.Box.Length > 0,
        NoteList.Numbers => l.Box.Length == 0 && l.Numbered,
        _ => l.Box.Length == 0 && !l.Numbered,
    };

    static NoteStyle StyleOf(Line l) => l.Level switch { 0 => NoteStyle.Text, 1 => NoteStyle.Title, _ => NoteStyle.Subtitle };

    public static NotesFormatState StateOf(string notes, int start, int end)
    {
        var selected = Selected(Read(notes), start, end);
        if (selected.Count == 0) return new(false, NoteStyle.Text, false, false, false, false);
        var styles = selected.Select(StyleOf).Distinct().ToList();
        return new(true, styles.Count == 1 ? styles[0] : null,
            selected.All(l => Is(l, NoteList.Bullets)), selected.All(l => Is(l, NoteList.Numbers)), selected.All(l => Is(l, NoteList.Tasks)),
            selected.All(l => l.Quoted > 0));
    }

    public static IReadOnlyList<TextEdit> SetStyle(string notes, int start, int end, NoteStyle style)
    {
        var lines = Read(notes);
        var selected = Selected(lines, start, end);
        // "Text" takes a title's marks off, and leaves lists alone
        if (style == NoteStyle.Text) selected.RemoveAll(l => l.Marks.Length == 0);
        foreach (var l in selected)
        {
            l.NewMarks = style switch { NoteStyle.Title => "# ", NoteStyle.Subtitle => "## ", _ => "" };
            if (style == NoteStyle.Text)
            {
                if (l.Kind == Kind.Heading) l.NewKind = Kind.Text;
                continue;
            }
            LeaveTheList(l);
            l.NewKind = Kind.Heading;
        }
        return Edits(notes, lines, selected);
    }

    /// Makes the lines items of the list, or, when all are, text again.
    public static IReadOnlyList<TextEdit> ToggleList(string notes, int start, int end, NoteList list)
    {
        var lines = Read(notes);
        var selected = Selected(lines, start, end);
        if (selected.All(l => Is(l, list)))
        {
            foreach (var l in selected) LeaveTheList(l);
            return Edits(notes, lines, selected);
        }
        foreach (var l in selected)
        {
            l.NewKind = Kind.Item;
            l.NewMarks = "";
            l.NewBox = list != NoteList.Tasks ? "" : l.Box.Length > 0 ? l.Box : "[ ] ";
            // a number is given to it with those before it (Edits)
            l.NewMarker = list == NoteList.Numbers ? l.Numbered ? l.Marker : "1. " : l.Kind == Kind.Item && !l.Numbered ? l.Marker : "- ";
            if (l.NewMarker[^1] is not (' ' or '\t')) l.NewMarker += " "; // an item with nothing in it yet
        }
        // paragraphs, which the editor parts with a blank line, become one list, not a spaced out one
        for (var i = 1; i < selected.Count; i++)
        {
            var (from, to) = (lines.IndexOf(selected[i - 1]), lines.IndexOf(selected[i]));
            if (selected[i - 1].Kind == Kind.Item || selected[i].Kind == Kind.Item || !lines[(from + 1)..to].All(l => l.Blank)) continue;
            foreach (var blank in lines[(from + 1)..to]) blank.Removed = true;
        }
        return Edits(notes, lines, selected, numbers: list == NoteList.Numbers);
    }

    /// Puts the lines in a quote, or, when all are in one, takes them out of it.
    public static IReadOnlyList<TextEdit> ToggleQuote(string notes, int start, int end)
    {
        var lines = Read(notes);
        var selected = Selected(lines, start, end);
        if (selected.Count == 0) return [];
        var quoted = selected.All(l => l.Quoted > 0);
        var column = int.MaxValue; // to the left as in Outdent: at four spaces a quote has code
        // the blank lines between them too, so that it is one quote
        foreach (var l in lines[lines.IndexOf(selected[0])..(lines.IndexOf(selected[^1]) + 1)].Where(l => l.Blank || selected.Contains(l)))
        {
            if (quoted)
            {
                if (l.Quoted == 0) continue;
                var mark = l.Quotes.IndexOf('>');
                l.NewQuotes = l.Quotes[(mark + 1)..] is [' ', ..] rest ? rest[1..] : l.Quotes[(mark + 1)..];
                continue;
            }
            l.NewQuotes = l.Blank && !selected.Contains(l) ? ">" + l.Quotes : "> " + l.Quotes;
            if (l.Quoted > 0 || l.Blank) continue;
            column = Math.Min(column, l.Indent);
            l.NewIndent = l.Indent - column;
        }
        return Edits(notes, lines, selected, moved: !quoted);
    }

    /// Ticks the tasks, or, when all are ticked, unticks them.
    public static IReadOnlyList<TextEdit> ToggleTicks(string notes, int start, int end)
    {
        var tasks = Selected(Read(notes), start, end).Where(l => l.Box.Length > 0).ToList();
        var ticked = tasks.All(l => l.Box[1] != ' ');
        return [.. tasks.Where(l => (l.Box[1] != ' ') == ticked).Select(l => new TextEdit(l.Content - l.Box.Length + 1, 1, ticked ? " " : "x"))];
    }

    /// A line across the notes after the one that <paramref name="at"/> is in, and where to write on after it.
    public static (IReadOnlyList<TextEdit> Edits, int Caret) InsertRule(string notes, int at) => InsertBlock(notes, at, "---");

    /// The same, of any Markdown that stands by itself, not in the code or the table <paramref name="at"/> is in.
    public static (IReadOnlyList<TextEdit> Edits, int Caret) InsertBlock(string notes, int at, string block)
    {
        var lines = Read(notes);
        var i = lines.FindIndex(l => at <= l.End || l == lines[^1]);
        while (lines[i].Fixed && lines[i].Kind is Kind.Code or Kind.Table or Kind.Html && i + 1 < lines.Count && lines[i + 1].Kind == lines[i].Kind) i++;
        var nl = NewLine(notes);
        var line = lines[i];
        var follows = lines.FindIndex(i + 1, l => !l.Blank);
        // what follows in a list can not stay indented: it would be code after the rule
        if (follows > 0) Outdent(lines, follows, lines[follows].Indent);
        var edits = new List<TextEdit>();
        var before = line.Blank ? i > 0 && !lines[i - 1].Blank ? nl : "" : nl + nl;
        var from = line.Blank ? line.Start : line.End;
        var after = follows < 0 ? nl + nl : follows == i + 1 ? nl : "";
        var length = follows < 0 ? notes.Length - from : line.End - from;
        edits.Add(new TextEdit(from, length, before + block + after));
        edits.AddRange(lines.Skip(i + 1).Where(l => l.NewPrefix != l.Prefix).Select(l => new TextEdit(l.Start, l.Prefix.Length, l.NewPrefix)));
        return (edits, follows < 0 ? from + before.Length + block.Length + after.Length : Map(edits, lines[follows].Content));
    }

    /// Where a place in the notes is once the edits are made; one in what an edit replaces is after it.
    public static int Map(IReadOnlyList<TextEdit> edits, int offset)
    {
        var moved = 0;
        foreach (var e in edits)
        {
            if (offset < e.Start) break;
            if (offset < e.Start + e.Length) return e.Start + moved + e.Text.Length;
            moved += e.Text.Length - e.Length;
        }
        return offset + moved;
    }

    public static string Apply(string notes, IReadOnlyList<TextEdit> edits)
    {
        foreach (var e in edits.Reverse()) notes = notes.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
        return notes;
    }

    static string NewLine(string notes) => notes.IndexOf('\n') is var n && n < 0 ? "\n" : n > 0 && notes[n - 1] == '\r' ? "\r\n" : "\n";

    static void LeaveTheList(Line l)
    {
        if (l.Kind != Kind.Item) return;
        l.NewMarker = l.NewBox = "";
        l.NewIndent = 0;
        l.NewKind = l.NewMarks.Length > 0 ? Kind.Heading : Kind.Text;
    }

    /// The lines from <paramref name="from"/> on that are in a list, as far to the left as they get
    /// after a line that ends it: from <paramref name="column"/>, or less where one is less indented,
    /// up to one that ends it again.
    static void Outdent(List<Line> lines, int from, int column, HashSet<Line>? until = null)
    {
        for (var i = from; i < lines.Count && column > 0; i++)
        {
            var l = lines[i];
            if (l.Blank) continue;
            if (!l.InList || until?.Contains(l) == true) return;
            column = Math.Min(column, l.Indent);
            l.NewIndent = l.Indent - column;
        }
    }

    /// The edits that make the lines what they are to become, keeping the others what they are.
    static List<TextEdit> Edits(string notes, List<Line> lines, List<Line> selected, bool numbers = false, bool moved = false)
    {
        var chosen = selected.ToHashSet();
        var gone = selected.Where(l => l.Kind == Kind.Item && l.NewKind != Kind.Item || moved).ToHashSet();
        foreach (var l in gone) Outdent(lines, lines.IndexOf(l) + 1, l.ContentColumn, gone);

        // an item's own lines go along with its marker's width, and the numbers go on from those before
        var inside = new List<(int Column, int By, int Last)>();
        var counted = new SortedDictionary<int, int>();
        var open = new List<Line>(); // the items that the line may be inside
        var quoted = 0;
        Line? upper = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            if (l.Blank)
            {
                upper = null;
                continue;
            }
            inside.RemoveAll(o => o.Last < i);
            if (l.NewKind != Kind.Item || l.NewIndent > 0 || l.Kind == Kind.Item)
                foreach (var (column, by, _) in inside)
                    if (l.Indent >= column) l.NewIndent = Math.Max(0, l.NewIndent + by);

            if (l.NewQuoted != quoted)
            {
                counted.Clear();
                open.Clear();
            }
            quoted = l.NewQuoted;
            // one a little to the right of the item before is beside it, and four spaces could make it text
            var goesOn = l.Kind == Kind.Text && l.NewKind == Kind.Text && l.InList && upper?.NewInItem == true;
            var beside = open.Find(o => o.NewContentColumn > l.NewIndent);
            if (!goesOn) open.RemoveAll(o => o.NewContentColumn > l.NewIndent);
            var aligned = 0;
            if (l.NewKind == Kind.Item && beside is not null && l.NewIndent > beside.NewIndent && (l.NewPrefix != l.Prefix || beside.NewPrefix != beside.Prefix))
            {
                aligned = beside.NewIndent - l.NewIndent;
                l.NewIndent = beside.NewIndent;
            }
            // text a little to the right that was in no list would be in an item that now reaches it
            if (l.NewKind != Kind.Item && !l.InList && open.Count > 0)
            {
                l.NewIndent = 0;
                open.Clear();
            }
            l.NewInItem = l.NewKind == Kind.Item || open.Count > 0 || goesOn;
            upper = l;
            foreach (var deeper in counted.Keys.Where(k => k > l.NewIndent).ToList()) counted.Remove(deeper);
            if (l.NewKind != Kind.Item)
            {
                if (l.NewIndent == 0 || !l.InList) counted.Clear();
                continue;
            }
            if (!l.NewNumbered) counted.Remove(l.NewIndent);
            else
            {
                if (numbers && chosen.Contains(l) && !l.Numbered)
                    l.NewMarker = (counted.TryGetValue(l.NewIndent, out var before) ? before + 1 : 1) + ". ";
                l.BlankBefore = !counted.ContainsKey(l.NewIndent) && NumberOf(l.NewMarker) != 1; // on its own it does not start a list right after text
                counted[l.NewIndent] = NumberOf(l.NewMarker);
            }
            open.Add(l);
            var wider = l.NewMarker.Length - l.Marker.Length + aligned;
            if (l.Kind == Kind.Item && wider != 0) inside.Add((l.ContentColumn, wider, l.ItemEnd));
        }

        var nl = NewLine(notes);
        var edits = new List<TextEdit>();
        upper = null;
        var apart = false; // a blank line is between it and the one before
        foreach (var l in lines)
        {
            if (l.Removed)
            {
                edits.Add(new TextEdit(l.Start, l.Next - l.Start, ""));
                continue;
            }
            var changed = l.NewPrefix != l.Prefix;
            var text = l.NewPrefix;
            if (l.Blank) apart = true;
            else
            {
                if (upper is not null && !apart && (changed || upper.NewPrefix != upper.Prefix) && Joins(upper, l))
                    text = Shared(upper.NewQuotes, l.NewQuotes) + nl + text;
                (upper, apart) = (l, false);
            }
            if (text != l.Prefix) edits.Add(new TextEdit(l.Start, l.Prefix.Length, text));
        }
        return edits;
    }

    static int NumberOf(string marker) => int.Parse(marker.AsSpan(0, marker.AsSpan().IndexOfAnyExceptInRange('0', '9')), System.Globalization.CultureInfo.InvariantCulture);

    /// The marks of the quotes that both lines are in, for the blank line between them.
    static string Shared(string upper, string lower) => string.Concat(Enumerable.Repeat(">", Math.Min(upper.Count(c => c == '>'), lower.Count(c => c == '>'))));

    /// Whether the lower line, right under the upper one, would not be read as what it is.
    static bool Joins(Line upper, Line lower)
    {
        var open = upper.NewKind is Kind.Text or Kind.Item && upper.NewMarks.Length == 0; // text that can go on
        switch (lower.NewKind)
        {
            case Kind.Text:
                if (upper.NewKind is Kind.Table or Kind.Html) return true;
                var goesOn = lower.InList && lower.Kind != Kind.Item && upper.Kind == upper.NewKind; // with the same item as before
                return open && (upper.NewQuoted > lower.NewQuoted || upper.NewInItem && !goesOn);
            case Kind.Rule or Kind.Table or Kind.Html:
                return open || upper.NewKind is Kind.Table or Kind.Html;
            case Kind.Item:
                var sibling = upper.NewKind == Kind.Item && upper.NewIndent == lower.NewIndent && upper.NewQuoted == lower.NewQuoted && upper.NewNumbered == lower.NewNumbered;
                return upper.NewKind is Kind.Html || open && !sibling && (lower.BlankBefore || lower.Empty && lower.NewBox.Length == 0);
            default:
                return upper.NewKind is Kind.Html;
        }
    }

    /// The link that a place in the notes is in or beside, or null.
    public static NotesLink? LinkAt(string notes, int at)
    {
        foreach (var inline in Markdown.Parse(notes, Pipeline).Descendants<LinkInline>())
        {
            if (inline.IsImage || at < inline.Span.Start || at > inline.Span.End + 1 || inline.FirstChild is null || inline.LastChild is null) continue;
            var label = notes[inline.FirstChild.Span.Start..(inline.LastChild.Span.End + 1)];
            var text = string.Concat(inline.Descendants().Select(i => i switch { LiteralInline l => l.Content.ToString(), CodeInline c => c.Content, _ => "" }));
            return new NotesLink(inline.Span.Start, inline.Span.Length, label, text, inline.Url ?? "");
        }
        return null;
    }

    /// The addresses and the times (those that <paramref name="times"/> finds) that are plain text
    /// in the notes: not in code, nor in a link.
    public static IReadOnlyList<NotesTextLink> TextLinks(string notes, Func<string, IReadOnlyList<NoteTime>>? times)
    {
        var found = Url().Matches(notes).Select(m => new NotesTextLink(m.Index, m.Length, m.Value))
            .Concat((times?.Invoke(notes) ?? []).Select(t => new NotesTextLink(t.Index, t.Text.Length, "", t.Seconds))).ToList();
        if (found.Count == 0) return [];
        var taken = Markdown.Parse(notes, Pipeline).Descendants()
            .Where(o => o is CodeBlock or HtmlBlock or CodeInline or LinkInline or AutolinkInline or HtmlInline).Select(o => o.Span).ToList();
        var links = new List<NotesTextLink>();
        foreach (var link in found.OrderBy(l => l.Start))
        {
            // a time inside an address is part of it
            if (links.Count > 0 && link.Start < links[^1].Start + links[^1].Length) continue;
            if (!taken.Any(s => link.Start <= s.End && s.Start < link.Start + link.Length)) links.Add(link);
        }
        return links;
    }

    /// The titles of what was added to the notes, and the tasks: what shows otherwise than as text.
    public static (IReadOnlyList<NotesTitle> Titles, IReadOnlyList<NotesTask> Tasks) TitlesAndTasks(string notes)
    {
        List<NotesTitle> titles = [];
        List<NotesTask> tasks = [];
        foreach (var paragraph in Markdown.Parse(notes, Pipeline).Descendants<ParagraphBlock>())
        {
            var (start, end) = (paragraph.Span.Start, paragraph.Span.End + 1);
            if (end <= start) continue;
            if (paragraph.Parent is ListItemBlock { Parent: ListBlock list } item && item[0] == paragraph && BoxAt().Match(notes, start) is { Success: true } box)
            {
                tasks.Add(new NotesTask(start, start + box.Length, Math.Max(0, end - start - box.Length), box.Value[1] != ' ', list.IsOrdered));
                continue;
            }
            // the title is a line by itself; what was added can go on right under it
            var line = notes.AsSpan(start, end - start).IndexOfAny('\r', '\n') is var n && n < 0 ? end - start : n;
            if (MeetingNotes.TitleIn(notes.Substring(start, line)) is null) continue;
            var words = string.Concat(paragraph.Inline!.Descendants().TakeWhile(i => i is not LineBreakInline)
                .Select(i => i switch { LiteralInline l => l.Content.ToString(), CodeInline c => c.Content, HtmlEntityInline e => e.Transcoded.ToString(), _ => "" }));
            if (MeetingNotes.TitleIn(words) is { Length: > 0 } title) titles.Add(new NotesTitle(start, line, title));
        }
        return (titles, tasks);
    }

    // without what ends the sentence it is in, or closes what it is inside
    [GeneratedRegex(@"\bhttps?://[^\s<>""|\\]*[^\s<>""|\\.,;:!?'*_~)\]}]", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    /// The link as Markdown. The words are text: what would be markup in them is not.
    public static string Link(string text, string url) => $"[{Special().Replace(text, @"\$0")}]({url})";

    [GeneratedRegex(@"[\\\[\]*_~`<]")]
    private static partial Regex Special();

    /// What was typed as an address, as one the notes open: http, https or mailto; or null.
    public static string? Address(string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0 || typed.Any(char.IsWhiteSpace)) return null;
        if (Mail().IsMatch(typed)) typed = "mailto:" + typed;
        else if (!Scheme().IsMatch(typed)) typed = "https://" + typed;
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto")) return null;
        if (uri.Scheme != "mailto" && !uri.Host.Contains('.') && uri.Host != "localhost" && !uri.Host.Contains(':')) return null;
        return typed.Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E").Replace("\\", "%5C");
    }

    [GeneratedRegex(@"^[^@/:]+@[^@/]+\.\w+$")]
    private static partial Regex Mail();

    // "host:8080" is a host and a port, not a scheme
    [GeneratedRegex(@"^[a-z][\w+-]*:(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();
}
