using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

/// What the formatting bar does to the notes. In the texts, "|" is the caret, or each end of
/// what is selected.
public class NotesFormatTests
{
    static (string Notes, int Start, int End) Marked(string text)
    {
        var start = text.IndexOf('|');
        var notes = text.Remove(start, 1);
        var end = notes.IndexOf('|');
        return end < 0 ? (notes, start, start) : (notes.Remove(end, 1), start, end);
    }

    static string After(string text, Func<string, int, int, IReadOnlyList<TextEdit>> make)
    {
        var (notes, start, end) = Marked(text);
        var edits = make(notes, start, end);
        var result = NotesFormat.Apply(notes, edits);
        var (from, to) = (NotesFormat.Map(edits, start), NotesFormat.Map(edits, end));
        return from == to && start == end ? result.Insert(from, "|") : result.Insert(to, "|").Insert(from, "|");
    }

    [Theory]
    [InlineData("Me|tas", "# Me|tas")]
    [InlineData("## Me|tas", "# Me|tas")]
    [InlineData("|", "# |")]
    [InlineData("um\nd|ois\ntrês", "um\n# d|ois\ntrês")]          // a line of a paragraph alone
    [InlineData("- a\n- b|\n- c", "- a\n# b|\n- c")]                // a title is in no list
    [InlineData("- [x] |a\n  - b", "# |a\n- b")]                    // what was inside it is a list by itself
    [InlineData("> |a", "> # |a")]
    [InlineData("|a\n\nb|\n\nc", "# |a\n\n# b|\n\nc")]
    [InlineData("|a\n\n|b", "# |a\n\n|b")]                          // the last one is only reached the start of
    public void A_title(string before, string after) =>
        Assert.Equal(after, After(before, (n, s, e) => NotesFormat.SetStyle(n, s, e, NoteStyle.Title)));

    [Theory]
    [InlineData("# Me|tas", "Me|tas")]
    [InlineData("### Me|tas\ntexto", "Me|tas\ntexto")]
    [InlineData("- it|em", "- it|em")]                              // already text, in a list
    [InlineData("| a | b |\n|---|---|\n| 1 | 2 |\n# t|", null)]
    [InlineData("# a|\n---\nb", "a|\n\n---\nb")]                    // "---" right under text would underline a title
    public void Text(string before, string? after)
    {
        if (after is null) // right under a table it would be one more row
        {
            var notes = "| a | b |\n|---|---|\n| 1 | 2 |\n# t";
            Assert.Equal("| a | b |\n|---|---|\n| 1 | 2 |\n\nt", NotesFormat.Apply(notes, NotesFormat.SetStyle(notes, notes.Length, notes.Length, NoteStyle.Text)));
            return;
        }
        Assert.Equal(after, After(before, (n, s, e) => NotesFormat.SetStyle(n, s, e, NoteStyle.Text)));
    }

    [Theory]
    [InlineData("a|", "- [ ] a|")]
    [InlineData("|", "- [ ] |")]
    [InlineData("- a|", "- [ ] a|")]
    [InlineData("* a|", "* [ ] a|")]
    [InlineData("3. a|", "- [ ] a|")]
    [InlineData("# a|", "- [ ] a|")]
    [InlineData("|a\n\nb\n\nc|", "- [ ] |a\n- [ ] b\n- [ ] c|")]    // paragraphs become one list
    [InlineData("- [x] |a\n- b|", "- [x] |a\n- [ ] b|")]            // one that is done stays done
    [InlineData("a|\nb", "- [ ] a|\n\nb")]                          // b is not part of the task
    [InlineData("- [ ] a|", "a|")]
    [InlineData("- [ ] a\n- [x] b|\n- [ ] c", "- [ ] a\n\nb|\n- [ ] c")]
    [InlineData("- a\n    - [ ] b|\n    - c", "- a\n\nb|\n- c")]    // c would be text of b at four spaces
    [InlineData("> a|\r\n> b", "> - [ ] a|\r\n>\r\n> b")]           // the notes' own line breaks
    public void Tasks(string before, string after) =>
        Assert.Equal(after, After(before, (n, s, e) => NotesFormat.ToggleList(n, s, e, NoteList.Tasks)));

    [Theory]
    [InlineData("a|", "- a|")]
    [InlineData("- [x] a|", "- a|")]
    [InlineData("1. a|\n   - b\n2. c", "- a|\n  - b\n\n2. c")]      // b goes along; a list from 2 on needs room
    [InlineData("- a|\n- b", "a|\n- b")]
    public void Bullets(string before, string after) =>
        Assert.Equal(after, After(before, (n, s, e) => NotesFormat.ToggleList(n, s, e, NoteList.Bullets)));

