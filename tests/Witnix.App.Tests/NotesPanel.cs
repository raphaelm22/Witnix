using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Mavalonia.Markdown.Controls;
using Witnix.App.Views;

namespace Witnix.App.Tests;

/// The notes of a window: what shows in them, and where.
static class NotesPanel
{
    public static NotesEditor Notes(this Window window) => window.FindDescendant<NotesEditor>("NotesEditor")!;

    public static MarkdownEditor Box(this NotesEditor notes) => notes.GetVisualDescendants().OfType<MarkdownEditor>().Single();

    public static ScrollViewer Scroll(this NotesEditor notes) => notes.Box().GetVisualDescendants().OfType<ScrollViewer>().First();

    /// The text as it is seen, a picture being U+FFFC.
    public static string Shown(this NotesEditor notes) => notes.Box().PlainText.Value;

    /// The times that play, as they are written.
    public static List<string> Times(this NotesEditor notes) => notes.Links("witnix-time:");

    /// The time on a chip of the other color: just gone to, or under the pointer.
    public static List<string> Lit(this NotesEditor notes)
    {
        var box = notes.Box();
        return [.. box.Highlights.Where(h => h.Background == Theming.Themes.Brush("Accent")).Select(h => box.Document.GetText(h.Range.Start, h.Range.Length))];
    }

    /// The titles of what was added that show as titles, not as they are written.
    public static List<string> Titles(this NotesEditor notes) => [.. notes.Box().Links.Where(l => l.Target.StartsWith("witnix-title:", StringComparison.Ordinal)).Select(l => l.Target[13..])];

    static List<string> Links(this NotesEditor notes, string kind)
    {
        var box = notes.Box();
        return [.. box.Links.Where(l => l.Target.StartsWith(kind, StringComparison.Ordinal)).Select(l => box.Document.GetText(l.Range.Start, l.Range.Length))];
    }

    /// The text with a line through it.
    public static List<string> Struck(this NotesEditor notes)
    {
        var box = notes.Box();
        return [.. box.Highlights.Where(h => h.Background is Avalonia.Media.IGradientBrush).Select(h => box.Document.GetText(h.Range.Start, h.Range.Length))];
    }

    /// A point of the window on the text of the notes, at a place in the Markdown.
    public static Point PointAt(this Window window, int offset)
    {
        var (notes, box) = (window.Notes(), window.Notes().Box());
        var was = box.Selection;
        notes.Select(offset, offset);
        notes.UpdateLayout();
        var caret = box.CaretRectangle;
        box.Selection = was;
        return box.TranslatePoint(new Point(caret.X + 1, caret.Center.Y), window)!.Value;
    }

    /// The same, at the start of a piece of the text.
    public static Point PointAt(this Window window, string text) => window.PointAt(window.Notes().Markdown!.IndexOf(text, StringComparison.Ordinal));
}
