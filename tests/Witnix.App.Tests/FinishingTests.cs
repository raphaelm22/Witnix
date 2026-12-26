using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// The folding sidebar, the times in the notes, and the limits left by the redesign.
public class FinishingTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-finishing-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    RecordingFolder Make(int day, string title, string? notes = null, bool audio = false, string[]? people = null, params string[] tags)
    {
        var started = new DateTime(2026, 9, 1, 9, 0, 0).AddDays(day);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        meta.Tags = [.. tags];
        rec.WriteMetadata(meta);
        if (notes is not null) File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), notes);
        if (audio) File.WriteAllBytes(rec.PathOf("combined_audio.wav"), []);
        if (people is not null) rec.WriteSpeakerNames(people.Select((p, i) => (p, i)).ToDictionary(x => $"SPEAKER_{x.i:00}", x => x.p));
        return rec;
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host, FakePlayer Player)> OpenAsync(FakeHost? host = null, int width = 1240, int height = 800)
    {
        Tr.Instance.Use("pt-BR");
        host ??= new FakeHost(root);
        var player = new FakePlayer();
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), player);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        Run();
        return (window, vm, host, player);
    }

    static void Run()
    {
        for (var i = 0; i < 6; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Run();
    }

    static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Run();
    }

    static void CtrlB(Window window) => Press(window, Key.B, PhysicalKey.B, RawInputModifiers.Control);
    static double Column(Window window) => Named<Grid>(window, "Body").ColumnDefinitions[0].ActualWidth;
    static bool Folded(Window window) => !Named<ListBox>(window, "RecordingsList").IsEffectivelyVisible && !Named<ListBox>(window, "TreeList").IsEffectivelyVisible;

    [Fact]
    public Task Ctrl_B_and_the_button_fold_the_sidebar_to_a_rail_and_it_is_remembered() => Ui(async () =>
    {
        Make(1, "Um");
        var (window, _, host, _) = await OpenAsync();
        var width = Column(window);

        CtrlB(window);

        Assert.True(Folded(window));
        Assert.Equal(52, Column(window), 1.0);
        Assert.True(host.Settings.Ui.SidebarCollapsed);
        Assert.False(Named<GridSplitter>(window, "SidebarEdge").IsEffectivelyVisible);
        Assert.True(Named<Button>(window, "RailTimeline").IsEffectivelyVisible);
        window.Close();

        var (again, _, _, _) = await OpenAsync(host);
        Assert.True(Folded(again));
        Assert.Equal(52, Column(again), 1.0);
        again.Width = 960; // resizing does not open it
        Run();
        Assert.Equal(52, Column(again), 1.0);
        again.Width = 1240;
        Run();

        Click(again, Named<Button>(again, "SidebarToggle"));

        Assert.False(Folded(again));
        Assert.Equal(width, Column(again), 1.0); // as wide as before
        Assert.False(host.Settings.Ui.SidebarCollapsed);
        Assert.True(Named<GridSplitter>(again, "SidebarEdge").IsEffectivelyVisible);
        again.Close();
    });

    [Theory]
    [InlineData("RailTimeline", false)]
    [InlineData("RailFolders", true)]
    public Task A_button_of_the_rail_opens_the_sidebar_in_its_view(string button, bool folders) => Ui(async () =>
    {
        Make(1, "Um");
        var (window, vm, _, _) = await OpenAsync();
        CtrlB(window);

        Click(window, Named<Button>(window, button));

        Assert.False(Folded(window));
        Assert.Equal(folders, vm.FoldersView);
        window.Close();
    });

    [Fact]
    public Task What_shows_in_the_sidebar_opens_it() => Ui(async () =>
    {
        Make(1, "Um");
        var (window, vm, _, _) = await OpenAsync();

        CtrlB(window);
        Press(window, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
        Assert.False(Folded(window));

        CtrlB(window);
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.False(Folded(window));
        Assert.True(Named<Button>(window, "FilterButton").Flyout!.IsOpen);
        Press(window, Key.Escape, PhysicalKey.Escape);

        CtrlB(window);
        vm.SearchText = "Um";
        await vm.SearchCommand.ExecuteAsync(null);
        Run();
        Assert.True(vm.ShowingResults);
        Assert.True(Named<ListBox>(window, "ResultsList").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task Folding_ends_the_batch_so_that_nothing_out_of_sight_is_deleted() => Ui(async () =>
    {
        Make(1, "Um");
        Make(2, "Dois");
        var (window, vm, _, _) = await OpenAsync();
        vm.Select([.. vm.Recordings], true);
        Run();
        Assert.True(vm.BatchActive);

        CtrlB(window);

        Assert.False(vm.BatchActive);
        Assert.Single(vm.Marked);
        window.Close();
    });

    /// The times shown as links in the formatted notes: the text in the accent color.
    static List<string?> Times(Window window)
    {
        var view = Named<MarkdownView>(window, "NotesView");
        Assert.True(view.TryFindResource("Accent", view.ActualThemeVariant, out var accent));
        return [.. view.GetVisualDescendants().OfType<SelectableTextBlock>().SelectMany(t => t.Inlines ?? []).OfType<Run>()
            .Where(r => Equals(r.Foreground, accent)).Select(r => r.Text)];
    }

    /// The middle of a piece of the formatted notes.
    static Point On(Window window, string text)
    {
        var block = Named<MarkdownView>(window, "NotesView").GetVisualDescendants().OfType<SelectableTextBlock>().First(t => t.Inlines?.Text?.Contains(text) == true);
        var r = block.TextLayout.HitTestTextRange(block.Inlines!.Text!.IndexOf(text, StringComparison.Ordinal), text.Length).First();
        return block.TranslatePoint(r.Center, window)!.Value;
    }

    static void ClickAt(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Run();
    }

    [Fact]
    public Task The_times_in_the_notes_play_from_there() => Ui(async () =>
    {
        Make(1, "Um", "[02:30] preço\n- voltar em **12:00**, e 02:30\n\n99:00 não existe", audio: true);
        var (window, vm, _, player) = await OpenAsync();
        var rec = vm.Selected!;

        Assert.Equal(["02:30", "02:30"], Times(window)); // 12:00 is inside the bold
        ClickAt(window, On(window, "12:00"));

        Assert.Equal(720, player.Position);
        Assert.True(rec.Player.IsPlaying);
        Assert.False(rec.EditingNotes);

        ClickAt(window, On(window, "preço"));
        Assert.True(rec.EditingNotes); // beside a time a click types, as before
        Assert.Equal(720, player.Position);
        rec.EditingNotes = false;
        Run();

        ClickAt(window, On(window, "99:00"));
        Assert.True(rec.EditingNotes); // past the end: only text
        window.Close();
    });

    [Fact]
    public Task A_time_in_the_notes_selects_as_text_and_shows_a_hand() => Ui(async () =>
    {
        Make(1, "Um", "[02:30]-[12:00] preço", audio: true);
        var (window, vm, _, _) = await OpenAsync();
        var view = Named<MarkdownView>(window, "NotesView");
        var block = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();

        window.MouseMove(On(window, "02:30"));
        Run();
        Assert.NotNull(ToolTip.GetTip(block));
        Assert.True(block.IsSet(InputElement.CursorProperty));
        window.MouseMove(On(window, "preço"));
        Run();
        Assert.Null(ToolTip.GetTip(block));

        window.MouseDown(On(window, "02:30"), MouseButton.Left);
        window.MouseMove(On(window, "preço"));
        window.MouseUp(On(window, "preço"), MouseButton.Left);
        Run();
        Assert.Contains("]-[12:00] ", view.SelectedText());
        Assert.False(vm.Selected!.Player.IsPlaying); // a drag selects, it does not play
        view.SelectAll();
        Assert.Equal("[02:30]-[12:00] preço", view.SelectedText());
        window.Close();
    });

    [Fact]
    public Task Without_audio_the_times_are_only_text() => Ui(async () =>
    {
        Make(1, "Um", "[02:30] preço");
        var (window, _, _, _) = await OpenAsync();

        Assert.Empty(Times(window));
        window.Close();
    });

    [Fact]
    public Task A_time_of_day_written_in_the_notes_is_not_a_link_and_the_one_inserted_is() => Ui(async () =>
    {
        // recorded from 09:00 to 09:30
        Make(1, "Um", "[09:15] cafezinho\n[02:30] preço", audio: true);
        var (window, vm, _, _) = await OpenAsync();
        Assert.Equal(["02:30"], Times(window));

        vm.Selected!.Notes = "";
        vm.Selected.Player.PlayFrom(555);
        InsertTime(window);
        Assert.Equal("[0:09:15] ", vm.Selected.Notes);

        vm.Selected.EditingNotes = false;
        Run();
        Assert.Equal(["0:09:15"], Times(window));
        window.Close();
    });

    static void InsertTime(Window window)
    {
        Named<Button>(window, "NotesInsertTime").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
    }

    [Fact]
    public Task Inserting_the_time_of_a_stopped_recording_takes_the_players_place() => Ui(async () =>
    {
        Make(1, "Um", audio: true);
        var (window, vm, _, _) = await OpenAsync();
        vm.Selected!.Player.PlayFrom(125);

        InsertTime(window);

        Assert.Equal("[02:05] ", vm.Selected.Notes);
        window.Close();
    });

    [Fact]
    public Task Inserting_the_time_of_a_continued_recording_counts_the_parts_before() => Ui(async () =>
    {
        var rec = Make(1, "Um", audio: true);
        var meta = rec.ReadMetadata()!;
        meta.BeginPart(DateTime.Now, 1800);
        rec.WriteMetadata(meta);
        var (window, vm, host, _) = await OpenAsync();
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-65.5) });
        Run();

        InsertTime(window);

        Assert.Equal("[31:05] ", vm.Selected!.Notes);
        window.Close();
    });

    [Fact]
    public Task Hundreds_of_people_make_only_the_rows_in_sight() => Ui(async () =>
    {
        for (var i = 0; i < 40; i++)
            Make(i, $"Reunião {i}", people: [.. Enumerable.Range(0, 10).Select(n => $"Pessoa {i * 10 + n:000}")]);
        var (window, vm, _, _) = await OpenAsync();
        var button = Named<Button>(window, "FilterButton");
        button.Flyout!.ShowAt(button);
        Run();
        var panel = (Control)((Flyout)button.Flyout).Content!;
        int Rows() => panel.GetVisualDescendants().OfType<CheckBox>().Count();

        Assert.Equal(400, vm.PeopleShown.Count);
        Assert.InRange(Rows(), 5, 60);

        vm.PersonQuery = "39";
        Run();
        Assert.Contains(vm.PeopleShown, p => p.Name == "Pessoa 399");
        var shown = panel.GetVisualDescendants().OfType<CheckBox>().Where(c => c.IsEffectivelyVisible)
            .Select(c => ((PersonFilter)c.DataContext!).Name).ToList();
        Assert.Equal(vm.PeopleShown.Take(shown.Count).Select(p => p.Name).Order(), shown.Order());

        vm.PersonQuery = "";
        Run();
        Assert.Equal(Enumerable.Range(0, 400).Select(i => $"Pessoa {i:000}"), vm.PeopleShown.Select(p => p.Name));
        window.Close();
    });

    [Fact]
    public Task Tab_and_Shift_Tab_go_through_every_person() => Ui(async () =>
    {
        for (var i = 0; i < 20; i++)
            Make(i, $"Reunião {i}", people: [.. Enumerable.Range(0, 10).Select(n => $"Pessoa {i * 10 + n:000}")], tags: "cliente");
        var (window, vm, _, _) = await OpenAsync();
        var button = Named<Button>(window, "FilterButton");
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        var panel = (ListFilterPanel)((Flyout)button.Flyout!).Content!;
        var top = TopLevel.GetTopLevel(panel)!;
        var query = panel.FindControl<TextBox>("PersonQueryBox")!;
        query.Focus(NavigationMethod.Tab);
        Run();

        void Tab(bool back = false)
        {
            var modifiers = back ? RawInputModifiers.Shift : RawInputModifiers.None;
            top.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
            top.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();
        }
        object? Focused() => top.FocusManager!.GetFocusedElement();
        string? Person() => ((Focused() as CheckBox)?.DataContext as PersonFilter)?.Name;

        for (var i = 0; i < 200; i++)
        {
            Tab();
            Assert.Equal($"Pessoa {i:000}", Person());
        }
        Run();
        Assert.True(panel.FindControl<ScrollViewer>("PeopleScroll")!.Offset.Y > 0);

        Tab(); // out of the list, to what follows it
        var after = Assert.IsType<Button>(Focused());
        Assert.IsType<TagFilter>(after.DataContext);
        Tab(back: true);
        for (var i = 199; i >= 0; i--)
        {
            Assert.Equal($"Pessoa {i:000}", Person());
            Tab(back: true);
        }
        Assert.Same(query, Focused());

        // scrolled away with the mouse, Tab still enters at the first
        panel.FindControl<ScrollViewer>("PeopleScroll")!.ScrollToEnd();
        Run();
        Tab();
        Assert.Equal("Pessoa 000", Person());
        window.Close();
    });

    [Fact]
    public Task The_rail_says_what_is_being_recorded_and_processed_and_opens_the_sidebar() => Ui(async () =>
    {
        var rec = Make(1, "Um");
        Make(2, "Dois");
        var (window, vm, host, _) = await OpenAsync();
        CtrlB(window);
        Assert.False(Named<Button>(window, "RailRecording").IsEffectivelyVisible);
        Assert.False(Named<Button>(window, "RailJob").IsEffectivelyVisible);

        host.Raise(host.State with
        {
            Recording = RecordingStatus.Recording, RecordingDirectory = rec.Directory, RecordingStartedUtc = DateTime.UtcNow,
            CurrentJob = new JobState(rec.Directory, JobStages.Transcribing, 1, 2, "GPU"),
        });
        Run();
        var job = Named<Button>(window, "RailJob");
        Assert.True(job.IsEffectivelyVisible);
        Assert.Equal(vm.JobText, ToolTip.GetTip(job));
        Assert.NotEmpty(vm.JobText);

        vm.SelectedItem = vm.Recordings.Single(r => r.Title == "Dois");
        Click(window, job);
        Assert.False(Folded(window));
        Assert.Equal("Um", vm.Selected!.Item!.Title);
        CtrlB(window);

        Click(window, Named<Button>(window, "RailRecording"));
        Assert.False(Folded(window));
        Assert.Equal("Um", vm.Selected!.Item!.Title);
        window.Close();
    });

    [Fact]
    public async Task A_test_that_fails_leaves_no_window_open()
    {
        Window? left = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ui(async () =>
        {
            left = new Window();
            left.Show();
            await Task.Yield();
            throw new InvalidOperationException("the test fails");
        }));

        await Ui(() =>
        {
            Assert.False(left!.IsVisible);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Closing_the_filter_opened_by_the_keyboard_gives_the_focus_to_the_magnifier(bool byItsX) => Ui(async () =>
    {
        Make(1, "Um");
        var (window, _, _, _) = await OpenAsync();
        var button = Named<Button>(window, "FilterButton");
        Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(button.Flyout!.IsOpen);

        if (byItsX)
        {
            var panel = (ListFilterPanel)((Flyout)button.Flyout).Content!;
            panel.FindControl<Button>("PanelClose")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        else
        {
            var top = TopLevel.GetTopLevel((Control)((Flyout)button.Flyout).Content!)!;
            top.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        Run();

        Assert.False(button.Flyout.IsOpen);
        Assert.Same(button, window.FocusManager!.GetFocusedElement());
        window.Close();
    });

    [Fact]
    public Task A_click_on_a_divider_does_not_keep_what_a_small_window_shows() => Ui(async () =>
    {
        Make(1, "Um", tags: [.. Enumerable.Range(0, 40).Select(i => $"assunto{i:00}")]);
        var host = new FakeHost(root);
        host.Settings.Ui.TagsHeight = 600;
        host.Settings.Ui.FoldersSplit = 0.05;
        host.Settings.Ui.FoldersView = true;
        var (window, vm, _, _) = await OpenAsync(host, 960, 600);

        Click(window, Named<GridSplitter>(window, "TagsSplit"));
        Click(window, Named<GridSplitter>(window, "PaneSplit"));

        Assert.Equal(600, host.Settings.Ui.TagsHeight);
        Assert.Equal(600, vm.TagsHeight);
        Assert.Equal(0.05, host.Settings.Ui.FoldersSplit);
        window.Close();
    });
}
