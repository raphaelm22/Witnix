using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using Mavalonia.Markdown.Controls;
using Mavalonia.Markdown.Controls.Rendered;
using Mavalonia.Markdown.Editing;
using Mavalonia.Markdown.Rendering;
using Mavalonia.Markdown.Rendering.Texts;
using Witnix.App.Localization;
using Witnix.Core.Recordings;

namespace Witnix.App.Views;

/// The notes while they are written: formatted, never their Markdown (but for a picture, which
/// MarkdownView shows when they are read). The text is the Markdown property, as in the file:
/// what is not edited stays as it was, to the byte. Bold and the like are the editor's own; what
/// makes a line a title, an item or a quote is NotesFormat.
public sealed partial class NotesEditor : UserControl
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<NotesEditor, string?>(nameof(Markdown), defaultBindingMode: BindingMode.TwoWay);

    /// The times in the notes that are places in the audio; without it, times are only text.
    public static readonly StyledProperty<Func<string, IReadOnlyList<NoteTime>>?> FindTimesProperty =
        MarkdownView.FindTimesProperty.AddOwner<NotesEditor>();

    /// Runs with the seconds of the time clicked.
    public static readonly StyledProperty<ICommand?> PlayTimeProperty = MarkdownView.PlayTimeProperty.AddOwner<NotesEditor>();

    /// The widest the text gets: a column in the middle, the scroll bar at the right edge.
    public static readonly StyledProperty<double> ColumnWidthProperty =
        AvaloniaProperty.Register<NotesEditor, double>(nameof(ColumnWidth), double.PositiveInfinity);

    public string? Markdown { get => GetValue(MarkdownProperty); set => SetValue(MarkdownProperty, value); }
    public Func<string, IReadOnlyList<NoteTime>>? FindTimes { get => GetValue(FindTimesProperty); set => SetValue(FindTimesProperty, value); }
    public ICommand? PlayTime { get => GetValue(PlayTimeProperty); set => SetValue(PlayTimeProperty, value); }
    public double ColumnWidth { get => GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }

    const string TimeLink = "witnix-time:";

    /// The text, the selection or the format of what is typed next is another.
    public event EventHandler? StateChanged;

    readonly RenderedEditorView view;
    RenderedEditor? editor;
    bool linking, reverting, blockTakenBack;

    public NotesEditor()
    {
        InitializeComponent();
        view = Box.GetLogicalDescendants().OfType<RenderedEditorView>().Single();
        // the editor's own styles name colors of the Fluent theme: these are the app's
        foreach (var (property, key) in new (AvaloniaProperty, string)[]
                 {
                     (RenderedMarkdownView.ForegroundProperty, "Text"), (RenderedMarkdownView.FaintForegroundProperty, "TextFaint"),
                     (RenderedMarkdownView.LinkForegroundProperty, "Accent"), (RenderedMarkdownView.CodeBackgroundProperty, "SurfaceHover"),
                     (RenderedMarkdownView.LineBrushProperty, "HairlineStrong"), (RenderedMarkdownView.SelectionBrushProperty, "Selection"),
                 })
            view.Bind(property, this.GetResourceObservable(key));
        view.HeadingFontSizes = [20, 15];
        view.MonospaceFontFamily = MarkdownView.Mono;
        view.ColoursCode = false;

        Box.LinkClicked += OnLinkClicked;
        ActualThemeVariantChanged += (_, _) => LinkSoon();
        Box.AttachedToVisualTree += (_, _) => Follow();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        ContextFlyout = null;
        Box.ContextFlyout = MakeMenu();
        Start("");
    }

    MenuFlyout MakeMenu()
    {
        var cut = Item("text.cut", Key.X, () => Box.Cut());
        var copy = Item("text.copy", Key.C, () => Box.Copy());
        var menu = new MenuFlyout
        {
            Items = { cut, copy, Item("text.paste", Key.V, () => Box.Paste()), Item("notes.paste_text", Key.V, () => Box.PasteText(), KeyModifiers.Shift), new Separator(), Item("notes.select_all", Key.A, () => { Box.SelectAll(); return Task.CompletedTask; }) },
        };
        menu.Opening += (_, _) => cut.IsEnabled = copy.IsEnabled = !Box.Selection.IsEmpty;
        menu.Closed += (_, _) => Box.FocusTheView();
        return menu;

        static MenuItem Item(string text, Key key, Func<Task> run, KeyModifiers shift = KeyModifiers.None)
        {
            var item = new MenuItem { Header = Tr.Get(text), InputGesture = new KeyGesture(key, Shortcuts.Command | shift) };
            // the clipboard can be held by another program; an exception here would end the app
            item.Click += async (_, _) =>
            {
                try { await run(); }
                catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
            };
            return item;
        }
    }

    // ---- the text ----

    TextDocument Document => Box.Document;

    /// Another document: nothing to undo, so that undoing never brings what another recording had.
    void Start(string text)
    {
        Box.Document.TextChanged -= OnTextChanged;
        Box.Document = new TextDocument(text);
        Box.Document.TextChanged += OnTextChanged;
        Follow();
        LinkSoon();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Start(Markdown ?? "");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Box is null) return; // still being made
        if (change.Property == MarkdownProperty) Take(Markdown ?? "");
        else if (change.Property == FindTimesProperty) LinkSoon();
        else if (change.Property == BoundsProperty || change.Property == ColumnWidthProperty)
        {
            var side = Math.Max(24, (Bounds.Width - ColumnWidth) / 2);
            Box.Padding = new Thickness(side, 20, side, 40);
        }
    }

    /// The notes as they are now elsewhere. What was added at their end (an agent, a screenshot)
    /// is added here too, the caret and what can be undone staying as they are.
    void Take(string text)
    {
        var mine = Document.Text;
        if (text == mine) return;
        if (mine.Length == 0 || !text.StartsWith(mine, StringComparison.Ordinal)) Start(text);
        else AddAtTheEnd(text[mine.Length..]);
    }

    void AddAtTheEnd(string block)
    {
        var selection = Box.Selection;
        Document.UndoStack.StartUndoGroup();
        Document.Insert(Document.TextLength, block);
        Document.UndoStack.Push(new Added(this, block));
        Document.UndoStack.EndUndoGroup();
        Box.Selection = selection;
    }

    /// Tells that undoing has taken back what was added from outside, not what was typed.
    sealed class Added(NotesEditor owner, string block) : IUndoableOperation
    {
        public void Undo()
        {
            owner.blockTakenBack = true;
            owner.block = block;
        }

        public void Redo() { }
    }

    string block = "";

    /// Undoes what was typed. What came from outside is not the person's to undo: it stays, at the
    /// end, and what was typed before it is undone.
    public void Undo()
    {
        if (editor is null) return;
        reverting = true;
        var kept = "";
        var selection = Box.Selection;
        try
        {
            do
            {
                blockTakenBack = false;
                if (!Document.UndoStack.CanUndo) break;
                editor.Undo();
                if (blockTakenBack) kept = block + kept;
                else selection = Box.Selection; // where something was undone
            } while (blockTakenBack);
            if (kept.Length > 0) AddAtTheEnd(kept);
            Box.Selection = selection;
        }
        finally
        {
            reverting = false;
        }
        OnTextChanged(null, EventArgs.Empty);
        BringTheCaretIntoView();
    }

    void OnTextChanged(object? sender, EventArgs e)
    {
        if (reverting) return;
        SetCurrentValue(MarkdownProperty, Document.Text);
        LinkSoon();
    }

    /// The editor behind the view is another for each document, and there is none out of a window.
    void Follow()
    {
        if (view.Editor == editor) return;
        editor?.Changed -= OnEditorChanged;
        editor = view.Editor;
        editor?.Changed += OnEditorChanged;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    void OnEditorChanged(object? sender, EventArgs e) => StateChanged?.Invoke(this, EventArgs.Empty);

    // ---- where the text leads ----

    /// Finds the addresses and times again, once the text has stopped changing.
    void LinkSoon()
    {
        if (linking) return;
        linking = true;
        Dispatcher.UIThread.Post(() =>
        {
            linking = false;
            var links = NotesFormat.TextLinks(Document.Text, FindTimes);
            Box.Links = [.. links.Select(l => new SourceLink(new SourceRange(l.Start, l.Start + l.Length),
                l.Seconds is { } s ? TimeLink + s.ToString(CultureInfo.InvariantCulture) : l.Url))];
            // as they are read: a time that plays is on a chip
            Box.Highlights = [.. links.Where(l => l.Seconds is not null).Select(l => new SourceHighlight(new SourceRange(l.Start, l.Start + l.Length), Theming.Themes.Brush("AccentSoft")))];
        }, DispatcherPriority.Background);
    }

    async void OnLinkClicked(object? sender, LinkClickedEventArgs e)
    {
        e.Handled = true;
        if (e.Target.StartsWith(TimeLink, StringComparison.Ordinal))
        {
            if (double.TryParse(e.Target.AsSpan(TimeLink.Length), CultureInfo.InvariantCulture, out var seconds)) PlayTime?.Execute(seconds);
            return;
        }
        if (Uri.TryCreate(e.Target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" && TopLevel.GetTopLevel(this) is { } top)
            await (OpenLink?.Invoke(uri) ?? top.Launcher.LaunchUriAsync(uri));
    }

    /// The tests put here one that opens nothing.
    internal Func<Uri, Task<bool>>? OpenLink { get; set; }

    // ---- the caret ----

    public int SelectionStart => Math.Min(Box.Selection.Anchor, Box.Selection.Caret);
    public int SelectionEnd => Math.Max(Box.Selection.Anchor, Box.Selection.Caret);

    public void Select(int start, int end)
    {
        Box.Selection = new TextSelection(Math.Clamp(start, 0, Document.TextLength), Math.Clamp(end, 0, Document.TextLength));
    }

    public void FocusText() => Box.FocusTheView();

    public void BringTheCaretIntoView()
    {
        UpdateLayout();
        view.BringIntoView(CaretInTheView());
    }

    /// Scrolls so that the caret is <paramref name="y"/> down from the top of the editor: where the
    /// same text was in the notes as they were read.
    public void PutTheCaretAt(double y)
    {
        UpdateLayout();
        if (Box.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
        scroll.Offset = new Vector(0, Math.Clamp(scroll.Offset.Y + Box.CaretRectangle.Center.Y - y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
    }

    Rect CaretInTheView() => Box.CaretRectangle.Translate(-view.TranslatePoint(default, Box)!.Value).Inflate(new Thickness(0, 4));

    /// Tab where it has nothing to indent goes on to the next control, as in any other box.
    void OnKey(object? sender, KeyEventArgs e)
    {
        if (editor is null) return;
        if (Application.Current?.PlatformSettings?.HotkeyConfiguration.Undo.Any(g => g.Matches(e)) == true)
        {
            e.Handled = true;
            Undo();
        }
        else if (e is { Key: Key.Tab, KeyModifiers: KeyModifiers.None or KeyModifiers.Shift } && editor.CaretPosition.Block is not (Mavalonia.Markdown.Rendering.Blocks.TableCell or Mavalonia.Markdown.Rendering.Blocks.CodeBlock))
        {
            var back = e.KeyModifiers == KeyModifiers.Shift;
            if (back ? editor.CanOutdent : editor.CanIndent) return;
            e.Handled = true;
            MoveOn?.Invoke(this, back);
        }
    }

    /// Tab, or Shift+Tab (true), leaves the text.
    public event EventHandler<bool>? MoveOn;

    // ---- the format ----

    /// What the lines selected are.
    public NotesFormatState State => NotesFormat.StateOf(Document.Text, SelectionStart, SelectionEnd);

    /// Whether what is selected, or typed next, is bold, italic...
    public bool Has(TextFormats format) => editor is not null && HasFormat(editor, format);

    // the editor's own menu asks this, the public surface does not have it
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Has")]
    static extern bool HasFormat(RenderedEditor editor, TextFormats format);

    public void Toggle(TextFormats format)
    {
        Box.ToggleFormat(format);
        StateChanged?.Invoke(this, EventArgs.Empty); // what is typed next changes no text
    }

    public void SetStyle(NoteStyle style) => Make((notes, start, end) => NotesFormat.SetStyle(notes, start, end, style));
    public void ToggleList(NoteList list) => Make((notes, start, end) => NotesFormat.ToggleList(notes, start, end, list));
    public void ToggleQuote() => Make(NotesFormat.ToggleQuote);
    public void ToggleTicks() => Make(NotesFormat.ToggleTicks);

    void Make(Func<string, int, int, IReadOnlyList<TextEdit>> format) => Make(format(Document.Text, SelectionStart, SelectionEnd));

    /// One thing to undo; the same text stays selected.
    void Make(IReadOnlyList<TextEdit> edits, int? caret = null)
    {
        if (edits.Count == 0) return;
        var selection = caret is { } at ? TextSelection.CaretAt(at)
            : new TextSelection(NotesFormat.Map(edits, Box.Selection.Anchor), NotesFormat.Map(edits, Box.Selection.Caret));
        using (Document.RunUpdate())
            foreach (var edit in edits.Reverse()) Document.Replace(edit.Start, edit.Length, edit.Text);
        Box.Selection = selection;
        BringTheCaretIntoView();
    }

    public void InsertRule()
    {
        var (edits, caret) = NotesFormat.InsertRule(Document.Text, SelectionEnd);
        Make(edits, caret);
    }

    /// At the caret, or after what is selected, apart from a word right before it.
    public void InsertTime(string time)
    {
        Select(SelectionEnd, SelectionEnd);
        var before = SelectionEnd > 0 ? Document.GetCharAt(SelectionEnd - 1) : ' ';
        editor?.Type((char.IsWhiteSpace(before) || before == '(' ? "" : " ") + time + " ");
        BringTheCaretIntoView();
    }

    // ---- links ----

    /// The link the caret or the selection is in; else a new one, over what is selected. Null when
    /// that has more than one line: a link is in one.
    public NotesLink? LinkToEdit()
    {
        var (start, end) = (SelectionStart, SelectionEnd);
        var notes = Document.Text;
        if (NotesFormat.LinkAt(notes, start) is { } link && end <= link.Start + link.Length) return link;
        // a double click takes the space after the word too
        while (end > start && char.IsWhiteSpace(notes[end - 1])) end--;
        while (start < end && char.IsWhiteSpace(notes[start])) start++;
        if (notes.AsSpan(start, end - start).IndexOfAny('\r', '\n') >= 0) return null;
        using var piece = new RenderedEditor(Document, new TextSelection(start, end));
        return new NotesLink(start, end - start, piece.SelectedMarkdown, piece.SelectedText, "");
    }

    public bool InALink => NotesFormat.LinkAt(Document.Text, SelectionStart) is { } link && SelectionEnd <= link.Start + link.Length;

    /// Writes the link; words left as they were keep their bold and the like.
    public void SetLink(NotesLink link, string text, string url)
    {
        if (text.Length == 0) text = url[(url.StartsWith("mailto:", StringComparison.Ordinal) ? 7 : url.IndexOf("//", StringComparison.Ordinal) + 2)..];
        // one link can not be in another
        var written = text == link.Text && link.Label.Length > 0 && !link.Label.Contains("](", StringComparison.Ordinal) ? $"[{link.Label}]({url})" : NotesFormat.Link(text, url);
        if (link.Url.Length > 0)
        {
            Make([new TextEdit(link.Start, link.Length, written)], link.Start + written.Length);
            return;
        }
        Select(link.Start, link.Start + link.Length);
        editor?.Paste(written);
        Select(SelectionEnd, SelectionEnd);
    }

    public void RemoveLink(NotesLink link) => Make([new TextEdit(link.Start, link.Length, link.Label)], link.Start + link.Label.Length);

    /// A piece of notes as Markdown by itself: its bold closed, its items items.
    public static string Piece(string notes, int start, int end)
    {
        using var piece = new RenderedEditor(new TextDocument(notes), new TextSelection(start, end));
        return piece.SelectedMarkdown;
    }
}
