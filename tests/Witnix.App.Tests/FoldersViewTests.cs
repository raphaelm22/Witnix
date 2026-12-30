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
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// The "Folders" view of the sidebar: the tree and "No folder" in two panes.
public class FoldersViewTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-folders-view-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    string Make(int day, string title, string? folder = null)
    {
        var started = new DateTime(2026, 9, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        return rec.Directory;
    }

    /// Newest first: Solta, Acme, Sprint (three levels deep), Antiga.
    void Library()
    {
        Make(4, "Solta");
        Make(3, "Acme", "Clientes/Acme");
        Make(2, "Sprint", "Clientes/Acme/Sprints");
        Make(1, "Antiga");
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Vazia"]}""");
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(FakeHost? host = null, bool folders = true)
    {
        Tr.Instance.Use("pt-BR");
        host ??= new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
        window.Show();
        Run();
        if (folders && !vm.FoldersView) await vm.SetViewAsync(true);
        Run();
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

    static void Press(Window window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
        Run();
    }

    static void Click(Window window, Control control, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left, modifiers);
        window.MouseUp(at, MouseButton.Left, modifiers);
        Run();
    }

    /// A tree row as text: folders "name (count)" with their depth, recordings by title.
    static string Line(ListEntry entry) => entry switch
    {
        FolderRow f => new string('.', f.Depth) + $"{f.Name} ({f.Count})",
        RecordingItem r => r.Title,
        _ => "-",
    };

    static IEnumerable<string> Tree(MainViewModel vm) => vm.TreeRows.Select(Line);
    static IEnumerable<string> Loose(MainViewModel vm) => vm.LooseRows.Select(Line);
    static IEnumerable<string> Marked(MainViewModel vm) => vm.Marked.Select(r => r.Title).Order();

    static FolderRow Folder(MainViewModel vm, string name) => vm.TreeRows.OfType<FolderRow>().Single(f => f.Name == name);

    static void Expand(MainViewModel vm, params string[] names)
    {
        foreach (var name in names) vm.ToggleFolderCommand.Execute(Folder(vm, name));
        Run();
    }

    static RecordingItem Item(MainViewModel vm, string title) => vm.Recordings.Single(r => r.Title == title);

    static Control Row(MainWindow window, string list, ListEntry entry) =>
        (Control)Named<ListBox>(window, list).ContainerFromItem(entry)!;

    [Fact]
    public Task Someone_who_updates_starts_on_the_timeline_and_the_view_is_remembered() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync(folders: false);
        Assert.False(vm.FoldersView);
        Assert.True(Named<ListBox>(window, "RecordingsList").IsEffectivelyVisible);
        Assert.False(Named<ListBox>(window, "LooseList").IsEffectivelyVisible);

        Press(window, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
        Assert.True(vm.FoldersView);
        Assert.False(Named<ListBox>(window, "RecordingsList").IsEffectivelyVisible);
        Assert.True(Named<ListBox>(window, "LooseList").IsEffectivelyVisible);
        window.Close();

        var (again, reopened, _) = await OpenAsync(host, folders: false);
        Assert.True(reopened.FoldersView);
        Press(again, Key.D1, PhysicalKey.Digit1, RawInputModifiers.Control);
        Assert.False(reopened.FoldersView);
        again.Close();
    });

    [Fact]
    public Task Starting_on_the_folders_highlights_the_open_recording() => Ui(async () =>
    {
        Library();
        var host = new FakeHost(root);
        host.Settings.Ui.FoldersView = true;
        var (window, vm, _) = await OpenAsync(host, folders: false);

        Assert.Equal(vm.SelectedItem, Named<ListBox>(window, "LooseList").SelectedItem);
        window.Close();
    });

    [Fact]
    public Task The_tree_shows_empty_folders_and_three_levels_with_counts() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Assert.Equal(["Clientes (2)", "Vazia (0)"], Tree(vm));
        Assert.Equal(["Solta", "Antiga"], Loose(vm));
        Assert.Equal("4", vm.FolderCount); // Clientes, Acme, Sprints and Vazia
        Assert.Equal("2", vm.LooseCount);

        Expand(vm, "Clientes", "Acme", "Sprints", "Vazia");

        Assert.Equal(["Clientes (2)", ".Acme (2)", "..Sprints (1)", "Sprint", "Acme", "Vazia (0)", "-"], Tree(vm));
        Assert.True(Row(window, "TreeList", Item(vm, "Sprint")).Bounds.Width > 0);
        var indent = (ListEntry e) => ((ListBoxItem)Row(window, "TreeList", e)).Padding.Left;
        Assert.True(indent(Item(vm, "Sprint")) > indent(Item(vm, "Acme")));
        window.Close();
    });

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    public Task Folders_with_recordings_show_without_a_usable_list(string? content) => Ui(async () =>
    {
        Library();
        var list = Path.Combine(root, FolderList.FileName);
        if (content is null) File.Delete(list);
        else File.WriteAllText(list, content);
        var (window, vm, _) = await OpenAsync();

        Assert.Equal(["Clientes (2)"], Tree(vm));
        window.Close();
    });

    [Fact]
    public Task Switching_keeps_the_open_recording_selected_and_in_sight() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders: false);
        vm.SelectedItem = Item(vm, "Sprint");
        await vm.ToggleFoldersPaneCommand.ExecuteAsync(null);
        Run();

        Press(window, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);

        Assert.True(vm.FoldersPaneOpen);
        Assert.Equal("Sprint", vm.SelectedItem!.Title);
        Assert.Contains("Sprint", Tree(vm));
        Assert.Equal(["Sprint"], Marked(vm));
        Assert.Equal(vm.SelectedItem, Named<ListBox>(window, "TreeList").SelectedItem);
        Assert.Equal("Sprint", vm.Selected!.Item!.Title);

        Press(window, Key.D1, PhysicalKey.Digit1, RawInputModifiers.Control);

        Assert.Equal("Sprint", vm.SelectedItem!.Title);
        Assert.Equal(vm.SelectedItem, Named<ListBox>(window, "RecordingsList").SelectedItem);
        window.Close();
    });

    [Fact]
    public Task The_two_panes_share_one_selection() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Expand(vm, "Clientes", "Acme");

        Click(window, Row(window, "TreeList", Item(vm, "Acme")));
        Assert.Equal(["Acme"], Marked(vm));
        Assert.Equal("Acme", vm.SelectedItem!.Title);

        Click(window, Row(window, "LooseList", Item(vm, "Antiga")), RawInputModifiers.Control);
        Assert.Equal(["Acme", "Antiga"], Marked(vm));
        Assert.Equal(["Acme", "Antiga"], window.SelectedRecordings().Select(r => r.Title).Order());

        Click(window, Row(window, "LooseList", Item(vm, "Solta")));
        Assert.Equal(["Solta"], Marked(vm));
        Assert.Empty(Named<ListBox>(window, "TreeList").SelectedItems!);

        // the row already selected in its pane, with another marked in the other one
        Click(window, Row(window, "TreeList", Item(vm, "Acme")), RawInputModifiers.Control);
        Click(window, Row(window, "LooseList", Item(vm, "Solta")));
        Assert.Equal(["Solta"], Marked(vm));
        Assert.Equal("Solta", vm.SelectedItem!.Title);
        window.Close();
    });

    [Fact]
    public Task What_is_collapsed_leaves_the_selection() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Expand(vm, "Clientes", "Acme");
        Click(window, Row(window, "TreeList", Item(vm, "Acme")));
        Click(window, Row(window, "LooseList", Item(vm, "Antiga")), RawInputModifiers.Control);

        Expand(vm, "Clientes");

        Assert.Equal(["Antiga"], Marked(vm));
        Assert.Equal(["Antiga"], window.SelectedRecordings().Select(r => r.Title));

        await vm.ToggleLoosePaneCommand.ExecuteAsync(null);
        Run();
        Assert.Empty(vm.Marked);

        await vm.ToggleLoosePaneCommand.ExecuteAsync(null);
        Expand(vm, "Clientes");
        Assert.Contains("Acme", Tree(vm)); // still expanded below
        window.Close();
    });

    [Fact]
    public Task The_headers_delete_acts_on_the_open_recording_when_it_is_folded_away() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        Expand(vm, "Clientes", "Acme");
        Click(window, Row(window, "TreeList", Item(vm, "Acme")));
        Click(window, Row(window, "LooseList", Item(vm, "Antiga")), RawInputModifiers.Control);
        Expand(vm, "Clientes");
        Assert.Equal("Acme", vm.SelectedItem!.Title);
        Assert.Equal(["Antiga"], Marked(vm));

        var header = window.GetVisualDescendants().OfType<RecordingHeaderView>().Single();
        var menu = header.GetVisualDescendants().OfType<Button>().Select(b => b.Flyout).OfType<MenuFlyout>().Single();
        menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == Tr.Get("recording.delete")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();

        var confirm = Assert.Single(window.OwnedWindows);
        var said = confirm.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text ?? "").ToList();
        Assert.Contains(Tr.Format("delete.one", "Acme"), said);
        confirm.Close();

        // in the panes, Delete still acts on what is selected there
        Row(window, "LooseList", Item(vm, "Antiga")).Focus(NavigationMethod.Directional);
        Press(window, Key.Delete, PhysicalKey.Delete);
        var second = Assert.Single(window.OwnedWindows);
        Assert.Contains(Tr.Format("delete.one", "Antiga"), second.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text ?? ""));
        second.Close();
        window.Close();
    });

    [Fact]
    public Task Choosing_the_view_already_shown_keeps_the_search() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        vm.SearchText = "acme";
        await vm.SearchCommand.ExecuteAsync(null);
        Run();

        Press(window, Key.D2, PhysicalKey.Digit2, RawInputModifiers.Control);
        Assert.True(vm.ShowingResults);
        Assert.Equal("acme", vm.SearchText);

        Press(window, Key.D1, PhysicalKey.Digit1, RawInputModifiers.Control);
        Assert.False(vm.ShowingResults);
        window.Close();
    });

    [Fact]
    public Task A_moved_or_new_recording_updates_the_tree_and_keeps_what_was_expanded_and_selected() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        Expand(vm, "Clientes");
        Click(window, Row(window, "LooseList", Item(vm, "Solta")));

        await vm.MoveAsync([Item(vm, "Solta")], FolderPath.TryCreate("Vazia"));
        Run();

        Assert.Equal(["Clientes (2)", ".Acme (2)", "Vazia (1)", "Solta"], Tree(vm));
        Assert.Equal(["Antiga"], Loose(vm));
        Assert.Equal("1", vm.LooseCount);
        Assert.Equal(["Solta"], Marked(vm));
        Assert.Equal(Item(vm, "Solta"), Named<ListBox>(window, "TreeList").SelectedItem);

        host.RaiseChanged(Make(5, "Nova"));
        Run();

        Assert.Equal(["Nova", "Antiga"], Loose(vm));
        Assert.Equal(["Solta"], Marked(vm));
        Assert.Contains(".Acme (2)", Tree(vm));
        window.Close();
    });

    [Fact]
    public Task Arrows_open_and_close_a_folder_and_Delete_on_it_only_asks() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var row = Row(window, "TreeList", Folder(vm, "Clientes"));
        row.GetVisualDescendants().OfType<Button>().First().Focus(NavigationMethod.Directional);

        Press(window, Key.Right, PhysicalKey.ArrowRight);
        Assert.Contains(".Acme (2)", Tree(vm));
        Press(window, Key.Left, PhysicalKey.ArrowLeft);
        Assert.DoesNotContain(".Acme (2)", Tree(vm));

        Press(window, Key.Delete, PhysicalKey.Delete);
        Assert.Single(window.OwnedWindows).Close(); // about the folder: no recording goes
        Run();
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("delete") || c.StartsWith("remove"));
        row.GetVisualDescendants().OfType<Button>().First().Focus(NavigationMethod.Directional);

        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(Folder(vm, "Vazia"), (window.FocusManager!.GetFocusedElement() as Control)?.DataContext);
        window.Close();
    });

    [Fact]
    public Task A_closed_folder_and_an_open_one_point_different_ways() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        // the icon is an arrow down, turned to the right while the folder is closed
        double Turn() => Row(window, "TreeList", Folder(vm, "Clientes")).GetVisualDescendants().OfType<IconView>().First().Turn;
        Assert.Equal(-90, Turn());

        Expand(vm, "Clientes");

        Assert.Equal(0, Turn());
        window.Close();
    });

    [Fact]
    public Task The_divider_moves_by_keyboard_returns_to_the_middle_and_is_remembered() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var panes = Named<Grid>(window, "Panes");
        double Share() => panes.Children[0].Bounds.Height / (panes.Children[0].Bounds.Height + panes.Children[^1].Bounds.Height);
        Assert.Equal(0.5, Share(), 0.02);

        var split = Named<GridSplitter>(window, "PaneSplit");
        split.Focus(NavigationMethod.Tab);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(0.6, vm.FoldersSplit, 0.001);
        Assert.Equal(0.6, Share(), 0.02);
        Assert.Equal(0.6, host.Settings.Ui.FoldersSplit, 0.001);

        for (var i = 0; i < 30; i++) Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(panes.Children[^1].Bounds.Height >= 86, "an open pane never vanishes");

        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(0.5, vm.FoldersSplit);
        window.Close();
    });

    [Fact]
    public Task Dragging_the_divider_is_remembered_and_a_double_click_halves_it() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var split = Named<GridSplitter>(window, "PaneSplit");
        var at = split.TranslatePoint(new Point(split.Bounds.Width / 2, split.Bounds.Height / 2), window)!.Value;

        window.MouseDown(at, MouseButton.Left);
        window.MouseMove(at + new Point(0, 80), RawInputModifiers.LeftMouseButton);
        window.MouseUp(at + new Point(0, 80), MouseButton.Left);
        Run();

        Assert.True(host.Settings.Ui.FoldersSplit > 0.55, host.Settings.Ui.FoldersSplit.ToString());

        at = split.TranslatePoint(new Point(split.Bounds.Width / 2, split.Bounds.Height / 2), window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
        }
        Run();

        Assert.Equal(0.5, vm.FoldersSplit);
        Assert.Equal(0.5, host.Settings.Ui.FoldersSplit);
        window.Close();
    });

    [Fact]
    public Task A_closed_pane_is_remembered_and_leaves_its_room_to_the_other() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();

        await vm.ToggleFoldersPaneCommand.ExecuteAsync(null);
        Run();

        Assert.False(Named<ListBox>(window, "TreeList").IsEffectivelyVisible);
        Assert.False(Named<GridSplitter>(window, "PaneSplit").IsEffectivelyVisible);
        Assert.True(host.Settings.Ui.FoldersPaneCollapsed);
        var panes = Named<Grid>(window, "Panes");
        Assert.True(panes.Children[^1].Bounds.Height > panes.Bounds.Height - 60);
        window.Close();

        var (again, reopened, _) = await OpenAsync(host);
        Assert.False(reopened.FoldersPaneOpen);
        await reopened.ToggleFoldersPaneCommand.ExecuteAsync(null);
        await reopened.ToggleLoosePaneCommand.ExecuteAsync(null); // the newest recording is in it
        again.Close();

        var (third, last, _) = await OpenAsync(host);
        Assert.False(last.LoosePaneOpen);
        Assert.Empty(last.Marked);
        third.Close();
    });

    [Fact]
    public Task Five_hundred_recordings_are_virtualized() => Ui(async () =>
    {
        for (var i = 0; i < 500; i++)
        {
            var started = new DateTime(2026, 1, 1).AddHours(i);
            var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
            var meta = RecordingMetadata.Start(rec, started);
            meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
            rec.WriteMetadata(meta);
        }
        var (window, vm, _) = await OpenAsync();

        Assert.Equal(500, vm.LooseRows.Count);
        Assert.InRange(Named<ListBox>(window, "LooseList").GetRealizedContainers().Count(), 1, 40);
        window.Close();
    });
}