    [Theory]
    [InlineData("|a\n\nb\n\nc|", "1. |a\n2. b\n3. c|")]
    [InlineData("1. a\n2. b\n- c|", "1. a\n2. b\n3. c|")]           // goes on counting
    [InlineData("- |a\n  - b\n- c|", "1. |a\n   1. b\n2. c|")]
    [InlineData("- a|\n  - b", "1. a|\n   - b")]
    [InlineData("1. |a\n2. b|", "|a\nb|")]
    public void Numbers(string before, string after) =>
        Assert.Equal(after, After(before, (n, s, e) => NotesFormat.ToggleList(n, s, e, NoteList.Numbers)));

    [Theory]
    [InlineData("a|", "> a|")]
    [InlineData("|a\n\nb|", "> |a\n>\n> b|")]                       // one quote of two paragraphs
    [InlineData("- a|\nb", "> - a|\n\nb")]
    [InlineData("a|\nb", "> a|\n\nb")]
    [InlineData("> a|", "a|")]
    [InlineData("> |a\n>\n> b|\n> c", "|a\n\nb|\n> c")]
    [InlineData("> - [ ] a|", "- [ ] a|")]
    public void A_quote(string before, string after) =>
        Assert.Equal(after, After(before, NotesFormat.ToggleQuote));

    [Theory]
    [InlineData("- [ ] a|", "- [x] a|")]
    [InlineData("- [X] a|", "- [ ] a|")]
    [InlineData("- [ ] |a\n- [x] b|", "- [x] |a\n- [x] b|")]
    [InlineData("- a|", "- a|")]
    public void Ticks(string before, string after) =>
        Assert.Equal(after, After(before, NotesFormat.ToggleTicks));

    [Theory]
    [InlineData("|", "---\n\n|")]
    [InlineData("a|", "a\n\n---\n\n|")]
    [InlineData("a|\n", "a\n\n---\n\n|")]
    [InlineData("a\n\n|", "a\n\n---\n\n|")]
    [InlineData("a|\nb", "a\n\n---\n\n|b")]
    [InlineData("a|\n\nb", "a\n\n---\n\n|b")]
    [InlineData("a\n\n|\n\nb", "a\n\n---\n\n|b")]
    [InlineData("- a|\n    - b", "- a\n\n---\n\n- |b")]
    [InlineData("```\nc|\nd\n```\ne", "```\nc\nd\n```\n\n---\n\n|e")] // not inside code
    public void A_rule(string before, string after)
    {
        var (notes, at, _) = Marked(before);
        var (edits, caret) = NotesFormat.InsertRule(notes, at);
        Assert.Equal(after, NotesFormat.Apply(notes, edits).Insert(caret, "|"));
    }

    [Theory]
    [InlineData("```\nc|\nd\n```\ne", "```\nc\nd\n```\n\n![](x.png)\n\n|e")]
    [InlineData("```\nc|\n```", "```\nc\n```\n\n![](x.png)\n\n|")]
    public void A_block(string before, string after)
    {
        var (notes, at, _) = Marked(before);
        var (edits, caret) = NotesFormat.InsertBlock(notes, at, "![](x.png)");
        Assert.Equal(after, NotesFormat.Apply(notes, edits).Insert(caret, "|"));
    }

    [Theory]
    [InlineData("a|", "Text", "")]
    [InlineData("# a|", "Title", "")]
    [InlineData("### a|", "Subtitle", "")]
    [InlineData("|# a\n\nb|", null, "")]
    [InlineData("> - [ ] a|", "Text", "tasks quote")]
    [InlineData("|1. a\n2. b|", "Text", "numbers")]
    [InlineData("|- a\n- [ ] b|", "Text", "")]
    [InlineData("|- a\n- b|", "Text", "bullets")]
    [InlineData("-5 graus|", "Text", "")]
    [InlineData("```\n# a|\n```", "none", "")]
    [InlineData("── Resumo · Claude Code · 2026-12-08 11:40 ──|", "none", "")]
    [InlineData("a\n\n---|", "none", "")]
    public void What_the_bar_shows(string text, string? style, string on)
    {
        var (notes, start, end) = Marked(text);
        var state = NotesFormat.StateOf(notes, start, end);
        Assert.Equal(style, state.CanFormat ? state.Style?.ToString() : "none");
        Assert.Equal(on, string.Join(' ', new[] { state.Bullets ? "bullets" : "", state.Numbers ? "numbers" : "", state.Tasks ? "tasks" : "", state.Quote ? "quote" : "" }.Where(s => s.Length > 0)));
    }

