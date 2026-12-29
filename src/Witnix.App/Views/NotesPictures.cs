using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Witnix.App.Theming;

namespace Witnix.App.Views;

/// The pictures in the notes of a recording (its screenshots), for the editor to show. Only a file
/// in the recording's folder is read: never the internet, nor another place of the computer. Of
/// what is not there the name shows, never its Markdown.
sealed class NotesPictures(string folder, FontFamily font)
{
    // as the notes write each one that shows, its file
    readonly Dictionary<string, string> files = [];

    /// The file of a picture that shows; null for anything else.
    public string? FileOf(string source) => files.GetValueOrDefault(source);

    public async Task<IImage?> LoadAsync(string source)
    {
        if (PathOf(source) is { } path && await Task.Run(() => TryLoad(path)) is { } bitmap)
        {
            files[source] = path;
            return new Picture(bitmap);
        }
        return new Missing(Path.GetFileName(source) is { Length: > 0 } name ? name : "…", font);
    }

    string? PathOf(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || folder.Length == 0) return null;
        try
        {
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(source)));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    static Bitmap? TryLoad(string path)
    {
        try
        {
            return new Bitmap(path);
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// Rounded, and no higher than most of the panel; the editor makes it no wider than the text.
    sealed class Picture(Bitmap bitmap) : IImage
    {
        const double MaxHeight = 520;

        public Size Size { get; } = bitmap.Size * Math.Min(1, MaxHeight / bitmap.Size.Height);

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            using (context.PushClip(new RoundedRect(destRect, 8)))
                context.DrawImage(bitmap, new Rect(bitmap.Size), destRect);
        }
    }

    /// The name of a picture that is not there.
    sealed class Missing : IImage
    {
        readonly string name;
        readonly FontFamily font;

        public Missing(string name, FontFamily font)
        {
            (this.name, this.font) = (name, font);
            var text = Text();
            Size = new Size(text.WidthIncludingTrailingWhitespace, text.Baseline); // the editor puts its bottom on the line's baseline
        }

        public Size Size { get; }

        FormattedText Text() => new(name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(font, FontStyle.Italic), 13, Themes.Brush("TextMuted"));

        public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
        {
            var text = Text(); // made here, it has the color of the theme there is now
            if (destRect.Width < Size.Width) (text.MaxTextWidth, text.MaxLineCount, text.Trimming) = (destRect.Width, 1, TextTrimming.CharacterEllipsis);
            context.DrawText(text, destRect.TopLeft);
        }
    }
}
