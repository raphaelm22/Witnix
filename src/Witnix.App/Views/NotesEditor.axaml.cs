using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using Mavalonia.Markdown.Controls;
using Mavalonia.Markdown.Controls.Rendered;
using Mavalonia.Markdown.Editing;
using Mavalonia.Markdown.Rendering;
using Mavalonia.Markdown.Rendering.Texts;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.Core.Recordings;

namespace Witnix.App.Views;

/// The notes, read and written in one place: formatted, with their pictures, never their Markdown.
/// The text is the Markdown property, as in the file: what is not edited stays as it was, to the
/// byte. Bold and the like are the editor's own; what makes a line a title, an item or a quote is
/// NotesFormat.
public sealed partial class NotesEditor : UserControl
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<NotesEditor, string?>(nameof(Markdown), defaultBindingMode: BindingMode.TwoWay);

    /// The times in the notes that are places in the audio; without it, times are only text.
    public static readonly StyledProperty<Func<string, IReadOnlyList<NoteTime>>?> FindTimesProperty =
        AvaloniaProperty.Register<NotesEditor, Func<string, IReadOnlyList<NoteTime>>?>(nameof(FindTimes));

    /// Runs with the seconds of the time clicked.
    public static readonly StyledProperty<ICommand?> PlayTimeProperty = AvaloniaProperty.Register<NotesEditor, ICommand?>(nameof(PlayTime));

    /// Where the pictures of the notes are: the recording's folder.
    public static readonly StyledProperty<string?> FolderProperty = AvaloniaProperty.Register<NotesEditor, string?>(nameof(Folder));

    /// The widest the text gets: a column in the middle, the scroll bar at the right edge.
    public static readonly StyledProperty<double> ColumnWidthProperty =
        AvaloniaProperty.Register<NotesEditor, double>(nameof(ColumnWidth), double.PositiveInfinity);

    public string? Markdown { get => GetValue(MarkdownProperty); set => SetValue(MarkdownProperty, value); }
    public Func<string, IReadOnlyList<NoteTime>>? FindTimes { get => GetValue(FindTimesProperty); set => SetValue(FindTimesProperty, value); }
    public ICommand? PlayTime { get => GetValue(PlayTimeProperty); set => SetValue(PlayTimeProperty, value); }
    public string? Folder { get => GetValue(FolderProperty); set => SetValue(FolderProperty, value); }
    public double ColumnWidth { get => GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }

    // what a link of the editor's leads to: a place in the audio (its seconds, and which of the
    // times it is: the same one can be written twice), or, for the title of what was added,
    // nowhere (it is how its line is written in no color, for Ink to write it)
    const string TimeLink = "witnix-time:", TitleLink = "witnix-title:";

    /// The text, the selection or the format of what is typed next is another.
    public event EventHandler? StateChanged;

    readonly RenderedEditorView view;
    readonly ScrollViewer scroll;
    readonly Ink ink;
    RenderedEditor? editor;
    NotesPictures? pictures;
    bool marking, reverting, blockTakenBack;

    public NotesEditor()
    {
        InitializeComponent();
        view = Box.GetLogicalDescendants().OfType<RenderedEditorView>().Single();
        scroll = (ScrollViewer)view.Parent!;
        Layers.Children.Add(ink = new Ink(this));
        // the editor's own styles name colors of the Fluent theme: these are the app's
        foreach (var (property, key) in new (AvaloniaProperty, string)[]
                 {
                     (RenderedMarkdownView.ForegroundProperty, "Text"), (RenderedMarkdownView.FaintForegroundProperty, "TextFaint"),
                     (RenderedMarkdownView.LinkForegroundProperty, "Accent"), (RenderedMarkdownView.CodeBackgroundProperty, "SurfaceHover"),
                     (RenderedMarkdownView.LineBrushProperty, "HairlineStrong"), (RenderedMarkdownView.SelectionBrushProperty, "Selection"),
                 })
            view.Bind(property, this.GetResourceObservable(key));
        view.HeadingFontSizes = [20, 15];
        view.MonospaceFontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        view.ColoursCode = false;

        Box.LinkClicked += OnLinkClicked;
        ActualThemeVariantChanged += (_, _) => MarkSoon();
        Box.AttachedToVisualTree += (_, _) => Follow();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => (reading, focused) = (!view.IsFocused, TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement()), RoutingStrategies.Tunnel);
        view.AddHandler(PointerMovedEvent, OnPointAt, RoutingStrategies.Bubble, handledEventsToo: true); // the view gives itself a cursor first
        view.PointerExited += (_, _) => Hover(null);
        view.GotFocus += (_, _) => OnCaretMoved();
        view.LostFocus += (_, _) => OnCaretMoved();
        view.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) ink.InvalidateVisual();
        };
        scroll.ScrollChanged += (_, _) => ink.InvalidateVisual();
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
            Items = { cut, copy, Item("text.paste", Key.V, PasteAsync), Item("notes.paste_text", Key.V, () => Box.PasteText(), KeyModifiers.Shift), new Separator(), Item("notes.select_all", Key.A, () => { Box.SelectAll(); return Task.CompletedTask; }) },
        };
        menu.Opening += (_, _) => cut.IsEnabled = copy.IsEnabled = !Box.Selection.IsEmpty;
        menu.Closed += (_, _) => Box.FocusTheView();
        return menu;

        static MenuItem Item(string text, Key key, Func<Task> run, KeyModifiers shift = KeyModifiers.None)
        {
            var item = new MenuItem { Header = Tr.Get(text), InputGesture = new KeyGesture(key, Shortcuts.Command | shift) };
            item.Click += async (_, _) => await WithTheClipboard(run);
            return item;
        }
    }

    /// The clipboard can be held by another program; an exception in what a key or a click runs would end the app.
    static async Task WithTheClipboard(Func<Task> run)
    {
        try { await run(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or InvalidOperationException or IOException or UnauthorizedAccessException) { }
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
        MarkSoon();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Start(Markdown ?? "");
        scroll.Offset = default;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Box is null) return; // still being made
        if (change.Property == MarkdownProperty) Take(Markdown ?? "");
        else if (change.Property == FindTimesProperty) MarkSoon();
        else if (change.Property == FolderProperty)
        {
            // another loader each time: two recordings can have pictures of the same name
            var its = pictures = new NotesPictures(Folder ?? "", view.FontFamily);
            Box.LoadImage = source => LoadPictureAsync(its, source);
        }
        else if (change.Property == BoundsProperty || change.Property == ColumnWidthProperty)
        {
            var side = Math.Max(24, (Bounds.Width - ColumnWidth) / 2);
            Box.Padding = new Thickness(side, 20, side, 40);
        }
    }

    /// The notes as they are now elsewhere. What was added at their end (an agent, a screenshot)
    /// is added here too, the caret and what can be undone staying as they are; a caret that was
    /// left at the end of the notes stays there.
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
        var atTheEnd = selection.IsEmpty && selection.Caret == Document.TextLength && !view.IsFocused;
        Document.UndoStack.StartUndoGroup();
        Document.Insert(Document.TextLength, block);
        Document.UndoStack.Push(new Added(this, block));
        Document.UndoStack.EndUndoGroup();
        Box.Selection = atTheEnd ? TextSelection.CaretAt(Document.TextLength) : selection;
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
        MarkSoon();
    }

    /// The editor behind the view is another for each document, and there is none out of a window.
    void Follow()
    {
        if (view.Editor == editor) return;
        editor?.Changed -= OnEditorChanged;
        editor = view.Editor;
        editor?.Changed += OnEditorChanged;
        OnEditorChanged(null, EventArgs.Empty);
    }

    void OnEditorChanged(object? sender, EventArgs e)
    {
        OnCaretMoved();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- what is marked in the text ----

    // drawn behind what is done: a line through the middle of each line of its text
    IBrush strike = Brushes.Transparent;
    IBrush? strikeOf;           // the color it was made of

    // behind the box of a task, in no color: they tell Ink where the boxes are, as the text moves
    static readonly IBrush BulletBox = new ImmutableSolidColorBrush(0x00000000), NumberedBox = new ImmutableSolidColorBrush(0x00000001);

    IReadOnlyList<NotesTitle> titles = [];
    NotesTitle? written;        // the title the caret is in, which shows as it is written
    string? lit, hovered;       // the time just gone to, and what is under the pointer

    /// Finds the addresses, the times, the titles and what is done again, once the text has stopped changing.
    void MarkSoon()
    {
        if (marking) return;
        marking = true;
        Dispatcher.UIThread.Post(Mark, DispatcherPriority.Background);
    }

    void Mark()
    {
        marking = false;
        var text = Document.Text;
        (titles, var tasks) = NotesFormat.TitlesAndTasks(text);
        written = WrittenTitle();
        if (Themes.Brush("Text") != strikeOf) (strikeOf, strike) = (Themes.Brush("Text"), Strike(Themes.Brush("Text")));
        // the hour in the title of what was added is not a place in the audio
        var links = NotesFormat.TextLinks(text, FindTimes).Where(l => !titles.Any(t => l.Start < t.Start + t.Length && t.Start < l.Start + l.Length))
            .Select((l, i) => (Range: Range(l.Start, l.Length), Target: l.Seconds is { } s ? $"{TimeTarget(s)}{i}" : l.Url, IsTime: l.Seconds is not null)).ToList();
        bool IsLit((SourceRange, string Target, bool IsTime) link) => link.IsTime && (link.Target == lit || link.Target == hovered);
        IReadOnlyList<SourceLink> leads = [.. titles.Where(t => t != written).Select(t => new SourceLink(Range(t.Start, t.Length), TitleLink + t.Text) { Foreground = Brushes.Transparent }),
            .. links.Select(l => new SourceLink(l.Range, l.Target) { Foreground = IsLit(l) ? Themes.Brush("OnAccent") : null })];
        // a time that plays is on a chip
        IReadOnlyList<SourceHighlight> behind = [.. links.Where(l => l.IsTime).Select(l => new SourceHighlight(l.Range, Themes.Brush(IsLit(l) ? "Accent" : "AccentSoft"))),
            .. tasks.Where(t => t is { Done: true, Length: > 0 }).Select(t => new SourceHighlight(Range(t.Start, t.Length), strike)),
            .. tasks.Select(t => new SourceHighlight(Range(t.Box, 3), t.Numbered ? NumberedBox : BulletBox))];
        // the editor moves what it has with the text, and lays all of it out again for what is new
        if (!Box.Links.SequenceEqual(leads)) Box.Links = leads;
        if (!Box.Highlights.SequenceEqual(behind)) Box.Highlights = behind;
        ink.InvalidateVisual();

        static SourceRange Range(int start, int length) => new(start, start + length);
    }

    static bool IsTime(string? target) => target?.StartsWith(TimeLink, StringComparison.Ordinal) == true;

    static string TimeTarget(double seconds) => string.Create(CultureInfo.InvariantCulture, $"{TimeLink}{seconds}@");

    static IBrush Strike(IBrush text)
    {
        const double from = 0.56, to = 0.62; // of the height of a line
        var ink = text is ISolidColorBrush { Color: var c } ? c : Colors.Gray;
        return new ImmutableLinearGradientBrush(
            [new(0, Colors.Transparent), new(from, Colors.Transparent), new(from, ink), new(to, ink), new(to, Colors.Transparent), new(1, Colors.Transparent)],
            startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
    }

    /// The caret is in this piece of the text, or what is selected starts there.
    bool IsWriting(SourceRange range) => view.IsFocused && Box.Selection.Anchor >= range.Start && Box.Selection.Anchor <= range.End;

    NotesTitle? WrittenTitle() => titles.Cast<NotesTitle?>().FirstOrDefault(t => IsWriting(new SourceRange(t!.Value.Start, t.Value.Start + t.Value.Length)));

    void OnCaretMoved()
    {
        if (WrittenTitle() != written) MarkSoon();
        ink.InvalidateVisual();
    }

    // ---- where the text leads ----

    // as the button was pressed on the notes: whether they were only read, and where the focus was
    bool reading;
    IInputElement? focused;

    async void OnLinkClicked(object? sender, LinkClickedEventArgs e)
    {
        e.Handled = true;
        if (TipOf(e.Target) is null) return;
        // going where it leads is not writing: the keys stay whose they were
        if (reading) TopLevel.GetTopLevel(this)?.FocusManager.Focus(focused);
        if (IsTime(e.Target))
            PlayTime?.Execute(double.Parse(e.Target.AsSpan(TimeLink.Length..e.Target.IndexOf('@')), CultureInfo.InvariantCulture));
        else if (pictures?.FileOf(e.Target) is { } file) (OpenFile ?? Open)(file);
        else if (TopLevel.GetTopLevel(this) is { } top)
        {
            var uri = new Uri(e.Target);
            await (OpenLink?.Invoke(uri) ?? top.Launcher.LaunchUriAsync(uri));
        }
    }

    /// In the program that shows pictures.
    static void Open(string file)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }

    /// The tests put here ones that open nothing.
    internal Func<Uri, Task<bool>>? OpenLink { get; set; }
    internal Action<string>? OpenFile { get; set; }

    /// What to say of what is under the pointer; null for what a click only puts the caret in.
    string? TipOf(string? target)
    {
        if (target is null || target.StartsWith(TitleLink, StringComparison.Ordinal)) return null;
        if (IsTime(target))
            return Box.Links.FirstOrDefault(l => l.Target == target) is { Target: not null } time ? Tr.Format("notes.time.tip", Document.GetText(time.Range.Start, time.Range.Length)) : null;
        if (pictures?.FileOf(target) is { } file) return Path.GetFileName(file);
        return Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri.ToString() : null;
    }

    static readonly Cursor Hand = new(StandardCursorType.Hand);

    void OnPointAt(object? sender, PointerEventArgs e) =>
        Hover(e.Properties.IsLeftButtonPressed ? null : TargetAt(view, e.GetPosition(view), e.KeyModifiers));

    /// A hand and a tip over what leads somewhere, and a time lights up.
    void Hover(string? target)
    {
        var tip = TipOf(target);
        if (tip is null) target = null;
        else view.Cursor = Hand;
        if (target == hovered) return;
        var was = hovered;
        hovered = target;
        ToolTip.SetTip(view, tip);
        if (IsTime(was) || IsTime(target)) Mark();
    }

    // ---- what is to be seen ----

    IDisposable? unlight;

    /// Where the notes say a time comes into sight, and its chip lights up for a moment.
    public void ShowTime(double seconds)
    {
        unlight?.Dispose();
        Mark();
        if (Box.Links.FirstOrDefault(l => l.Target.StartsWith(TimeTarget(seconds), StringComparison.Ordinal)) is not { Target: not null } time) return;
        lit = time.Target;
        Mark();
        unlight = DispatcherTimer.RunOnce(() =>
        {
            lit = null;
            Mark();
        }, TimeSpan.FromSeconds(1.6));
        if (PlaceInTheNotes(time.Range.Start) is not { } at) return;
        const double edge = 24;
        var (top, bottom) = (at.Top - scroll.Offset.Y, at.Bottom - scroll.Offset.Y);
        if (top < edge || bottom > scroll.Viewport.Height - edge) Motion.ScrollTo(scroll, at.Top - scroll.Viewport.Height / 3);
    }

    /// The last block that was added to the notes comes to the top.
    public void ShowLastAdded()
    {
        Mark();
        if (titles.Count > 0 && PlaceInTheNotes(titles[^1].Start) is { } at) scroll.Offset = new Vector(0, Math.Max(0, at.Top - view.Padding.Top));
    }

    /// Where a place in the Markdown is, from the top of the notes; null when they are not in a window.
    Rect? PlaceInTheNotes(int offset)
    {
        UpdateLayout();
        return editor is null ? null : PlaceOf(view, editor.Rendered, offset);
    }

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
        else if (view.IsFocused && Application.Current?.PlatformSettings?.HotkeyConfiguration.Paste.Any(g => g.Matches(e)) == true)
        {
            e.Handled = true;
            _ = WithTheClipboard(PasteAsync);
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

    // ---- pasting ----

    /// A picture could not be saved in the recording's folder.
    public event EventHandler<Exception>? PasteFailed;

    string? pasted; // the last picture pasted, until it shows

    /// The editor pastes text, formatted or not, and knows nothing of pictures.
    async Task PasteAsync()
    {
        if (!await PastePicturesAsync()) await Box.Paste();
    }

    /// Pictures on the clipboard, or files of them, go to the recording's folder and show at the
    /// caret. False when there are none. Beside text a picture is only another look of it, as of
    /// the cells of a spreadsheet: the text is what is pasted.
    async Task<bool> PastePicturesAsync()
    {
        if (Folder is not { Length: > 0 } folder || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        using var data = await clipboard.TryGetDataAsync();
        if (data is null) return false;
        Func<string[]> save;
        if (await data.TryGetFilesAsync() is { Length: > 0 } items && items.OfType<IStorageFile>().Select(f => f.TryGetLocalPath()).OfType<string>().Where(Screenshots.IsPicture).ToArray() is { Length: > 0 } files)
            save = () => [.. files.Select(f => Screenshots.Copy(folder, f))];
        else if (string.IsNullOrWhiteSpace(await data.TryGetTextAsync()) && await data.TryGetBitmapAsync() is { } picture)
            save = () => { using (picture) return [Screenshots.Save(folder, picture)]; };
        else return false;

        string[] names;
        try
        {
            names = await Task.Run(save);
        }
        catch (Exception e)
        {
            PasteFailed?.Invoke(this, e);
            return true;
        }
        if (Folder == folder) InsertPictures(names); // else another recording was opened meanwhile
        return true;
    }

    void InsertPictures(string[] names)
    {
        if (editor is null) return;
        pasted = names[^1];
        var written = string.Join("\n\n", names.Select(n => $"![]({n})"));
        if (editor.CaretPosition.Block is Mavalonia.Markdown.Rendering.Blocks.CodeBlock)
        {
            // in code it would be its Markdown that shows
            var (edits, caret) = NotesFormat.InsertBlock(Document.Text, SelectionEnd, written);
            Make(edits, caret);
            return;
        }
        editor.Paste(written);
        Select(SelectionEnd, SelectionEnd);
        BringTheCaretIntoView();
    }

    /// The caret after a picture just pasted is in sight once the picture has its height.
    async Task<IImage?> LoadPictureAsync(NotesPictures from, string source)
    {
        var picture = await from.LoadAsync(source);
        if (source == pasted)
        {
            pasted = null;
            Dispatcher.UIThread.Post(BringTheCaretIntoView, DispatcherPriority.Background);
        }
        return picture;
    }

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