    [Theory]
    [InlineData("exemplo.com", "https://exemplo.com")]
    [InlineData(" http://a.b/c?d=e#f ", "http://a.b/c?d=e#f")]
    [InlineData("ana@exemplo.com", "mailto:ana@exemplo.com")]
    [InlineData("localhost:8080/x", "https://localhost:8080/x")]
    [InlineData("a.b/c_(d)", "https://a.b/c_%28d%29")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///c:/x", null)]
    [InlineData("nada", null)]
    [InlineData("a b.com", null)]
    [InlineData("", null)]
    public void An_address_as_typed(string typed, string? address) => Assert.Equal(address, NotesFormat.Address(typed));

    [Fact]
    public void The_link_a_place_is_in()
    {
        const string notes = "ver **[o *site*](https://a.b)** e ![x](y.png)";
        Assert.Equal(new NotesLink(6, 23, "o *site*", "o site", "https://a.b"), NotesFormat.LinkAt(notes, 10));
        Assert.NotNull(NotesFormat.LinkAt(notes, 6));
        Assert.NotNull(NotesFormat.LinkAt(notes, 29));
        Assert.Null(NotesFormat.LinkAt(notes, 5));
        Assert.Null(NotesFormat.LinkAt(notes, 38)); // a picture
    }

    [Fact]
    public void Addresses_and_times_in_the_text_lead_somewhere()
    {
        const string notes = "ver https://a.b/c (e http://d.e/f). 00:53 e **01:06**\n`00:10 https://x.y` [00:20](https://z.w) https://a.b/00:30\n```\n00:40\n```\n── R · 00:50 ──";
        var links = NotesFormat.TextLinks(notes, text => NoteTimes.Find(text, 0)).Select(l => (notes.Substring(l.Start, l.Length), l.Url, l.Seconds));
        Assert.Equal([("https://a.b/c", "https://a.b/c", null), ("http://d.e/f", "http://d.e/f", null), ("00:53", "", 53), ("01:06", "", 66), ("https://a.b/00:30", "https://a.b/00:30", null)], links);
        Assert.Single(NotesFormat.TextLinks("00:10 https://x.y", null));
    }

    [Fact]
    public void The_words_of_a_link_are_text() => Assert.Equal(@"[a \[b\] \*c\*](https://x.y)", NotesFormat.Link("a [b] *c*", "https://x.y"));

    // as the notes are shown, which also takes underlined titles and indented code: what the bar
    // writes has to be the same there and in the editor
    static readonly MarkdownPipeline Shown = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().UseTaskLists().UseSoftlineBreakAsHardlineBreak().UsePreciseSourceLocation().Build();

    /// Each line with a word on it: the word, and what the notes show it as.
    static List<(string Word, string As)> Lines(string notes)
    {
        var found = new List<(string, string)>();
        foreach (var leaf in Markdown.Parse(notes, Shown).Descendants<LeafBlock>())
        {
            if (leaf is ThematicBreakBlock)
            {
                found.Add(("---", "rule"));
                continue;
            }
            var quotes = 0;
            ListItemBlock? item = null;
            var first = true; // of its item
            var table = false;
            Block child = leaf;
            for (var p = leaf.Parent; p is not null; child = p, p = p.Parent)
            {
                if (p is QuoteBlock) quotes++;
                if (p is TableCell) table = true;
                if (p is ListItemBlock i && item is null) (item, first) = (i, i[0] == child);
            }
            var words = leaf.Inline is null ? leaf.Lines.ToString().Split('\n') : [.. leaf.Inline.Descendants<LiteralInline>().Select(l => l.Content.ToString().Trim()).Where(w => w.Length > 0)];
            var box = leaf.Inline?.FirstChild is TaskList t ? t.Checked ? "[x]" : "[ ]" : "";
            for (var w = 0; w < words.Length; w++)
            {
                var list = item is null ? "" : !first || w > 0 ? "in an item" : (((ListBlock)item.Parent!).IsOrdered ? "number" : "bullet") + box;
                var what = leaf switch { HeadingBlock h => h.Level == 1 ? "title" : "subtitle", CodeBlock => "code", _ => table ? "cell" : "text" };
                found.Add((words[w], $"{what} {list} >{quotes}"));
            }
        }
        return found;
    }

    /// In notes made at random, each thing the bar does makes the lines selected what it says,
    /// leaves the others what they were, and loses no word.
    [Fact]
    public void Only_what_is_selected_changes()
    {
        string[] starts = ["", "", "", "- ", "- ", "- [ ] ", "- [x] ", "1. ", "2. ", "# ", "## ", "> ", "> - ", "> 1. ", "  - ", "  - [ ] ", "    - ", "   1. ", "  "];
        var random = new Random(27);
        var looked = 0;
        for (var n = 0; n < Runs; n++)
        {
            var count = random.Next(1, 7);
            var text = new System.Text.StringBuilder();
            for (var i = 0; i < count; i++)
            {
                if (random.Next(12) == 0) text.Append("---\n");
                else if (random.Next(20) == 0) text.Append("\n| c").Append(i).Append(" |\n|---|\n");
                else if (random.Next(20) == 0) text.Append("```\nk").Append(i).Append("\n```\n");
                else
                {
                    var with = starts[random.Next(starts.Length)];
                    // text right under an item or a quote goes on with it, though nothing on the line says so
                    if (with.Trim().Length == 0 && text.Length > 1 && text[^2] != '\n') text.Append('\n');
                    text.Append(with).Append('w').Append(i).Append('\n');
                }
                if (random.Next(3) == 0) text.Append('\n');
            }
            var notes = text.ToString();
            // where the two ways of reading part, the bar goes by the editor's: not looked at here
            if (System.Text.RegularExpressions.Regex.IsMatch(notes, @"w\d\n[> ]*---") || Lines(notes).Any(l => l.As.StartsWith("code", StringComparison.Ordinal) && l.Word is ['w', ..])) continue;
            // "2. w" right under text is text, and becomes an item when what is above it changes
            if (Lines(notes).Any(l => l.Word is not (['w' or 'c' or 'k', _] or "---"))) continue;
            var at = Enumerable.Range(0, count).Select(i => notes.IndexOf("w" + i, StringComparison.Ordinal)).Where(i => i >= 0).ToList();
            if (at.Count == 0) continue;
            looked++;
            var (a, b) = (random.Next(at.Count), random.Next(at.Count));
            var (start, end) = (at[Math.Min(a, b)], at[Math.Max(a, b)] + 2);
            var chosen = at.Where(i => i >= start && i < end).Select(i => notes.Substring(i, 2)).ToHashSet();
            var before = Lines(notes);
            var state = NotesFormat.StateOf(notes, start, end);

            Check("title", NotesFormat.SetStyle(notes, start, end, NoteStyle.Title), was => $"title {(was.Contains("in an item") ? "in an item" : "")} {Quotes(was)}");
            Check("text", NotesFormat.SetStyle(notes, start, end, NoteStyle.Text), was => was.Replace("subtitle", "text").Replace("title", "text"));
            Check("tasks", NotesFormat.ToggleList(notes, start, end, NoteList.Tasks), was => state.Tasks ? $"text  {Quotes(was)}" : $"text bullet{(was.Contains("[x]") ? "[x]" : "[ ]")} {Quotes(was)}");
            Check("bullets", NotesFormat.ToggleList(notes, start, end, NoteList.Bullets), was => state.Bullets ? $"text  {Quotes(was)}" : $"text bullet {Quotes(was)}");
            Check("numbers", NotesFormat.ToggleList(notes, start, end, NoteList.Numbers), was => state.Numbers ? $"text  {Quotes(was)}" : $"text number {Quotes(was)}");
            Check("quote", NotesFormat.ToggleQuote(notes, start, end), was => was.Replace(Quotes(was), ">" + (int.Parse(Quotes(was)[1..]) + (state.Quote ? -1 : 1))));

            void Check(string what, IReadOnlyList<TextEdit> edits, Func<string, string> becomes)
            {
                var result = NotesFormat.Apply(notes, edits);
                var after = Lines(result);
                var expected = before.Select(l => (l.Word, As: chosen.Contains(l.Word) ? becomes(l.As) : l.As)).ToList();
                // text of an item that is one no more is text by itself, and so may be a text line made an item
                var same = expected.Count == after.Count && expected.Zip(after).All(p => p.First.Word == p.Second.Word && (p.First.As == p.Second.As || Loose(p.First.As) == Loose(p.Second.As) && p.First.As.Contains("in an item")));
                Assert.True(same, $"{what} [{start},{end}]\n--- before\n{notes}\n--- after\n{result}\n--- expected\n{string.Join('\n', expected)}\n--- got\n{string.Join('\n', after)}");
                Assert.Equal(notes.Substring(start, 2), result.Substring(NotesFormat.Map(edits, start), 2));
            }
        }

        Assert.True(looked > Runs / 2, $"only {looked} of {Runs} were looked at");

        static string Quotes(string s) => s[s.LastIndexOf('>')..];
        static string Loose(string s) => s.Replace("in an item", "");
    }

    /// Whatever the notes are, the bar does something to them that loses no letter.
    [Fact]
    public void Any_text_can_be_formatted()
    {
        string[] bits = ["a", "bc", " ", " ", "  ", "\t", "\n", "\n", "\r\n", "\r", "- ", "-", "*", "+ ", "1.", "2) ", "123456789. ", "> ", ">", "#", "## ", "[ ] ", "[x]", "[d](e)", "![", "](", "`", "```", "~~~", "---", "|", "|-|", "<b>", "<!--", "\\", "──", "── f ──", "**", "é", "👍"];
        var random = new Random(28);
        for (var n = 0; n < Runs * 3; n++)
        {
            var notes = string.Concat(Enumerable.Range(0, random.Next(0, 18)).Select(_ => bits[random.Next(bits.Length)]));
            var (start, end) = (random.Next(notes.Length + 1), random.Next(notes.Length + 1));
            if (start > end) (start, end) = (end, start);
            try
            {
                NotesFormat.StateOf(notes, start, end);
                NotesFormat.LinkAt(notes, start);
                foreach (var style in Enum.GetValues<NoteStyle>()) Check(NotesFormat.SetStyle(notes, start, end, style));
                foreach (var list in Enum.GetValues<NoteList>()) Check(NotesFormat.ToggleList(notes, start, end, list));
                Check(NotesFormat.ToggleQuote(notes, start, end));
                NotesFormat.Apply(notes, NotesFormat.ToggleTicks(notes, start, end));
                var (edits, caret) = NotesFormat.InsertRule(notes, start);
                Check(edits);
                Assert.InRange(caret, 0, NotesFormat.Apply(notes, edits).Length);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"{System.Text.Json.JsonSerializer.Serialize(notes)} [{start},{end}]", e);
            }

            void Check(IReadOnlyList<TextEdit> edits)
            {
                for (var i = 1; i < edits.Count; i++) Assert.True(edits[i].Start >= edits[i - 1].Start + edits[i - 1].Length, "edits overlap");
                var result = NotesFormat.Apply(notes, edits);
                Assert.Equal(Letters(notes), Letters(result));
                Assert.InRange(NotesFormat.Map(edits, start), 0, NotesFormat.Map(edits, end));
                Assert.InRange(NotesFormat.Map(edits, end), 0, result.Length);
            }
        }

        // an "x" may be the tick of a box that goes
        static string Letters(string s) => string.Concat(s.Where(c => char.IsLetter(c) && c != 'x'));
    }

