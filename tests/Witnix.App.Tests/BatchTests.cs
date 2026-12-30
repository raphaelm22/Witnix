using Avalonia;
using Avalonia.Controls;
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

/// Several recordings selected: the check boxes, and the bar that moves, tags and deletes them.
public class BatchTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-batch-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    string Make(int day, string title, string? folder = null, params string[] tags)
    {
        var started = new DateTime(2026, 9, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        if (tags.Length > 0) meta.Tags = [.. tags];
        rec.WriteMetadata(meta);
        return rec.Directory;
    }

    /// Newest first: Solta, Acme, Outra, Antiga. Folders: Clientes/Acme and Vazia.
    void Library()
    {
        Make(4, "Solta");
        Make(3, "Acme", "Clientes/Acme", "cliente");
        Make(2, "Outra", null, "interno");
        Make(1, "Antiga");
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Vazia"]}""");
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(bool folders = false)
    {
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
        window.Show();
        Run();
        if (folders)
        {
            await vm.SetViewAsync(true);
            Run();
            vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
            vm.ToggleFolderCommand.Execute(Folder(vm, "Acme"));
            Run();
        }
        return (window, vm, host);
    }

    static void Run()
    {
        for (var i = 0; i < 3; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static RecordingItem Item(MainViewModel vm, string title) => vm.Recordings.Single(r => r.Title == title);
    static FolderRow Folder(MainViewModel vm, string name) => vm.TreeRows.OfType<FolderRow>().Single(f => f.Name == name);
    static IEnumerable<string> Marked(MainViewModel vm) => vm.Marked.Select(r => r.Title).Order();

    static ListBoxItem Row(MainWindow window, MainViewModel vm, string title)
    {
        var item = Item(vm, title);
        var name = !vm.FoldersView ? "RecordingsList" : vm.TreeRows.Contains(item) ? "TreeList" : "LooseList";
        return (ListBoxItem)Named<ListBox>(window, name).ContainerFromItem(item)!;
    }

    static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    static void Click(Window window, Point at, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseMove(at, modifiers);
        window.MouseDown(at, MouseButton.Left, modifiers);
        Run();
        window.MouseUp(at, MouseButton.Left, modifiers);
        Run();
    }

    static void ClickRow(MainWindow window, MainViewModel vm, string title, RawInputModifiers modifiers = RawInputModifiers.None) =>
        Click(window, Center(window, Row(window, vm, title)), modifiers);

    static CheckBox BoxOf(MainWindow window, MainViewModel vm, string title) =>
        Row(window, vm, title).GetVisualDescendants().OfType<CheckBox>().Single();

    /// The first with Space, which brings the boxes; the others with the mouse, on theirs.
    static void Check(MainWindow window, MainViewModel vm, string title)
    {
        var box = BoxOf(window, vm, title);
        if (!vm.BatchActive)
        {
            Row(window, vm, title).Focus();
            Key(window, Avalonia.Input.Key.Space, PhysicalKey.Space);
            Assert.True(box.IsEffectivelyVisible);
            return;
        }
        Assert.True(box.IsEffectivelyVisible);
        Click(window, Center(window, box));
    }

    static void Key(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Run();
    }

    static Control Bar(MainWindow window) => Named<Control>(window, "BatchBar");
    static string Said(Visual root) => string.Join("\n", root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    static void Press(MainWindow window, string name)
    {
        Named<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Run();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_check_box_selects_only_its_row_and_leaves_the_open_recording(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        ClickRow(window, vm, "Solta");
        Assert.False(Bar(window).IsVisible);

        Check(window, vm, "Outra");
        Assert.Equal(["Outra"], Marked(vm));
        Assert.Equal("Solta", vm.SelectedItem!.Title);
        Assert.True(Bar(window).IsVisible);
        Assert.Contains(Tr.Plural("batch.selected", 1), Said(Bar(window)));
        Assert.Contains("Outra", Said(Bar(window)));
        Assert.True(BoxOf(window, vm, "Outra").IsChecked);
        Assert.False(BoxOf(window, vm, "Solta").IsChecked);
        Assert.False(Row(window, vm, "Solta").IsSelected);

        Check(window, vm, "Antiga");
        Assert.Equal(["Antiga", "Outra"], Marked(vm));
        Assert.Contains(Tr.Plural("batch.selected", 2), Said(Bar(window)));

        Check(window, vm, "Antiga");
        Check(window, vm, "Outra");
        Assert.False(Bar(window).IsVisible);
        Assert.Equal(["Solta"], Marked(vm));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_pointer_moves_no_title_and_the_menu_of_a_row_starts_a_selection(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        ClickRow(window, vm, "Solta");
        double TitleAt(string title) => Row(window, vm, title).GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.Classes.Contains("rowtitle")).TranslatePoint(default, window)!.Value.X;
        var at = TitleAt("Outra");
        window.MouseMove(Center(window, Row(window, vm, "Outra")));
        Run();
        Assert.True(Row(window, vm, "Outra").IsPointerOver);
        Assert.Equal(at, TitleAt("Outra"));
        Assert.All(vm.Recordings, r => Assert.False(BoxOf(window, vm, r.Title).IsVisible));

        MenuItem Select(string title)
        {
            var row = Row(window, vm, title).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("row"));
            row.RaiseEvent(new ContextRequestedEventArgs());
            Run();
            return row.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Name == "MenuSelect");
        }

        var item = Select("Outra");
        Assert.True(item.IsVisible);
        Assert.Contains("Ctrl", (string)ToolTip.GetTip(item)!);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        ((ContextMenu)item.Parent!).Close();
        Run();
        Assert.Equal(["Outra"], Marked(vm));
        Assert.True(Bar(window).IsVisible);
        Assert.All(vm.Recordings, r => Assert.True(BoxOf(window, vm, r.Title).IsVisible));

        Check(window, vm, "Antiga");
        Assert.Equal(["Antiga", "Outra"], Marked(vm));
        var again = Select("Outra");
        Assert.False(again.IsVisible); // the boxes are there
        ((ContextMenu)again.Parent!).Close();

        Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
        Assert.False(Bar(window).IsVisible);
        Assert.All(vm.Recordings, r => Assert.False(BoxOf(window, vm, r.Title).IsVisible));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Ctrl_and_shift_bring_the_bar_and_a_plain_click_or_escape_takes_it_away(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        ClickRow(window, vm, "Solta");
        ClickRow(window, vm, "Antiga", RawInputModifiers.Control);
        Assert.Equal(["Antiga", "Solta"], Marked(vm));
        Assert.True(Bar(window).IsVisible);
        Assert.True(BoxOf(window, vm, "Outra").IsVisible);

        ClickRow(window, vm, "Outra");
        Assert.Equal(["Outra"], Marked(vm));
        Assert.False(Bar(window).IsVisible);

        ClickRow(window, vm, "Antiga", RawInputModifiers.Shift);
        Assert.Equal(["Antiga", "Outra"], Marked(vm));
        Assert.True(Bar(window).IsVisible);

        Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
        Assert.False(Bar(window).IsVisible);
        Assert.Equal([vm.SelectedItem!.Title], Marked(vm));

        // the only one checked is the open one: a plain click on it still ends the batch
        Check(window, vm, vm.SelectedItem!.Title);
        Assert.True(Bar(window).IsVisible);
        ClickRow(window, vm, vm.SelectedItem!.Title);
        Assert.False(Bar(window).IsVisible);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Space_checks_the_row_and_the_arrows_then_keep_what_is_checked(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        ClickRow(window, vm, "Outra");
        Row(window, vm, "Outra").Focus(NavigationMethod.Directional);
        Key(window, Avalonia.Input.Key.Space, PhysicalKey.Space);
        Assert.Equal(["Outra"], Marked(vm));
        Assert.True(Bar(window).IsVisible);
        Key(window, Avalonia.Input.Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(["Outra"], Marked(vm));
        Key(window, Avalonia.Input.Key.Space, PhysicalKey.Space);
        Assert.Equal(["Antiga", "Outra"], Marked(vm));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Ten_recordings_move_in_three_actions_with_one_undo(bool folders) => Ui(async () =>
    {
        for (var day = 1; day <= 10; day++) Make(day, $"R{day:00}");
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Vazia"]}""");
        Tr.Instance.Use("pt-BR");
        var (window, vm, host) = await OpenAsync();
        if (folders) await vm.SetViewAsync(true);
        window.Height = 1500; // every row is made: the lists are virtual
        Run();
        ClickRow(window, vm, "R10");

        ClickRow(window, vm, "R01", RawInputModifiers.Shift); // 1
        Assert.Contains(Tr.Plural("batch.selected", 10), Said(Bar(window)));
        Assert.Contains(Tr.Format("batch.more", 7), Said(Bar(window)));
        Press(window, "BatchMove"); // 2
        var dialog = Assert.IsType<MoveWindow>(Assert.Single(window.OwnedWindows));
        Assert.Contains("R10", Said(dialog));
        var move = (MoveViewModel)dialog.DataContext!;
        dialog.Close(move.Options.Single(o => o.Label == "Vazia")); // 3
        Run();

        var call = Assert.Single(host.Calls, c => c.StartsWith("move "));
        Assert.Equal(10, call.Split(',').Length);
        Assert.Equal(Tr.Format("folder.moved.other", 10, "Vazia"), vm.MoveNotice);
        Assert.False(Bar(window).IsVisible);

        await vm.UndoMoveCommand.ExecuteAsync(null);
        Run();
        Assert.Single(host.Calls, c => c.StartsWith("undo "));
        Assert.All(vm.Recordings, r => Assert.Null(r.Folder));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Delete_says_which_recordings_and_takes_only_those(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync(folders);
        ClickRow(window, vm, "Solta");
        var open = vm.Selected;
        Check(window, vm, "Outra");
        Check(window, vm, "Antiga");

        Press(window, "BatchDelete");
        var confirm = Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows));
        var said = Said(confirm);
        Assert.Contains(Tr.Format("delete.many", 2), said);
        Assert.Contains("Outra", said);
        Assert.Contains("Antiga", said);
        Assert.DoesNotContain("Solta", said);
        confirm.Close(false);
        Run();
        Assert.Empty(host.Deleted);
        Assert.Equal(["Antiga", "Outra"], Marked(vm));

        Press(window, "BatchDelete");
        Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows)).Close(true);
        Run();
        Assert.Equal(new[] { Item(vm, "Outra").Directory, Item(vm, "Antiga").Directory }.Order(), host.Deleted.Order());
        Assert.Same(open, vm.Selected);
        window.Close();
    });

    [Fact]
    public Task The_delete_key_does_nothing_once_nothing_is_selected_in_the_timeline() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        ClickRow(window, vm, "Solta");
        ClickRow(window, vm, "Solta", RawInputModifiers.Control);
        Assert.Empty(vm.Marked);
        Row(window, vm, "Solta").Focus();
        Key(window, Avalonia.Input.Key.Delete, PhysicalKey.Delete);
        Assert.Empty(window.OwnedWindows);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_tag_is_added_to_each_keeping_the_ones_it_has(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync(folders);
        Check(window, vm, "Acme");
        Check(window, vm, "Outra");

        Press(window, "BatchTag");
        var dialog = Assert.IsType<TagWindow>(Assert.Single(window.OwnedWindows));
        Assert.Contains("Acme", Said(dialog));
        Assert.Contains("Outra", Said(dialog));
        Named<TextBox>(dialog, "TagName").Text = " #urgente ";
        Named<Button>(dialog, "TagAdd").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // the metadata is read off the UI thread
        for (var i = 0; i < 200 && vm.BatchActive; i++)
        {
            await Task.Delay(10);
            Run();
        }

        Assert.Equal(["Acme: cliente,urgente", "Outra: interno,urgente"],
            host.Tagged.Select(t => $"{vm.Recordings.Single(r => r.Directory == t.Directory).Title}: {string.Join(",", t.Tags)}").Order());
        Assert.Equal(Tr.Format("batch.tagged.other", 2, "urgente"), vm.MoveNotice);
        Assert.False(Named<Button>(window, "UndoMoveButton").IsVisible);
        Assert.False(Bar(window).IsVisible);
        window.Close();
    });

    [Fact]
    public Task A_tag_is_not_written_over_tags_that_cannot_be_read() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var held = Item(vm, "Acme");
        using (new FileStream(Path.Combine(held.Directory, RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None))
            await vm.AddTagAsync([held, Item(vm, "Antiga")], "urgente");
        Assert.Equal([Item(vm, "Antiga").Directory], host.Tagged.Select(t => t.Directory));
        Assert.Equal(Tr.Plural("error.tag_some", 1), vm.Error);
        window.Close();
    });

    [Theory]
    [InlineData("Acme", true)] // the open recording stays in sight: the batch goes on without the hidden ones
    [InlineData("Solta", false)] // the filter takes the open one too: the batch ends
    public Task What_a_tag_filter_hides_leaves_the_selection(string open, bool goesOn) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        ClickRow(window, vm, open);
        Check(window, vm, "Acme");
        Check(window, vm, "Outra");
        Assert.Equal("Acme, Outra", Named<TextBlock>(window, "BatchNamesText").Text);
        vm.ActiveTag = "cliente";
        Run();
        Assert.Equal(["Acme"], Marked(vm));
        Assert.Equal(goesOn, Bar(window).IsVisible);
        Assert.Equal(goesOn, BoxOf(window, vm, "Acme").IsChecked);
        if (goesOn)
        {
            Assert.Equal(Tr.Plural("batch.selected", 1), vm.BatchTitle);
            Assert.Equal("Acme", Named<TextBlock>(window, "BatchNamesText").Text);
        }
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_batch_bar_and_the_cancel_of_a_job_are_in_sight_in_a_small_window(bool folders) => Ui(async () =>
    {
        Library();
        for (var d = 5; d <= 12; d++) Make(d, "Reunião de planejamento trimestral com o cliente " + d);
        var (window, vm, host) = await OpenAsync();
        if (folders) await vm.SetViewAsync(true);
        window.Width = 960;
        window.Height = 600;
        Run();
        ClickRow(window, vm, "Reunião de planejamento trimestral com o cliente 12");
        ClickRow(window, vm, "Reunião de planejamento trimestral com o cliente 10", RawInputModifiers.Shift);
        var job = vm.SelectedItem!.Directory;
        host.Raise(host.State with { CurrentJob = new JobState(job, JobStages.Transcribing, 3, 7, "GPU"), QueuedJobs = [job] });
        Run();
        Assert.True(Bar(window).IsVisible);

        void InWindow(Control c)
        {
            Assert.True(c.IsEffectivelyVisible);
            var bottom = c.TranslatePoint(new Point(0, c.Bounds.Height), window)!.Value.Y;
            Assert.True(bottom <= 600, $"{c.Name ?? c.GetType().Name} ends at {bottom}");
        }
        InWindow(window.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.CancelJobCommand));
        InWindow(Named<Button>(window, "BatchDelete"));
        // one line, however many there are
        Assert.True(Named<TextBlock>(window, "BatchNamesText").Bounds.Height < 24);
        window.Close();
    });

    [Fact]
    public Task A_tag_counts_and_writes_only_where_it_was_missing() => Ui(async () =>
    {
        var twice = Make(3, "Dupla", null, "a", "A");
        var has = Make(2, "Tem", null, "Urgente");
        var (window, vm, host) = await OpenAsync();
        await vm.AddTagAsync([Item(vm, "Dupla"), Item(vm, "Tem")], "urgente");
        Assert.Equal([twice], host.Tagged.Select(t => t.Directory));
        Assert.Equal(["a", "urgente"], host.Tagged[0].Tags);
        Assert.Equal(Tr.Format("batch.tagged.one", 1, "urgente"), vm.MoveNotice);

        await vm.AddTagAsync([Item(vm, "Tem")], "urgente");
        Assert.Single(host.Tagged);
        Assert.Equal(Tr.Format("batch.tagged.none", "urgente"), vm.MoveNotice);
        window.Close();
    });

    [Fact]
    public Task Tags_are_read_off_the_ui_thread_and_only_from_the_metadata() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var item = Item(vm, "Acme");
        var speakers = Path.Combine(item.Directory, RecordingFolder.SpeakerNamesFile);
        File.WriteAllText(speakers, "{}");
        using (new FileStream(speakers, FileMode.Open, FileAccess.Read, FileShare.None))
            await vm.AddTagAsync([item], "urgente");
        Assert.Single(host.Tagged);
        Assert.Null(vm.Error);

        Task adding;
        using (new FileStream(Path.Combine(item.Directory, RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            adding = vm.AddTagAsync([item], "outra");
            Assert.True(clock.ElapsedMilliseconds < 400, $"the UI thread waited {clock.ElapsedMilliseconds} ms");
            await adding;
        }
        Assert.Single(host.Tagged);
        Assert.Equal(Tr.Plural("error.tag_some", 1), vm.Error);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task The_recording_in_progress_is_said_to_stay_out_of_a_delete(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync(folders);
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingStartedUtc = DateTime.UtcNow, RecordingDirectory = Item(vm, "Antiga").Directory });
        Run();
        Check(window, vm, "Outra");
        Check(window, vm, "Antiga");
        Press(window, "BatchDelete");
        var confirm = Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows));
        var said = Said(confirm);
        Assert.Contains(Tr.Format("delete.one", "Outra"), said);
        Assert.Contains(Tr.Format("delete.live_stays", "Antiga"), said);
        confirm.Close(true);
        Run();
        Assert.Equal([Item(vm, "Outra").Directory], host.Deleted);

        // alone there is nothing to ask: it is only said
        Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
        Check(window, vm, "Antiga");
        Press(window, "BatchDelete");
        Assert.Empty(window.OwnedWindows);
        Assert.Equal(Tr.Format("delete.live_stays", "Antiga"), vm.Error);
        Assert.Single(host.Deleted);
        window.Close();
    });

    [Fact]
    public Task What_a_collapsed_heading_or_folder_hides_leaves_the_selection() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        ClickRow(window, vm, "Solta");
        Check(window, vm, "Outra");
        vm.ToggleGroupCommand.Execute(vm.Entries.OfType<RecordingGroup>().Single());
        Run();
        Assert.False(Bar(window).IsVisible);

        await vm.SetViewAsync(true);
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        vm.ToggleFolderCommand.Execute(Folder(vm, "Acme"));
        Run();
        Check(window, vm, "Acme");
        Check(window, vm, "Outra");
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        Assert.Equal(["Outra"], Marked(vm));
        await vm.ToggleLoosePaneCommand.ExecuteAsync(null);
        Run();
        Assert.False(Bar(window).IsVisible);
        window.Close();
    });

    [Fact]
    public Task The_search_and_the_other_view_end_the_batch() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Check(window, vm, "Outra");
        Check(window, vm, "Antiga");
        await vm.SetViewAsync(true);
        Run();
        Assert.False(Bar(window).IsVisible);
        Assert.Single(vm.Marked);

        Check(window, vm, "Antiga");
        vm.SearchText = "Solta";
        await vm.SearchCommand.ExecuteAsync(null);
        Run();
        Assert.False(Bar(window).IsVisible);
        vm.ClearSearchCommand.Execute(null);
        Run();
        Assert.False(Bar(window).IsVisible);
        Assert.Single(vm.Marked);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_row_menu_acts_on_the_row_it_was_opened_on(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        ClickRow(window, vm, "Solta");
        Check(window, vm, "Outra");
        ContextMenu Menu(string title)
        {
            var row = Row(window, vm, title).GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("row"));
            row.RaiseEvent(new ContextRequestedEventArgs());
            Run();
            return row.ContextMenu!;
        }

        // the one checked, not the open one: the menu's "Rename" must be about it
        Menu("Outra").Close();
        Assert.Equal("Outra", vm.SelectedItem!.Title);

        // a row outside the selection (the menu key on it) takes its place
        Check(window, vm, "Antiga");
        Menu("Solta").Close();
        Assert.Equal(["Solta"], Marked(vm));

        Check(window, vm, "Outra");
        Check(window, vm, "Antiga");
        var several = Menu("Outra");
        Assert.Contains(several.Items.OfType<MenuItem>(), m => (string)m.Header! == Tr.Format("batch.menu.delete", 2));
        Assert.Contains(several.Items.OfType<MenuItem>(), m => (string)m.Header! == Tr.Format("batch.menu.move", 2));
        several.Close();
        window.Close();
    });
}
