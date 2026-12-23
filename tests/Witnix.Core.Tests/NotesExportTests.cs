using System.Globalization;
using System.Text;
using Witnix.Core.Recordings;

namespace Witnix.Core.Tests;

public class NotesExportTests
{
    static NotesCopy Copy(string notes, params string[] header) => NotesExport.Create("Retro", header, notes);

    [Fact]
    public void The_markdown_is_the_title_the_header_and_the_notes_as_written()
    {
        var copy = Copy("## Decisões\r\n- **um**\r\n- dois\r\n", "sexta · 10:00 · 42 min", "Participantes: Ana");

        Assert.Equal("# Retro\n\nsexta · 10:00 · 42 min\n\nParticipantes: Ana\n\n## Decisões\n- **um**\n- dois\n", copy.Markdown);
    }

    [Fact]
    public void A_piece_goes_without_title_or_header()
    {
        Assert.Equal(new NotesCopy("**um** dois", "<p><strong>um</strong> dois</p>\n", "um dois"), NotesExport.Create("**um** dois"));
        Assert.Equal("- a\n- b", NotesExport.Create("- a\n- b\n").Markdown);
    }

    [Fact]
    public void The_html_keeps_headings_lists_bold_and_line_breaks()
    {
        var html = Copy("## Decisões\n- **um**\n\nlinha\noutra").Html;

        Assert.Contains("<h1 style=\"font-size:18pt\">Retro</h1>", html);
        Assert.Contains("<h2 style=\"font-size:15pt\">Decisões</h2>", html);
        Assert.Contains("<li><strong>um</strong></li>", html);
        Assert.Contains("linha<br />\noutra", html);
    }

    // Word reads <del> as a tracked deletion: accepting the changes would erase the text
    [Fact]
    public void Struck_text_is_not_a_tracked_deletion()
    {
        var html = Copy("um ~~riscado~~").Html;

        Assert.Contains("<s>riscado</s>", html);
        Assert.DoesNotContain("<del", html);
    }

    // pasted HTML has no stylesheet: what sets quotes and code apart goes on the elements
    [Fact]
    public void Quotes_and_code_look_like_quotes_and_code()
    {
        var html = Copy("> dito\n\nuse `x`\n\n```sh\nls\n```").Html;

        Assert.Contains("<blockquote style=\"margin-left:12pt;", html);
        Assert.Contains("<code style=\"font-family:Consolas,monospace\">x</code>", html);
        Assert.Contains("<pre style=\"font-family:Consolas,monospace;", html);
    }

    [Fact]
    public void A_table_is_an_html_table_with_borders_and_stays_one_in_markdown()
    {
        const string table = "| a | b |\n|---|---|\n| 1 | 2 |";
        var copy = Copy(table);

        Assert.Contains("<table border=\"1\"", copy.Html);
        Assert.Contains("<td>2</td>", copy.Html);
        Assert.Contains(table, copy.Markdown);
    }

    [Fact]
    public void A_task_list_shows_its_boxes_as_characters()
    {
        var copy = Copy("- [x] feito\n- [ ] falta");

        Assert.Contains("☑ feito", copy.Html);
        Assert.Contains("☐ falta", copy.Html);
        Assert.DoesNotContain("<input", copy.Html);
        Assert.Contains("- [x] feito\n- [ ] falta", copy.Markdown);
    }

    [Fact]
    public void Code_is_kept_even_when_it_looks_like_an_image()
    {
        var copy = Copy("```\n![x](y.png)\n<b>\n```");

        Assert.Contains("![x](y.png)\n&lt;b&gt;\n</code></pre>", copy.Html);
        Assert.Contains("```\n![x](y.png)\n<b>\n```", copy.Markdown);
    }