    /// What shows otherwise than as text: the line over what was added, and what is done.
    [Fact]
    public void The_titles_of_what_was_added_and_the_tasks_are_found()
    {
        const string notes = "um\n\n── Ata · **eu** · 11:40 ──\r\n![](a.png)\n\n> ── Resumo ──\n\n```\n── código ──\n- [x] código\n```\n"
            + "texto\n── no meio ──\n\n- [x] **feito**\n  segue\n\n  outro\n- [ ] por fazer\n- [x]\n- [ ] \n- item\n1. [X] um\n   - [x] dentro\n\n[x] nem item";
        var (titles, tasks) = NotesFormat.TitlesAndTasks(notes);
        string At(int start, int length) => notes.Substring(start, length);

        Assert.Equal([("── Ata · **eu** · 11:40 ──", "Ata · eu · 11:40"), ("── Resumo ──", "Resumo")], titles.Select(t => (At(t.Start, t.Length), t.Text)));
        Assert.Equal([("**feito**\n  segue", true, false), ("por fazer", false, false), ("", false, false), ("um", true, true), ("dentro", true, false)],
            tasks.Select(t => (At(t.Start, t.Length), t.Done, t.Numbered)));
        Assert.All(tasks, t => Assert.StartsWith("[", At(t.Box, 3)));
        Assert.Equal((0, 0), (NotesFormat.TitlesAndTasks("").Titles.Count, NotesFormat.TitlesAndTasks("").Tasks.Count));
    }

    static int Runs => int.TryParse(Environment.GetEnvironmentVariable("WITNIX_RANDOM_RUNS"), out var n) ? n : 3000;
}
