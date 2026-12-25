using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mavalonia.Markdown.Controls;
using Mavalonia.Markdown.Controls.Rendered;
using Mavalonia.Markdown.Rendering.Texts;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using MarkdownView = Witnix.App.Views.MarkdownView;

namespace Witnix.App.Tests;

/// Writing in the notes, formatted, and the bar over them.
public class NotesEditorTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-notes-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    RecordingFolder Make(string name, string notes, bool audio = false)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var started = new DateTime(2026, 10, 23, 10, 0, 0);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 30 * 60, new Dictionary<string, string>());
        meta.Name = name;
        rec.WriteMetadata(meta);
        if (audio) File.WriteAllBytes(rec.PathOf("combined_audio.wav"), []);
        if (notes.Length > 0) File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), notes);
        return rec;
    }

    sealed record Opened(MainWindow Window, MainViewModel Vm, FakeHost Host, RecordingFolder Folder, FakePlayer Player)
    {
        public RecordingViewModel Rec => Vm.Selected!;
        public NotesEditor Editor => Window.FindDescendant<NotesEditor>("NotesEditor")!;
        public MarkdownView View => Window.FindDescendant<MarkdownView>("NotesView")!;
        public NotesFormatBar Bar => Window.FindDescendant<NotesFormatBar>("NotesFormat")!;
        public Button Tool(string name) => Window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
        public List<string> Saved => [.. Host.Calls.Where(c => c.StartsWith("notes ", StringComparison.Ordinal)).Select(c => c[6..])];
        public bool InTheText => Window.FocusManager!.GetFocusedElement() is RenderedEditorView;
        public string? Focused => Window.FocusManager!.GetFocusedElement() is Control c ? c.Name ?? c.GetType().Name : null;
        public string Selected => Rec.Notes[Editor.SelectionStart..Editor.SelectionEnd];

        /// Selects the text, or puts the caret after it, writing.
        public void Write(string? select = null, bool after = false)
        {
            Rec.EditingNotes = true;
            Run();
            var at = select is null ? Rec.Notes.Length : Rec.Notes.IndexOf(select, StringComparison.Ordinal);
            Editor.Select(after ? at + select!.Length : at, at + (select?.Length ?? 0));
            Editor.FocusText();
            Run();
        }

        public void Click(string tool)
        {
            var button = Tool(tool);
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), Window)!.Value;
            ClickAt(at);
        }

        public void ClickAt(Point at)
        {
            Window.MouseMove(at);
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
            Run();
        }

        public void Type(string text)
        {
            Window.KeyTextInput(text);
            Run();
        }

        public void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Run();
        }

        /// A point on the text of the editor, at a place in the Markdown.
        public Point PointAt(int offset)
        {
            var (start, end) = (Editor.SelectionStart, Editor.SelectionEnd);
            Editor.Select(offset, offset);
            Editor.UpdateLayout();
            var box = Editor.GetVisualDescendants().OfType<MarkdownEditor>().Single();
            var caret = box.CaretRectangle;
            Editor.Select(start, end);
            return box.TranslatePoint(new Point(caret.X + 1, caret.Center.Y), Window)!.Value;
        }
    }

    static void Run()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// What appears slides into its place: for what looks at where things are.
    static async Task SettleAsync()
    {
        Run();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Run();
    }

    async Task<Opened> OpenAsync(string notes, bool audio = false, string language = "pt-BR", double width = 1240)
    {
        var folder = Make("recording_20261023_100000", notes, audio);
        Tr.Instance.Use(language);
        var player = new FakePlayer();
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), player);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = 800 };
        window.Show();
        Run();
        return new Opened(window, vm, host, folder, player);
    }

    /// Every kind of block the two views draw; each word with a number is there once.
    const string EveryBlock = """
        # Title1 of the meeting2
        First3 paragraph, long enough to go to a second line in the narrow panel4, with **bold5 words6** and *italic7* and ~~struck8~~ and `code9` in it, and then some10.
        A line11 break and a [link12 of a few words13](https://example.com) and then14 https://example.com/a/long/address15 and more16.

        ## Smaller17
        - item18 with **bold19** in it
        - item20 long enough to go to a second line in the narrow panel, as some do21
          - inner22
            - deeper23
              - deepest24
        - last25

          its second paragraph26

        1. one27
        2. two28

        - [ ] task29 long enough to go to a second line in the narrow panel, as some do30
        - [x] done31

        ### Third32
        > quoted33 words
        >
        > and more34

        ```
        block35 of code
        second36
        ```

        ---

        | name37 | value38 |
        |---|---|
        | row39 | with a **long40** text that takes more than a line of the cell41 |
        | row42 | x43 |

        #### Fourth44
        Before45 what was added.

        ── Summary · Claude Code · 2026-12-08 11:40 ──
        added46 by it
        ## Added47
        - added48

        ── Prompt · me ──
        short49

        The end50.
        """;

    /// The two views are two controls: were they not alike, a click in the notes would seem to change the font.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_text_stays_where_it_is_when_the_editor_opens(bool expanded) => Ui(async () =>
    {
        var o = await OpenAsync(EveryBlock.ReplaceLineEndings("\n"));
        if (expanded) o.Rec.ToggleNotesExpandedCommand.Execute(null);
        await SettleAsync();
        var words = System.Text.RegularExpressions.Regex.Matches(o.Rec.Notes, @"[A-Za-z]+(\d\d?)\b").Select(m => m.Value).Where(w => w.Length > 2).ToList();
        var read = words.ToDictionary(w => w, w => ReadAt(o, w));
        Screenshot(o.Window, $"notes-every-block-{expanded}-read");
        o.ClickAt(read["First3"]!.Value);
        Assert.True(o.Rec.EditingNotes);
        Screenshot(o.Window, $"notes-every-block-{expanded}-write");

        var moved = (from w in words
                     let off = o.PointAt(o.Rec.Notes.IndexOf(w, StringComparison.Ordinal)) - new Point(1, 0) - read[w]
                     where off is not { } d || Math.Abs(d.X) > 0.5 || Math.Abs(d.Y) > 0.5
                     select $"{w}: {off?.X:0.0}, {off?.Y:0.0}").ToList();
        Assert.True(moved.Count == 0, string.Join('\n', moved));
        o.Window.Close();
    });

    /// Links and code are part of the text that is read: a link opens, code is typed in where it was clicked.
    [Fact]
    public Task Links_and_code_are_read_as_text() => Ui(async () =>
    {
        var o = await OpenAsync("um [site **oficial**](https://example.com/a) dois `var x = 1` tres [nota](outra.md)\n\n<https://example.com/b>\n\n| a | |\n|---|---|\n| | |\n| celula |");
        await SettleAsync();
        List<Uri> opened = [];
        o.View.OpenLink = uri => { opened.Add(uri); return Task.FromResult(true); };
        var block = o.View.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        Assert.Equal("um site oficial dois var x = 1 tres nota", block.Inlines!.Text);

        Point On(string word) => ReadAt(o, word)!.Value + new Point(3, 0);
        o.Window.MouseMove(On("oficial"));
        Run();
        Assert.Equal("https://example.com/a", ToolTip.GetTip(block));
        o.ClickAt(On("oficial"));
        o.ClickAt(On("example.com/b"));
        Assert.Equal(["https://example.com/a", "https://example.com/b"], opened.Select(u => u.ToString()));
        Assert.False(o.Rec.EditingNotes);

        // a drag over them selects their words
        o.Window.MouseDown(On("um") - new Point(3, 0), MouseButton.Left);
        o.Window.MouseMove(On("dois"));
        o.Window.MouseMove(On("tres") - new Point(3, 0));
        o.Window.MouseUp(On("tres") - new Point(3, 0), MouseButton.Left);
        Run();
        Assert.Equal("um site oficial dois var x = 1 ", o.View.SelectedText());
        Assert.Equal((0, o.Rec.Notes.IndexOf("tres", StringComparison.Ordinal)), o.View.SelectedRange());

        o.ClickAt(On("nota")); // it leads to nothing that opens
        Assert.True(o.Rec.EditingNotes);
        o.Rec.EditingNotes = false;
        Run();
        o.ClickAt(ReadAt(o, "x = 1")!.Value + new Point(1, 0));
        Assert.Equal(o.Rec.Notes.IndexOf("x = 1", StringComparison.Ordinal), o.Editor.SelectionStart);
        Assert.Equal(2, opened.Count);
        o.Window.Close();
    });

    /// Where a word of the notes is read: its left, in the middle of its line.
    static Point? ReadAt(Opened o, string word)
    {
        var block = o.View.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(t => (t.Inlines?.Count > 0 ? t.Inlines.Text : t.Text)?.Contains(word) == true);
        if (block is null) return null;
        var r = block.TextLayout.HitTestTextPosition((block.Inlines?.Count > 0 ? block.Inlines.Text : block.Text)!.IndexOf(word, StringComparison.Ordinal));
        return block.TranslatePoint(new Point(r.X + block.Padding.Left, r.Center.Y + block.Padding.Top), o.Window)!.Value;
    }

    /// AC1, AC6: only the formatted text is seen while writing, and Ctrl+B is bold there.
    [Fact]
    public Task Writing_shows_the_notes_formatted() => Ui(async () =>
    {
        var o = await OpenAsync("# Metas\n- **um** e dois\n- [ ] tarefa\n");
        var line = o.View.GetVisualDescendants().OfType<SelectableTextBlock>().First(t => t.Inlines?.Text?.Contains("dois") == true);
        o.ClickAt(line.TranslatePoint(new Point(line.Bounds.Width - 2, line.Bounds.Height / 2), o.Window)!.Value);

        Assert.True(o.Rec.EditingNotes);
        Assert.Equal("RenderedView", o.Focused);
        var shown = o.Editor.GetVisualDescendants().OfType<MarkdownEditor>().Single().PlainText.Value;
        Assert.DoesNotContain("#", shown);
        Assert.DoesNotContain("*", shown);
        Assert.DoesNotContain("[ ]", shown);

        var folded = o.Vm.SidebarCollapsed;
        o.Press(Key.B, RawInputModifiers.Control);
        o.Type("três");
        Assert.Equal("# Metas\n- **um** e dois**três**\n- [ ] tarefa\n", o.Rec.Notes);
        Assert.Equal(folded, o.Vm.SidebarCollapsed);
        o.Window.Close();
    });

    /// AC2: what is not changed is not written.
    [Theory]
    [InlineData("um\r\ndois\r\n\r\n* a\r\n\r\n\r\n__b__ \\* &amp;  \r\nTítulo\r\n===\r\n")]
    [InlineData("\n\n  recuado\n\ttab\n1) um\n")]
    public Task Going_in_and_out_leaves_the_file_as_it_was(string notes) => Ui(async () =>
    {
        var o = await OpenAsync(notes);
        o.Write();
        o.Press(Key.Left);
        Assert.Equal(notes, o.Rec.Notes);
        o.Window.FindDescendant<TextBox>("SearchBox")!.Focus();
        Run();

        Assert.False(o.Rec.EditingNotes);
        Assert.Empty(o.Saved);
        o.Window.Close();
    });

    /// AC3
    [Fact]
    public Task Bold_twice_goes_and_comes_with_the_word_selected() => Ui(async () =>
    {
        var o = await OpenAsync("um dois três");
        o.Write("dois");

        o.Click("NotesBold");
        Assert.Equal("um **dois** três", o.Rec.Notes);
        Assert.Contains("dois", o.Selected);
        Assert.True(((ToggleButton)o.Tool("NotesBold")).IsChecked);
        Assert.True(o.InTheText);

        o.Click("NotesBold");
        Assert.Equal("um dois três", o.Rec.Notes);
        Assert.Equal("dois", o.Selected);
        Assert.False(((ToggleButton)o.Tool("NotesBold")).IsChecked);
        Assert.True(o.InTheText);
        Assert.True(o.Rec.EditingNotes);
        o.Window.Close();
    });

    /// The same with the word selected in the notes as they are read.
    [Fact]
    public Task The_bar_formats_what_is_selected_while_reading() => Ui(async () =>
    {
        var o = await OpenAsync("- um **dois** três\n- quatro");
        var block = o.View.GetVisualDescendants().OfType<SelectableTextBlock>().First(t => t.Inlines?.Text?.Contains("dois") == true);
        Point At(int i) => block.TranslatePoint(new Point(block.TextLayout.HitTestTextPosition(i).X + 0.5, 8), o.Window)!.Value;
        o.Window.MouseDown(At(8), MouseButton.Left);
        o.Window.MouseMove(At(10));
        o.Window.MouseMove(At(12));
        o.Window.MouseUp(At(12), MouseButton.Left);
        Run();
        Assert.False(o.Rec.EditingNotes);
        Assert.Equal("três", o.View.SelectedText());

        o.Click("NotesItalic");

        Assert.True(o.Rec.EditingNotes);
        Assert.Equal("- um **dois** *três*\n- quatro", o.Rec.Notes);
        o.Window.Close();
    });

    /// AC4
    [Fact]
    public Task A_click_in_the_box_ticks_the_task() => Ui(async () =>
    {
        var o = await OpenAsync("- [ ] comprar pão");
        o.Write();
        o.ClickAt(o.PointAt(6) - new Point(14, 0));
        Assert.Equal("- [x] comprar pão", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("- [ ] comprar pão", o.Rec.Notes);
        o.Press(Key.Enter, RawInputModifiers.Control);
        Assert.Equal("- [x] comprar pão", o.Rec.Notes);
        o.Window.Close();
    });

    /// AC5: what an agent adds comes in at the end, and it is what was typed that is undone.
    [Fact]
    public Task What_is_added_meanwhile_moves_nothing() => Ui(async () =>
    {
        const string block = "\n\n── Resumo · Claude Code · 2026-12-08 11:40 ──\nTudo certo.";
        var o = await OpenAsync("um dois");
        o.Write("um", after: true);
        o.Type(" e meio");
        Assert.Equal("um e meio dois", o.Rec.Notes);
        var caret = o.Editor.SelectionStart;

        File.WriteAllText(o.Folder.PathOf(RecordingFolder.NotesFile), "um dois" + block);
        o.Rec.Reload();
        Run();

        Assert.Equal("um e meio dois" + block, o.Rec.Notes);
        Assert.Equal((caret, caret), (o.Editor.SelectionStart, o.Editor.SelectionEnd));
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("um dois" + block, o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("um dois" + block, o.Rec.Notes); // nothing more to undo
        o.Type("!");
        Assert.Equal("um! dois" + block, o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("um dois" + block, o.Rec.Notes);
        o.Window.Close();
    });

    /// "See in the notes", of a prompt that ended while they were being written.
    [Fact]
    public Task Seeing_what_was_added_saves_what_is_being_written() => Ui(async () =>
    {
        const string block = "\n\n── Ata · Claude Code · 2026-12-08 11:40 ──\nTudo certo.";
        var o = await OpenAsync("um dois");
        o.Write("um", after: true);
        o.Type(" e meio");
        File.WriteAllText(o.Folder.PathOf(RecordingFolder.NotesFile), "um dois" + block);
        o.Rec.Reload();
        Run();

        await o.Window.ShowLastAddedNotesAsync();
        Run();

        Assert.False(o.Rec.EditingNotes);
        Assert.Equal(["um e meio dois" + block], o.Saved);
        var read = o.View;
        Assert.True(read.IsEffectivelyVisible);
        Assert.NotNull(read.LastAdded);
        o.Window.Close();
    });

    [Fact]
    public Task Undoing_never_brings_the_notes_of_another_recording() => Ui(async () =>
    {
        Make("recording_20261024_100000", "outra");
        var o = await OpenAsync("um");
        var first = o.Rec;
        var before = first.Notes;
        o.Write();
        o.Type("!");
        o.Vm.SelectedItem = o.Vm.Recordings.First(r => r != o.Vm.SelectedItem);
        Run();
        Assert.NotSame(first, o.Rec);
        var other = o.Rec.Notes;
        o.Write();
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal(other, o.Rec.Notes);
        Assert.Equal([before + "!"], o.Saved); // on leaving it
        o.Window.Close();
    });

    /// AC7: what fits in the narrow panel, on one line, in both languages.
    [Theory]
    [InlineData("pt-BR")]
    [InlineData("en")]
    public Task What_does_not_fit_goes_to_the_menu(string language) => Ui(async () =>
    {
        var o = await OpenAsync("um", language: language);
        o.Rec.NotesPanelWidth = 340;
        Run();
        string[] all = ["NotesStyle", "NotesBold", "NotesItalic", "NotesStrike", "NotesCode", "NotesList", "NotesNumbered", "NotesTasks", "NotesQuote", "NotesLink", "NotesInsertTime", "NotesRule", "NotesFormatMore"];
        string[] Shown() => [.. all.Where(n => o.Tool(n).IsEffectivelyVisible)];
        Assert.Equal(["NotesStyle", "NotesBold", "NotesItalic", "NotesList", "NotesTasks", "NotesInsertTime", "NotesFormatMore"], Shown());
        var last = o.Tool("NotesFormatMore");
        Assert.True(last.TranslatePoint(new Point(last.Bounds.Width, 0), o.Bar)!.Value.X <= o.Bar.Bounds.Width);

        o.Write("um");
        o.Click("NotesFormatMore");
        var quote = o.Bar.moreMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, Tr.Get("notes.format.quote")));
        Assert.True(quote.IsVisible);
        quote.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();
        Assert.Equal("> um", o.Rec.Notes);
        Assert.True(o.Rec.EditingNotes);

        o.Rec.NotesExpanded = true;
        Run();
        Assert.Equal(all[..^1], Shown());
        o.Window.Close();
    });

    /// AC8
    [Fact]
    public Task Copying_with_a_selection_takes_only_it() => Ui(async () =>
    {
        var o = await OpenAsync("## Ações\n- **um** e dois\n- três");
        async Task<string> Copied()
        {
            ((MenuFlyout)o.Tool("NotesCopy").Flyout!).Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Run();
            return (await o.Window.Clipboard!.TryGetTextAsync())!.ReplaceLineEndings("\n");
        }

        o.Write("um");
        Assert.Equal("**um**", await Copied());
        Assert.True(o.Rec.EditingNotes);
        o.Editor.Select(3, 3);
        Assert.StartsWith("# recording", await Copied());

        o.Rec.EditingNotes = false;
        Run();
        Assert.StartsWith("# recording", await Copied());
        o.View.SelectAll();
        Assert.Equal("## Ações\n- **um** e dois\n- três", await Copied());
        o.Window.Close();
    });

    /// AC9
    [Fact]
    public Task The_keyboard_goes_to_the_bar_along_it_and_back() => Ui(async () =>
    {
        var o = await OpenAsync("um dois");
        o.Write("dois");
        o.Press(Key.Tab, RawInputModifiers.Shift);
        Assert.Equal("NotesStyle", o.Focused);
        o.Press(Key.Right);
        o.Press(Key.Right);
        Assert.Equal("NotesItalic", o.Focused);
        o.Press(Key.End);
        Assert.Contains(o.Focused, (string[])["NotesFormatMore", "NotesRule"]);
        o.Press(Key.Right);
        Assert.Equal("NotesStyle", o.Focused);
        o.Press(Key.Right);
        Assert.True(o.Rec.EditingNotes);
        o.Press(Key.Escape);
        Assert.True(o.InTheText);
        Assert.Equal("dois", o.Selected);

        o.Press(Key.Tab, RawInputModifiers.Shift); // back to where it was
        Assert.Equal("NotesBold", o.Focused);
        o.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        o.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Run();
        Assert.Equal("um **dois**", o.Rec.Notes);
        Assert.True(o.InTheText);

        o.Press(Key.Tab); // past the notes: they are read again
        Assert.False(o.InTheText);
        Assert.False(o.Rec.EditingNotes);
        Assert.Equal(["um **dois**"], o.Saved);
        o.Window.Close();
    });

    [Fact]
    public Task The_styles_show_and_change_what_is_selected() => Ui(async () =>
    {
        var o = await OpenAsync("# um\n\ndois");
        o.Write();
        Assert.Equal("Texto", o.Window.FindDescendant<TextBlock>("StyleName")!.Text);
        o.Editor.Select(3, 3);
        Run();
        Assert.Equal("Título", o.Window.FindDescendant<TextBlock>("StyleName")!.Text);
        Assert.False(o.Tool("NotesBold").IsEnabled); // it is bold already
        var folded = o.Vm.SidebarCollapsed;
        o.Press(Key.B, RawInputModifiers.Control);
        Assert.Equal((folded, "# um\n\ndois"), (o.Vm.SidebarCollapsed, o.Rec.Notes));

        o.Press(Key.A, RawInputModifiers.Control);
        Assert.Equal("Misto", o.Window.FindDescendant<TextBlock>("StyleName")!.Text);
        o.Click("NotesStyle");
        Assert.True(o.Rec.EditingNotes);
        o.Bar.styleMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Subtítulo")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        o.Bar.styleMenu.Hide(); // as a click does
        Run();
        Assert.Equal("## um\n\n## dois", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control); // one thing to undo
        Assert.Equal("# um\n\ndois", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task The_link_is_written_changed_and_removed() => Ui(async () =>
    {
        var o = await OpenAsync("ver o **site** novo");
        o.Write("site");
        TextBox Box(string name) => ((Control)o.Bar.linkBox.Content!).GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name);
        void Do(string name) { ((Control)o.Bar.linkBox.Content!).GetVisualDescendants().OfType<Button>().Single(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Run(); }

        o.Click("NotesLink");
        Assert.True(o.Rec.EditingNotes);
        Assert.Equal("site", Box("NotesLinkText").Text);
        Assert.True(Box("NotesLinkAddress").IsFocused);
        Box("NotesLinkAddress").Text = "javascript:alert(1)";
        Do("NotesLinkApply");
        Assert.Equal("ver o **site** novo", o.Rec.Notes);
        Box("NotesLinkAddress").Text = "exemplo.com";
        Do("NotesLinkApply");
        Assert.Contains("](https://exemplo.com)", o.Rec.Notes);
        Assert.Contains("site", o.Rec.Notes);
        Assert.True(o.Rec.EditingNotes);
        Assert.True(o.InTheText);

        var at = o.Rec.Notes.IndexOf("site", StringComparison.Ordinal) + 1;
        o.Editor.Select(at, at);
        Run();
        o.Press(Key.K, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal("https://exemplo.com", Box("NotesLinkAddress").Text);
        Box("NotesLinkText").Text = "portal";
        Box("NotesLinkAddress").Text = "ana@exemplo.com";
        Do("NotesLinkApply");
        Assert.Contains("[portal](mailto:ana@exemplo.com)", o.Rec.Notes);

        at = o.Rec.Notes.IndexOf("portal", StringComparison.Ordinal) + 1;
        o.Editor.Select(at, at);
        Run();
        o.Click("NotesLink");
        Do("NotesLinkRemove");
        Assert.DoesNotContain("](", o.Rec.Notes);
        Assert.Contains("portal", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task Times_play_and_addresses_open_only_when_they_are_safe() => Ui(async () =>
    {
        var o = await OpenAsync("preço (00:53) em https://a.b e [x](file:///c:/x) [y](mailto:a@b.c)", audio: true);
        o.Write();
        var opened = new List<string>();
        o.Editor.OpenLink = uri => { opened.Add(uri.ToString()); return Task.FromResult(true); };

        o.ClickAt(o.PointAt(o.Rec.Notes.IndexOf("0:53", StringComparison.Ordinal)));
        Assert.Equal(53, o.Player.Position);
        o.ClickAt(o.PointAt(o.Rec.Notes.IndexOf("ttps", StringComparison.Ordinal)));
        o.ClickAt(o.PointAt(o.Rec.Notes.IndexOf("x](", StringComparison.Ordinal)));
        o.ClickAt(o.PointAt(o.Rec.Notes.IndexOf("y](", StringComparison.Ordinal)));
        Assert.Equal(["https://a.b/", "mailto:a@b.c"], opened);
        o.Window.Close();
    });

    [Fact]
    public Task The_time_goes_where_the_caret_is_and_over_nothing() => Ui(async () =>
    {
        var o = await OpenAsync("- [ ] um dois", audio: true);
        o.Rec.Player.PlayFrom(125);
        o.Write("um");
        o.Click("NotesInsertTime");
        Assert.Equal("- [ ] um [02:05]  dois", o.Rec.Notes);
        o.Press(Key.Z, RawInputModifiers.Control);
        Assert.Equal("- [ ] um dois", o.Rec.Notes);
        o.Window.Close();
    });

    [Fact]
    public Task In_empty_notes_the_bar_works_and_an_undo_with_nothing_to_undo_does_nothing() => Ui(async () =>
    {
        var o = await OpenAsync("");
        Assert.True(o.Rec.ShowNotesEditor);
        o.Press(Key.Z, RawInputModifiers.Control);
        o.Click("NotesTasks");
        Assert.True(o.InTheText);
        o.Type("pão");
        Assert.Equal("- [ ] pão", o.Rec.Notes);
        o.Press(Key.Enter);
        o.Type("leite");
        Assert.Equal("- [ ] pão\n- [ ] leite", o.Rec.Notes);
        o.Window.Close();
    });

    /// The panel's own buttons and menus, and another window, are not leaving the notes.
    [Fact]
    public Task Only_another_part_of_the_window_ends_the_writing() => Ui(async () =>
    {
        var o = await OpenAsync("um");
        o.Write();
        o.Type("!");
        var copy = o.Tool("NotesCopy");
        copy.Focus();
        copy.Flyout!.ShowAt(copy);
        Run();
        Assert.True(o.Rec.EditingNotes);
        copy.Flyout.Hide();
        Run();
        o.Click("NotesExpand");
        Assert.True(o.Rec.EditingNotes && o.Rec.NotesExpanded);
        o.Click("NotesExpand");
        Assert.True(o.Rec.EditingNotes);

        o.Window.FindDescendant<TextBox>("SearchBox")!.Focus();
        Run();
        Assert.False(o.Rec.EditingNotes);
        Assert.Equal(["um!"], o.Saved);
        o.Window.Close();
    });

    /// The text of the editor takes the app's colors, whatever the theme.
    [Theory]
    [InlineData(ThemeChoice.Dracula, "pt-BR")]
    [InlineData(ThemeChoice.Hero, "en")]
    public Task The_editor_has_the_colors_of_the_theme(ThemeChoice theme, string language) => Ui(async () =>
    {
        Themes.Apply(theme);
        try
        {
            var o = await OpenAsync("""
                # Metas da sprint 42
                - Checkout mobile para **10% dos usuários**
                - P95 do catálogo *abaixo* de ~~300~~ `200 ms`

                ## Ações
                - [ ] Bruno: terminar novas tentativas (cartões vencidos)
                - [x] Carla: compartilhar protótipo do checkout
                1. primeiro
                2. segundo

                > O checkout sai nesta sprint.

                Base: 31% de abandono no pagamento (00:53)
                Ver [o painel](https://exemplo.com) e https://exemplo.com/a

                ---

                ── Resumo · Claude Code · 2026-12-08 11:40 ──
                Falta tratar os cartões que vencem no meio de uma tentativa (00:12).
                """.ReplaceLineEndings("\n"), audio: true, language: language);
            o.Rec.NotesPanelWidth = 460;
            Run();
            Screenshot(o.Window, $"notes-read-{theme}");
            o.Write("Checkout");
            var view = o.Editor.GetVisualDescendants().OfType<RenderedEditorView>().Single();
            object? Token(string key) => o.Window.TryFindResource(key, o.Window.ActualThemeVariant, out var brush) ? brush : null;
            Assert.Equal([Token("Text"), Token("Accent"), Token("Selection"), Token("TextFaint")], [view.Foreground, view.LinkForeground, view.SelectionBrush, view.FaintForeground]);
            Screenshot(o.Window, $"notes-write-{theme}");
            o.Rec.NotesPanelWidth = 340;
            Run();
            o.Click("NotesFormatMore");
            Screenshot(o.Window, $"notes-narrow-more-{theme}");
            o.Bar.moreMenu.Hide();
            Run();
            o.Click("NotesLink");
            Screenshot(o.Window, $"notes-link-{theme}");
            o.Bar.linkBox.Hide();
            Run();
            o.Rec.NotesExpanded = true;
            Run();
            o.Click("NotesStyle");
            Screenshot(o.Window, $"notes-expanded-style-{theme}");
            o.Window.Close();
        }
        finally
        {
            Themes.Apply(ThemeChoice.Dracula);
        }
    });

    static void Screenshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is not { } dir) return;
        Run();
        var shot = window.CaptureRenderedFrame();
        Assert.NotNull(shot);
#pragma warning disable CS0618 // the encoder-options overload adds nothing for a test screenshot
        shot.Save(Path.Combine(dir, name + ".png"));
#pragma warning restore CS0618
    }

    /// Long notes: the line clicked is still under the pointer once it can be written.
    [Fact]
    public Task The_line_clicked_stays_where_it_was() => Ui(async () =>
    {
        var o = await OpenAsync(string.Join("\n\n", Enumerable.Range(1, 80).Select(i => $"## Título {i}\nlinha {i} do texto")));
        await SettleAsync();
        var scroll = o.View.FindAncestorOfType<ScrollViewer>()!;
        scroll.Offset = new Vector(0, scroll.Extent.Height / 2);
        Run();
        var line = o.View.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => t.Inlines?.Text?.StartsWith("linha", StringComparison.Ordinal) == true)
            .First(t => t.TranslatePoint(default, scroll)!.Value.Y > 200);
        var at = line.TranslatePoint(new Point(20, line.Bounds.Height / 2), o.Window)!.Value;

        o.ClickAt(at);

        Assert.True(o.InTheText);
        Assert.InRange(o.PointAt(o.Editor.SelectionStart).Y, at.Y - 1, at.Y + 1);
        o.Window.Close();
    });
}
