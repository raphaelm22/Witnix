using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Witnix.Core.Recordings;

/// The notes as they are read, without Markdown's marks: "• " for a list item, ☐ and ☑ for a
/// task, a tab between a table's cells, a link's words. Lines, and the blank ones between them,
/// stay where they were written.
static class NotesPlainText
{
    /// Line ends are "\n".
    public static string Of(string notes, MarkdownPipeline pipeline)
    {
        var document = Markdown.Parse(notes, pipeline);
        // to Markdown "[Ana]: aprovado" says where a link goes, and shows nothing: unless it does
        // say that, it is a line someone wrote. Again while there are any: of two for the same
        // name, only the first counts, and the other takes its place.
        while (NotAddresses(document) is { Count: > 0 } lines)
        {
            foreach (var at in lines) notes = notes.Insert(at, "\\");
            document = Markdown.Parse(notes, pipeline);
        }
        var written = notes.Split('\n');
        return string.Join('\n', Blocks(document));

        List<string> Blocks(ContainerBlock container)
        {
            var lines = new List<string>();
            var rule = false;
            foreach (var block in container)
            {
                if (block is ThematicBreakBlock) rule = true;
                if (Lines(block) is not { Count: > 0 } added) continue;
                if (lines.Count > 0 && (rule || BlankBefore(block))) lines.Add("");
                rule = false;
                lines.AddRange(added);
            }
            return lines;
        }

        List<string> Lines(Block block) => block switch
        {
            LinkReferenceDefinitionGroup => [],
            Table table => [.. table.OfType<TableRow>().Select(row => string.Join('\t', row.OfType<TableCell>().Select(cell => string.Join(' ', Blocks(cell)))))],
            ListBlock list => List(list),
            ContainerBlock container => Blocks(container),
            // a table typed right under a paragraph leaves the line break in it
            LeafBlock { Inline: { } inline } => Text(inline).Trim('\n') is var text && !string.IsNullOrWhiteSpace(text)
                ? [.. text.Split('\n').Select(line => MeetingNotes.TitleIn(line) ?? line.TrimEnd())]
                : [],
            CodeBlock code => [.. code.Lines.ToString().Split('\n')],
            _ => [],
        };

        List<string> List(ListBlock list)
        {
            var lines = new List<string>();
            foreach (var item in list.OfType<ListItemBlock>())
            {
                if (lines.Count > 0 && BlankBefore(item)) lines.Add("");
                var task = item is [ParagraphBlock { Inline.FirstChild: TaskList }, ..];
                var marker = list.IsOrdered ? $"{item.Order}{list.OrderedDelimiter} " : task ? "" : "• ";
                var indent = new string(' ', Math.Max(marker.Length, 2)); // under the words, past the box of a task
                var inside = Blocks(item);
                if (inside.Count == 0 || item[0] is ListBlock) inside.Insert(0, "");
                lines.Add((marker + inside[0]).TrimEnd());
                lines.AddRange(inside.Skip(1).Select(line => line.Length > 0 ? indent + line : line));
            }
            return lines;
        }

        // a line with only ">" is a blank one of a quote
        bool BlankBefore(Block block) => block.Line > 0 && written[block.Line - 1].AsSpan().Trim(" \t>").IsEmpty;
    }

    // where they start, the last first
    static List<int> NotAddresses(MarkdownDocument document)
    {
        var definitions = document.Descendants<LinkReferenceDefinition>().ToList();
        if (definitions.Count == 0) return [];
        var used = document.Descendants<LinkInline>().Select(l => l.Reference).OfType<LinkReferenceDefinition>().ToHashSet();
        return [.. definitions.Where(d => !used.Contains(d) || !IsAddress(d.Url))
            .Select(d => d.Span.Start).Distinct().OrderDescending()];

        static bool IsAddress(string? url) =>
            url is not null && (url.Contains("://", StringComparison.Ordinal) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase));
    }

    static string Text(ContainerInline container)
    {
        var text = new StringBuilder();
        Add(container);
        return text.ToString();

        void Add(ContainerInline from)
        {
            foreach (var inline in from)
            {
                var start = text.Length;
                switch (inline)
                {
                    case LiteralInline literal: text.Append(literal.Content.ToString()); break;
                    case LineBreakInline: text.Append('\n'); break;
                    case CodeInline code: text.Append(code.Content); break;
                    case TaskList task: text.Append(task.Checked ? '☑' : '☐'); break;
                    case AutolinkInline address: text.Append(address.Url); break;
                    case HtmlEntityInline entity: text.Append(entity.Transcoded.ToString()); break;
                    // a mark that opened nothing, as in "[Ana][Bia]": it is there as text, before what follows it
                    case DelimiterInline mark: text.Append(mark.ToLiteral()); Add(mark); break;
                    case ContainerInline inner: Add(inner); break;
                }
                // a link without words: its address, or nothing would tell it was there
                if (inline is LinkInline { IsImage: false } link && string.IsNullOrWhiteSpace(text.ToString(start, text.Length - start))) text.Append(link.Url);
            }
        }
    }
}
