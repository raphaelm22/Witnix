using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Mavalonia.Markdown.Controls;
using Mavalonia.Markdown.Controls.Rendered;
using Mavalonia.Markdown.Rendering;
using Witnix.App.Theming;

namespace Witnix.App.Views;

partial class NotesEditor
{
    /// What the notes show and the editor has no way to: the title of what was added, small and
    /// under a rule, over its line, which is written in no color; the app's box of a task, over
    /// the editor's and its bullet; and what is done, faint. All is where the text is, and takes
    /// no room of its own.
    sealed class Ink : Control
    {
        readonly NotesEditor notes;

        public Ink(NotesEditor notes)
        {
            this.notes = notes;
            IsHitTestVisible = false;
            ClipToBounds = true;
        }

        public override void Render(DrawingContext context)
        {
            var view = notes.view;
            if (notes.editor is not { } editor || !view.IsMeasureValid || view.TranslatePoint(default, this) is not { } origin) return;
            var seen = new Rect(Bounds.Size).Translate(-origin);
            using var _ = context.PushTransform(Matrix.CreateTranslation(origin));

            using var space = new TextLayout(" ", new Typeface(view.FontFamily), view.FontSize, null);
            foreach (var box in notes.Box.Highlights.Where(h => h.Background == BulletBox || h.Background == NumberedBox)) DrawBox(box);
            foreach (var done in notes.Box.Highlights.Where(h => h.Background == notes.strike))
            {
                if (notes.IsWriting(done.Range)) continue; // under it the caret could not be seen
                if (Lines(done.Range) is { } text) context.DrawRectangle(new SolidColorBrush(Color("SurfaceLow"), 0.5), null, text);
            }
            foreach (var link in notes.Box.Links)
            {
                if (!link.Target.StartsWith(TitleLink, StringComparison.Ordinal) || Lines(link.Range) is not { } line) continue;
                using var title = new TextLayout(link.Target[TitleLink.Length..], new Typeface(view.FontFamily, weight: FontWeight.SemiBold), 11.5,
                    Themes.Brush("TextMuted"), textWrapping: TextWrapping.Wrap, maxWidth: line.Width);
                var top = line.Bottom - 3 - title.Height;
                if (link.Range.Start > 0) context.FillRectangle(Themes.Brush("HairlineStrong"), new Rect(line.X, Math.Round(origin.Y + top - 7) - origin.Y, line.Width, 1));
                title.Draw(context, new Point(line.X, top));
            }

            // where the editor has it: before the text, as wide as 0.9 of its size and a space
            void DrawBox(SourceHighlight box)
            {
                // an edit can have cut the box in two: its place is found again in a moment
                if (box.Range.Length != 3 || box.Range.End >= notes.Document.TextLength) return;
                var text = PlaceOf(view, editor.Rendered, box.Range.End + 1);
                if (text.Top > seen.Bottom || text.Bottom < seen.Top) return;
                var side = view.FontSize * 0.9;
                var at = new Point(text.X - space.WidthIncludingTrailingWhitespace - side, text.Bottom - space.Height + space.Baseline - side * 0.85);
                var bullet = box.Background == BulletBox ? view.FontSize * 24 / 14 : 1; // the room it is in
                context.FillRectangle(Themes.Brush("SurfaceLow"), new Rect(at.X - bullet, text.Top, bullet + side + 1, text.Height));

                var done = notes.Document.GetCharAt(box.Range.Start + 1) != ' ';
                var color = Themes.Brush(done ? "Accent" : "TextFaint");
                context.DrawRectangle(done ? color : null, new Pen(color, side / 11), new RoundedRect(new Rect(at, new Size(side, side)).Deflate(side / 22), side / 4));
                if (!done) return;
                var tick = new Pen(Themes.Brush("OnAccent"), side / 9, lineCap: PenLineCap.Round);
                context.DrawLine(tick, Inside(0.26, 0.52), Inside(0.44, 0.70));
                context.DrawLine(tick, Inside(0.44, 0.70), Inside(0.76, 0.30));

                Point Inside(double x, double y) => at + new Point(side * x, side * y);
            }

            // the lines of a piece of the text, up to where any line ends; null when out of sight
            Rect? Lines(SourceRange range)
            {
                var first = PlaceOf(view, editor.Rendered, range.Start);
                if (first.Top > seen.Bottom) return null;
                var last = PlaceOf(view, editor.Rendered, range.End);
                return last.Bottom < seen.Top ? null : new Rect(first.X, first.Top, Math.Max(1, view.Bounds.Width - view.Padding.Right - first.X), last.Bottom - first.Top);
            }
        }

        static Color Color(string key) => Themes.Brush(key) is ISolidColorBrush { Color: var color } ? color : default;
    }

    // ---- what the editor knows and does not say: to be looked at when its package changes ----

    const string Caret = "Mavalonia.Markdown.Editing.Caret, Mavalonia.Markdown";

    /// Where a place in the Markdown is drawn, in the view.
    static Rect PlaceOf(RenderedMarkdownView view, RenderedMarkdown rendered, int offset) => CaretRectangleAt(view, CaretAt(rendered, offset));

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType(Caret)]
    static extern object CaretAt(RenderedMarkdown rendered, int offset);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaretRectangleAt")]
    static extern Rect CaretRectangleAt(RenderedMarkdownView view, [UnsafeAccessorType(Caret)] object caret);

    /// Where what can be clicked at a point of the view leads.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TargetAt")]
    static extern string? TargetAt(RenderedMarkdownView view, Point point, KeyModifiers modifiers);
}
