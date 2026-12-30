using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Witnix.Core.Recordings;

/// The notes to paste elsewhere: as Markdown, the HTML of it, and the words alone.
public sealed record NotesCopy(string Markdown, string Html, string Text);

public static partial class NotesExport
{
    // read as the app shows the notes; raw HTML stays text, so what is pasted holds no markup of theirs
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .UsePreciseSourceLocation()
        .DisableHtml()
        .Build();

    /// The meeting's title and header lines (when, who), then the notes without their pictures:
    /// the files stay with the recording, a link to them would be broken where it is pasted.
    public static NotesCopy Create(string title, IReadOnlyList<string> header, string notes) => Make(title, header, notes);

    /// A piece of the notes, as Markdown: alone, for the middle of another text.
    public static NotesCopy Create(string piece)
    {
        var copy = Make("", [], piece);
        return copy with { Markdown = copy.Markdown.TrimEnd('\n'), Text = copy.Text.TrimEnd('\n') };
    }

    static NotesCopy Make(string title, IReadOnlyList<string> header, string notes)
    {
        var body = WithoutPictures(notes.ReplaceLineEndings("\n")).Trim('\n').TrimEnd();
        var markdown = string.Join("\n\n", ((string[])[title.Length > 0 ? "# " + title : "", .. header, body]).Where(s => s.Length > 0)) + "\n";

        var document = Markdown.Parse(body, Pipeline);
        var text = string.Join("\n\n", ((string[])[string.Join('\n', ((string[])[title, .. header]).Where(s => s.Length > 0)), NotesPlainText.Of(body, Pipeline)]).Where(s => s.Length > 0)) + "\n";
        // Word and Teams drop form controls: the boxes go as characters
        foreach (var task in document.Descendants<TaskList>().ToList())
            task.ReplaceBy(new LiteralInline(task.Checked ? "☑" : "☐"));
        var html = new StringBuilder();
        if (title.Length > 0) html.Append("<h1>").Append(Encode(title)).Append("</h1>\n");
        if (header.Count > 0) html.Append("<p>").AppendJoin("<br />\n", header.Select(Encode)).Append("</p>\n");
        html.Append(document.ToHtml(Pipeline));
        return new NotesCopy(markdown, Styled(html.ToString()), text);
    }

    /// Pasted HTML has no stylesheet: without these, tables have no borders and titles, quotes and
    /// code look like any text. Safe as text replacement: the notes' own "<" arrives escaped.
    static string Styled(string html)
    {
        const string mono = "font-family:Consolas,monospace";
        return new StringBuilder(html)
            .Replace("<h1>", "<h1 style=\"font-size:18pt\">")
            .Replace("<h2>", "<h2 style=\"font-size:15pt\">")
            .Replace("<h3>", "<h3 style=\"font-size:13pt\">")
            .Replace("<table>", "<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">")
            .Replace("<blockquote>", "<blockquote style=\"margin-left:12pt;padding-left:8pt;border-left:3px solid #999999;color:#555555\">")
            .Replace("<pre>", "<pre style=\"" + mono + ";background:#f2f2f2;padding:6pt\">")
            .Replace("<code>", "<code style=\"" + mono + "\">")
            .Replace("<code class=", "<code style=\"" + mono + "\" class=")
            // Word takes <del> for a tracked change
            .Replace("<del>", "<s>").Replace("</del>", "</s>")
            .ToString();
    }

    // only the characters that are markup: accented letters stay as they are
    static string Encode(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    static string WithoutPictures(string notes)
    {
        var document = Markdown.Parse(notes, Pipeline);
        var removed = new bool[notes.Length];
        var any = false;
        var references = new HashSet<LinkReferenceDefinition>();
        // paragraphs, headings and table cells: whatever holds text may hold a picture
        foreach (var block in document.Descendants<LeafBlock>())
        {
            var images = block.Inline?.Descendants<LinkInline>().Where(l => l.IsImage).ToList();
            if (images is not { Count: > 0 }) continue;
            any = true;
            foreach (var image in images)
                if (image.Reference is { } reference) references.Add(reference);
            // the spans of the pictures, never of the block: what Markdig calls a paragraph may
            // reach over a table typed right under it
            foreach (var image in images)
            {
                // a link or emphasis around nothing but the picture goes with it
                ContainerInline target = image;
                while (target.Parent is { Parent: not null } around && OnlyPictures(around)) target = around;
                Remove(target.Span);
            }
            // a "---" under a picture and its title made a heading of them: the line goes too
            if (block is HeadingBlock { IsSetext: true } && OnlyPictures(block.Inline!, title: true))
                Remove(new SourceSpan(notes.LastIndexOf('\n', block.Span.End) + 1, block.Span.End));
        }
        if (!any) return notes;
        foreach (var reference in references)
            if (!document.Descendants<LinkInline>().Any(l => !l.IsImage && l.Reference == reference)) Remove(reference.Span);

        var lines = notes.Split('\n');
        var rests = new string[lines.Length];
        var at = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var start = at;
            rests[i] = new string(lines[i].Where((_, c) => !removed[start + c]).ToArray());
            at += lines[i].Length + 1;
        }

        var kept = new List<string>();
        var dropped = false;
        string? marker = null; // of a list item whose first line was only a picture
        for (var i = 0; i < lines.Length; i++)
        {
            var rest = rests[i];
            // a screenshot is a title over its picture: without it the title says nothing
            if (lines[i].TrimStart().StartsWith("──", StringComparison.Ordinal) && i + 1 < lines.Length && OnlyHadPictures(i + 1))
                dropped = true;
            // a line that held only pictures goes, with the blank line that would now be doubled
            else if (OnlyHadPictures(i))
            {
                var below = ListMarker().IsMatch(rest) ? Below(i, Indent(rest)) : null;
                if (below is null) dropped = true;
                else if (ListMarker().IsMatch(below)) kept.Add(rest); // the item its sub-list hangs from
                else marker = rest.EndsWith(' ') ? rest : rest + " ";
            }
            else if (marker is not null)
            {
                if (string.IsNullOrWhiteSpace(rest)) continue;
                kept.Add(marker + rest.TrimStart());
                marker = null;
                dropped = false;
            }
            else if (!(dropped && rest.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)))
            {
                kept.Add(rest);
                dropped = false;
            }
        }
        return string.Join('\n', kept);

        bool OnlyHadPictures(int line) => rests[line].Length < lines[line].Length && EmptyLine().IsMatch(rests[line]);

        // what else the item says below its picture
        string? Below(int line, int indent)
        {
            var next = rests.Skip(line + 1).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
            return next is not null && Indent(next) > indent ? next : null;
        }

        static int Indent(string line) => line.Length - line.TrimStart().Length;

        void Remove(SourceSpan span)
        {
            for (var i = Math.Max(0, span.Start); i <= Math.Min(span.End, removed.Length - 1); i++) removed[i] = true;
        }
    }