    [Theory]
    [InlineData("antes\n\n![](shot.png)\n\ndepois", "antes\n\ndepois")]
    [InlineData("antes\n\n── Captura de tela · Witnix · 2026-12-08 11:40 ──\n![](a.png)\n\ndepois", "antes\n\ndepois")]
    [InlineData("veja ![a tela](shot.png) aqui", "veja  aqui")]
    [InlineData("[![](shot.png)](https://example.org)\n\ndepois", "depois")]
    [InlineData("- um\n- ![](shot.png)\n- dois", "- um\n- dois")]
    // a "---" typed right under a screenshot makes all of it a heading
    [InlineData("antes\n\n── Captura de tela · Witnix ──\n![](shot.png)\n---\ndepois", "antes\n\ndepois")]
    [InlineData("## Tela ![x](shot.png)\n\ndepois", "## Tela \n\ndepois")]
    // the item stays one when it says something besides the picture
    [InlineData("- ![x](shot.png)\n  legenda\n- b", "- legenda\n- b")]
    [InlineData("- [ ] ![](shot.png)\n  revisar tela", "- [ ] revisar tela")]
    [InlineData("1.  ![](shot.png)\n\n    legenda\n2.  b", "1.  legenda\n2.  b")]
    [InlineData("**![x](shot.png)**\n\ndepois", "depois")]
    [InlineData("*![](shot.png)*\n\ndepois", "depois")]
    [InlineData("~~![](shot.png)~~ y", " y")]
    [InlineData("── Captura de tela · a ──\n![](shot.png)\n── Captura de tela · b ──\n![](shot.png)\n\ndepois", "depois")]
    [InlineData("![x][r]\n\ndepois\n\n[r]: shot.png", "depois")]
    // only the picture goes: never what was typed right under it
    [InlineData("![](shot.png)\n| a | b |\n|---|---|\n| 1 | 2 |", "| a | b |\n|---|---|\n| 1 | 2 |")]
    [InlineData("── Captura de tela · a ──\n![](shot.png)\n| a |\n|---|\n| 1 |", "| a |\n|---|\n| 1 |")]
    [InlineData("![](shot.png)\n── decisão: comprar", "── decisão: comprar")]
    [InlineData("── Captura de tela · a ──\n![](shot.png)\n── Resumo · b ──\n\n- ponto", "── Resumo · b ──\n\n- ponto")]
    [InlineData("── my_file [x] *a* ──\n![](shot.png)\n\ndepois", "depois")]
    // a sub-list keeps the item it hangs from
    [InlineData("- um\n- ![](shot.png)\n  - sub\n- dois", "- um\n- \n  - sub\n- dois")]
    public void Pictures_are_left_out_without_a_broken_link(string notes, string expected)
    {
        var copy = Copy(notes);

        Assert.Equal("# Retro\n\n" + expected + "\n", copy.Markdown);
        Assert.DoesNotContain("<img", copy.Html);
        Assert.DoesNotContain("shot.png", copy.Html);
        Assert.DoesNotContain("Captura", copy.Html);
    }

    [Fact]
    public void The_plain_text_has_the_title_the_header_and_the_notes_without_marks()
    {
        var copy = Copy("## Decisões\r\n- **um**\r\n- dois\r\n", "sexta · 10:00 · 42 min", "Participantes: Ana");

        Assert.Equal("Retro\nsexta · 10:00 · 42 min\nParticipantes: Ana\n\nDecisões\n• um\n• dois\n", copy.Text);
    }

