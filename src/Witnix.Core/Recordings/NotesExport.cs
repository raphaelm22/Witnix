using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Witnix.Core.Recordings;

/// The notes to paste elsewhere: Markdown as plain text, and the HTML of it.
public sealed record NotesCopy(string Markdown, string Html);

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
    public static NotesCopy Create(string title, IReadOnlyList<string> header, string notes)
    {
        var body = WithoutPictures(notes.ReplaceLineEndings("\n")).Trim('\n').TrimEnd();
        var markdown = string.Join("\n\n", ((string[])["# " + title, .. header, body]).Where(s => s.Length > 0)) + "\n";

        var document = Markdown.Parse(body, Pipeline);
        // Word and Teams drop form controls: the boxes go as characters
        foreach (var task in document.Descendants<TaskList>().ToList())
            task.ReplaceBy(new LiteralInline(task.Checked ? "☑" : "☐"));
        var html = new StringBuilder("<h1>").Append(Encode(title)).Append("</h1>\n");
        if (header.Count > 0) html.Append("<p>").AppendJoin("<br />\n", header.Select(Encode)).Append("</p>\n");
        // pasted tables have no borders unless the HTML itself says so
        html.Append(document.ToHtml(Pipeline)
            .Replace("<table>", "<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">", StringComparison.Ordinal));
        return new NotesCopy(markdown, html.ToString());
    }

    // only the characters that are markup: accented letters stay as they are
    static string Encode(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    static string WithoutPictures(string notes)
    {
        var removed = new bool[notes.Length];
        var any = false;
        foreach (var paragraph in Markdown.Parse(notes, Pipeline).Descendants<ParagraphBlock>())
        {
            var images = paragraph.Inline?.Descendants<LinkInline>().Where(l => l.IsImage).ToList();
            if (images is not { Count: > 0 }) continue;
            any = true;
            // a screenshot is a heading over its picture: without it the heading says nothing
            if (OnlyPictures(paragraph.Inline!, heading: true)) Remove(paragraph.Span);
            else
                foreach (var image in images)
                    Remove(image.Parent is LinkInline { Parent: not null } link && OnlyPictures(link, heading: false) ? link.Span : image.Span);
        }
        if (!any) return notes;

        var kept = new List<string>();
        var dropped = false;
        var at = 0;
        foreach (var line in notes.Split('\n'))
        {
            var rest = new string(line.Where((_, i) => !removed[at + i]).ToArray());
            var touched = rest.Length < line.Length;
            at += line.Length + 1;
            // a line that held only pictures goes, with the blank line that would now be doubled
            if (touched && EmptyLine().IsMatch(rest)) dropped = true;
            else if (!(dropped && rest.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0)))
            {
                kept.Add(rest);
                dropped = false;
            }
        }
        return string.Join('\n', kept);

        void Remove(SourceSpan span)
        {
            for (var i = Math.Max(0, span.Start); i <= Math.Min(span.End, removed.Length - 1); i++) removed[i] = true;
        }
    }

    static bool OnlyPictures(ContainerInline inline, bool heading)
    {
        var child = inline.FirstChild;
        if (heading && child is LiteralInline literal && literal.Content.ToString().StartsWith("──", StringComparison.Ordinal))
            child = child.NextSibling;
        for (; child is not null; child = child.NextSibling)
            if (child is not (LineBreakInline or LinkInline { IsImage: true })
                && !(child is LinkInline link && OnlyPictures(link, heading: false)))
                return false;
        return true;
    }

    // nothing but what opens a quote, a list item or a task
    [GeneratedRegex(@"^[\s>]*([-*+]|\d+[.)])?(\s*\[[ xX]\])?\s*$")]
    private static partial Regex EmptyLine();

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