    // with "title", the ── lines of a screenshot count as part of the pictures
    static bool OnlyPictures(ContainerInline inline, bool title = false)
    {
        for (var child = inline.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is LineBreakInline or LinkInline { IsImage: true }) continue;
            if (title && child is LiteralInline literal && literal.Content.ToString().StartsWith("──", StringComparison.Ordinal)) continue;
            if (child is (LinkInline or EmphasisInline) && OnlyPictures((ContainerInline)child)) continue;
            return false;
        }
        return true;
    }

    // nothing but what opens a quote, a list item, a task
    [GeneratedRegex(@"^[\s>]*([-*+]|\d+[.)])?(\s*\[[ xX]\])?\s*$")]
    private static partial Regex EmptyLine();

    [GeneratedRegex(@"^\s*([-*+]|\d+[.)])(\s|$)")]
    private static partial Regex ListMarker();

    /// The speakers' names, each once, and how many have none.
    public static (IReadOnlyList<string> Names, int Unnamed) Participants(IEnumerable<string> speakerNames)
    {
        var names = speakerNames.Select(n => n.Trim()).ToList();
        return (names.Where(n => n.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList(), names.Count(n => n.Length == 0));
    }

    /// The "HTML Format" of the Windows clipboard (CF_HTML): a header that says, in bytes of the
    /// UTF-8, where the HTML and the fragment to paste are. Ends with a NUL.
    public static byte[] WindowsHtml(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var length = string.Format(CultureInfo.InvariantCulture, header, 0, 0, 0, 0).Length; // fixed: ten digits each
        var startFragment = length + Encoding.UTF8.GetByteCount(Open);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(Close);
        return Encoding.UTF8.GetBytes(string.Format(CultureInfo.InvariantCulture, header, length, endHtml, startFragment, endFragment)
                                      + Open + fragment + Close + "\0");
    }

    /// The HTML as other clipboards take it: a document that says it is UTF-8.
    public static byte[] HtmlDocument(string fragment) => Encoding.UTF8.GetBytes(Open + fragment + Close);

    const string Open = "<html>\r\n<head><meta charset=\"utf-8\"></head>\r\n<body>\r\n<!--StartFragment-->";
    const string Close = "<!--EndFragment-->\r\n</body>\r\n</html>";
}