    [Theory]
    [InlineData("## Ações", "Ações")]
    [InlineData("Ações\n===\ntexto", "Ações\ntexto")]
    [InlineData("reduzir **10%** *já* ~~não~~ com `dotnet test`", "reduzir 10% já não com dotnet test")]
    [InlineData("a \\*b\\* &amp; c * d", "a *b* & c * d")]
    // lists: the marker, and the sub-list under the item's words
    [InlineData("- a\n- b", "• a\n• b")]
    [InlineData("- a\n  - b\n    - c\n- d", "• a\n  • b\n    • c\n• d")]
    [InlineData("1. a\n2. b\n   - c", "1. a\n2. b\n   • c")]
    [InlineData("3) a\n4) b", "3) a\n4) b")]
    [InlineData("- a\n  segue\n\n  outro\n- b", "• a\n  segue\n\n  outro\n• b")]
    [InlineData("- a\n-\n- b", "• a\n•\n• b")]
    // tasks: the box stands for the bullet; a number stays
    [InlineData("- [ ] a\n- [x] b\n- c", "☐ a\n☑ b\n• c")]
    [InlineData("- [ ] a\n  - [x] b", "☐ a\n  ☑ b")]
    [InlineData("1. [ ] a", "1. ☐ a")]
    // links: the words; the address when there is nothing else
    [InlineData("veja o [painel](https://example.org/x)", "veja o painel")]
    [InlineData("veja https://example.org/x e <https://example.org/y>", "veja https://example.org/x e https://example.org/y")]
    [InlineData("veja [](https://example.org/x)", "veja https://example.org/x")]
    [InlineData("| a | b |\n|---|---|\n| **1** | 2 |", "a\tb\n1\t2")]
    // the heading of what an agent added
    [InlineData("── Resumo · Claude Code · 2026-12-08 11:40 ──\nPauta\n- um", "Resumo · Claude Code · 2026-12-08 11:40\nPauta\n• um")]
    [InlineData("── decisão: comprar", "── decisão: comprar")]
    // lines and the blank ones between them stay as written, never more than one
    [InlineData("linha\noutra", "linha\noutra")]
    [InlineData("um\n\n\n\ndois", "um\n\ndois")]
    [InlineData("## a\n\n- b\n\ntexto", "a\n\n• b\n\ntexto")]
    [InlineData("um\n\n---\n\ndois", "um\n\ndois")]
    [InlineData("um\n***\ndois", "um\n\ndois")]
    [InlineData("> dito\n> assim\n>\n> fim\n\ndepois", "dito\nassim\n\nfim\n\ndepois")]
    // code is text already
    [InlineData("```sh\n# x\n\n  - **y**\n```\nfim", "# x\n\n  - **y**\nfim")]
    [InlineData("<b>x</b> [ ] y", "<b>x</b> [ ] y")]
    [InlineData("- a\n\n  ```\n  x\n    y\n  ```\n- b", "• a\n\n  x\n    y\n• b")]
    [InlineData("```\n── x ──\n```", "── x ──")]
    [InlineData("- - a\n  - b", "•\n  • a\n  • b")]
    [InlineData("> - a\n>   - b", "• a\n  • b")]
    [InlineData("texto\n\n| a | b |\n|---|---|\n| 1 |  |\n\nfim", "texto\n\na\tb\n1\t\n\nfim")]
    [InlineData("texto\n| a | b |\n|---|---|\n| 1 | 2 |", "texto\na\tb\n1\t2")]
    // what Markdown takes for the address of a link shows nothing: only one that is an address goes
    [InlineData("- a\n\n[r]: https://example.org\n\nveja [isto][r]", "• a\n\nveja isto")]
    [InlineData("[TODO]: comprar", "[TODO]: comprar")]
    [InlineData("[Ana]: aprovado\n[Bia]: férias\n\nfim", "[Ana]: aprovado\n[Bia]: férias\n\nfim")]
    [InlineData("- [Ana]: ok\n- b\n\n> [Bia]: ok", "• [Ana]: ok\n• b\n\n[Bia]: ok")]
    [InlineData("[Ana]: um\n\n[Ana]: dois\n\n[Ana]: três", "[Ana]: um\n\n[Ana]: dois\n\n[Ana]: três")]
    [InlineData("fala com [Ana]\n\n[Ana]: aprovado", "fala com [Ana]\n\n[Ana]: aprovado")]
    [InlineData("fala com [Ana]\n\n[Ana]: aprovado:", "fala com [Ana]\n\n[Ana]: aprovado:")]
    [InlineData("[Ana][Bia] combinaram [a][b][c]", "[Ana][Bia] combinaram [a][b][c]")]
    [InlineData("veja [isto][a]\n\n[a]: docs/x.md", "veja [isto][a]\n\n[a]: docs/x.md")]
    [InlineData("fim [ ](https://example.org/x)", "fim  https://example.org/x")]
    [InlineData("antes\n\n── Captura de tela · Witnix ──\n![](a.png)\n\ndepois", "antes\n\ndepois")]
    public void The_plain_text_is_the_words_as_they_are_read(string notes, string expected) =>
        Assert.Equal("Retro\n\n" + expected + "\n", Copy(notes).Text);

    [Fact]
    public void Notes_with_only_pictures_leave_the_header_in_plain_text() => Assert.Equal("Retro\n", Copy("![](a.png)").Text);

    [Fact]
    public void Text_in_the_header_and_html_in_the_notes_are_not_markup()
    {
        var html = NotesExport.Create("A <b> & c", ["Participantes: <i>"], "<script>x</script>").Html;

        Assert.Contains(">A &lt;b&gt; &amp; c</h1>", html);
        Assert.Contains("Participantes: &lt;i&gt;", html);
        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public void Speakers_without_a_name_are_counted_and_a_name_is_listed_once()
    {
        var (names, unnamed) = NotesExport.Participants(["Ana", "", " Bia ", "  ", "Ana"]);

        Assert.Equal(["Ana", "Bia"], names);
        Assert.Equal(2, unnamed);
    }

    // CF_HTML: the offsets count bytes of the UTF-8, not characters
    [Fact]
    public void The_windows_clipboard_html_says_where_it_and_its_fragment_are_in_bytes()
    {
        const string fragment = "<p>Reunião: ação, ção — ☑ 🎉</p>";
        var bytes = NotesExport.WindowsHtml(fragment);
        var header = Encoding.ASCII.GetString(bytes, 0, 105);
        int At(string key) => int.Parse(header.Split(key + ":")[1].Split('\r')[0], CultureInfo.InvariantCulture);

        Assert.StartsWith("Version:0.9\r\n", header);
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes[At("StartFragment")..At("EndFragment")]));
        var html = Encoding.UTF8.GetString(bytes[At("StartHTML")..At("EndHTML")]);
        Assert.StartsWith("<html>", html);
        Assert.EndsWith("</html>", html);
        Assert.Equal(At("EndHTML") + 1, bytes.Length);
        Assert.Equal(0, bytes[^1]);
    }

    [Fact]
    public void Elsewhere_the_html_is_a_utf8_document()
    {
        var html = Encoding.UTF8.GetString(NotesExport.HtmlDocument("<p>ação</p>"));

        Assert.StartsWith("<html>", html);
        Assert.Contains("<meta charset=\"utf-8\">", html);
        Assert.Contains("<p>ação</p>", html);
    }
}
