using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// Recordings dragged to a folder of the tree, or out to "No folder".
public class DragToFolderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-drag-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    string Make(int day, string title, string? folder = null, int minute = 0)
    {
        var started = new DateTime(2026, 9, day, 9, minute, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        return rec.Directory;
    }

    /// Newest first: Solta, Acme, Outra, Antiga. Folders: Clientes/Acme and Vazia.
    void Library()
    {
        Make(4, "Solta");
        Make(3, "Acme", "Clientes/Acme");
        Make(2, "Outra");
        Make(1, "Antiga");
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Vazia"]}""");
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(bool folders = true)
    {
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 800 };
        window.Show();
        Run();
        // there is no system drag headless: the window is told where the pointer is, as the system would
        (data, ended) = (null, null);
        window.GetVisualDescendants().OfType<SidebarView>().Single().RunDrag = (_, transfer, _) =>
        {
            data = transfer;
            ended = new TaskCompletionSource<DragDropEffects>();
            return ended.Task;
        };
        if (folders) await vm.SetViewAsync(true);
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

    static RecordingItem Item(MainViewModel vm, string title) => vm.Recordings.Single(r => r.Title == title);
    static FolderRow Folder(MainViewModel vm, string name) => vm.TreeRows.OfType<FolderRow>().Single(f => f.Name == name);
    static IEnumerable<string> Marked(MainViewModel vm) => vm.Marked.Select(r => r.Title).Order();
    static List<string> Moves(FakeHost host) => host.Calls.Where(c => c.StartsWith("move ")).ToList();

    static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    static Point RecordingAt(MainWindow window, MainViewModel vm, string title)
    {
        var item = Item(vm, title);
        var list = Named<ListBox>(window, vm.TreeRows.Contains(item) ? "TreeList" : "LooseList");
        return Center(window, (Control)list.ContainerFromItem(item)!);
    }

    static Button FolderButton(MainWindow window, MainViewModel vm, string name) =>
        Named<ListBox>(window, "TreeList").ContainerFromItem(Folder(vm, name))!.FindDescendantOfType<Button>()!;

    static Point FolderAt(MainWindow window, MainViewModel vm, string name) => Center(window, FolderButton(window, vm, name));

    // the drag going on, if any
    IDataTransfer? data;
    TaskCompletionSource<DragDropEffects>? ended;

    static void Press(Window window, Point at, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseMove(at, modifiers);
        window.MouseDown(at, MouseButton.Left, modifiers);
        Run();
    }

    static void Release(Window window, Point at, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseUp(at, MouseButton.Left, modifiers);
        Run();
    }

    static void Click(Window window, Point at, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Press(window, at, modifiers);
        Release(window, at, modifiers);
    }

    void System(Window window, RawDragEventType type, Point at)
    {
        window.DragDrop(at, type, (IDataTransfer)data!, DragDropEffects.Move);
        Run();
    }

    void Drag(Window window, Point from, Point to)
    {
        Press(window, from);
        window.MouseMove(from + new Point(0, 12), RawInputModifiers.LeftMouseButton);
        Run();
        if (ended is null) return;
        System(window, RawDragEventType.DragEnter, to);
        System(window, RawDragEventType.DragOver, to);
    }

    void Drop(Window window, Point at)
    {
        System(window, RawDragEventType.Drop, at);
        End(window, at, DragDropEffects.Move);
    }

    /// Escape: the system takes the drag off the window and ends it.
    void Cancel(Window window, Point at)
    {
        System(window, RawDragEventType.DragLeave, at);
        End(window, at, DragDropEffects.None);
    }

    void End(Window window, Point at, DragDropEffects effect)
    {
        ended!.SetResult(effect);
        ended = null;
        Run();
        Release(window, at); // the headless pointer is still down
    }

    static Control? Label(MainWindow window) =>
        OverlayLayer.GetOverlayLayer(window)!.Children.OfType<Control>().SingleOrDefault(c => c.Name == "DragLabel");

    static string[] Said(MainWindow window) =>
        Label(window)?.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text!).ToArray() ?? [];

    static bool Lit(MainWindow window, MainViewModel vm, string folder) => FolderButton(window, vm, folder).Classes.Contains("droptarget");
    static bool LooseLit(MainWindow window) => Named<Border>(window, "LoosePane").Classes.Contains("droptarget");

    [Fact]
    public Task A_recording_dragged_onto_a_folder_moves_there() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = FolderAt(window, vm, "Vazia");

        Drag(window, RecordingAt(window, vm, "Outra"), target);

        Assert.Equal(["Outra", "Mover para Vazia"], Said(window));
        var at = Label(window)!.TranslatePoint(default, window)!.Value; // below and right: the target stays in sight
        Assert.True(at.X > target.X && at.Y > target.Y, $"label at {at}, pointer at {target}");
        Assert.True(Lit(window, vm, "Vazia"));
        Assert.False(Lit(window, vm, "Clientes"));
        Assert.Empty(Moves(host));

        Drop(window, target);

        Assert.StartsWith("move Vazia ", Assert.Single(Moves(host)));
        Assert.Equal("Vazia", Item(vm, "Outra").Folder!.ToString());
        Assert.NotNull(vm.MoveNotice);
        Assert.Null(Label(window));
        Assert.False(Lit(window, vm, "Vazia"));
        window.Close();
    });

    [Fact]
    public Task Ten_recordings_go_in_one_call_with_one_undo() => Ui(async () =>
    {
        Library();
        for (var i = 1; i <= 10; i++) Make(10, $"R{i:00}", minute: i);
        var (window, vm, host) = await OpenAsync();
        window.Height = 1600; // ten rows in the lower pane
        Run();
        Click(window, RecordingAt(window, vm, "R10"));
        Click(window, RecordingAt(window, vm, "R01"), RawInputModifiers.Shift);
        Assert.Equal(10, vm.Marked.Count);
        var target = FolderAt(window, vm, "Vazia");

        // pressing on one of them keeps them all
        Drag(window, RecordingAt(window, vm, "R05"), target);
        Assert.Equal(10, vm.Marked.Count);
        Assert.Equal(["10 gravações", "Mover para Vazia"], Said(window));
        Drop(window, target);

        Assert.Equal(10, Assert.Single(Moves(host)).Split(',').Length);
        await vm.UndoMoveCommand.ExecuteAsync(null);
        Run();
        Assert.Single(host.Calls, c => c.StartsWith("undo "));
        Assert.All(vm.Recordings.Where(r => r.Title.StartsWith('R')), r => Assert.Null(r.Folder));
        window.Close();
    });

    [Fact]
    public Task The_selection_across_the_two_panes_goes_together_but_only_what_changes_place() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Acme"));
        Run();
        Click(window, RecordingAt(window, vm, "Solta"));
        Click(window, RecordingAt(window, vm, "Acme"), RawInputModifiers.Control);
        var pane = Center(window, Named<Button>(window, "LoosePaneTitle"));

        Drag(window, RecordingAt(window, vm, "Solta"), pane);

        Assert.Equal(["Acme", "Mover para Sem pasta"], Said(window)); // Solta had no folder already
        Assert.True(LooseLit(window));
        Drop(window, pane);

        var move = Assert.Single(Moves(host)); // Solta had no folder already
        Assert.StartsWith("move - ", move);
        Assert.DoesNotContain(",", move);
        Assert.Null(Item(vm, "Acme").Folder);
        Assert.False(LooseLit(window));
        window.Close();
    });

    [Fact]
    public Task A_row_inside_a_folder_stands_for_the_folder_and_the_whole_path_is_said() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Acme"));
        Run();
        var inside = RecordingAt(window, vm, "Acme");

        Drag(window, RecordingAt(window, vm, "Solta"), inside);

        Assert.Equal("Mover para Clientes › Acme", Said(window)[1]);
        Assert.True(Lit(window, vm, "Acme"));
        Drop(window, inside);
        Assert.StartsWith("move Clientes/Acme ", Assert.Single(Moves(host)));
        window.Close();
    });

    [Fact]
    public Task The_line_of_an_empty_folder_is_that_folder() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Vazia"));
        Run();
        var note = Center(window, (Control)Named<ListBox>(window, "TreeList").ContainerFromItem(vm.TreeRows.OfType<NoteRow>().Single())!);

        Drag(window, RecordingAt(window, vm, "Outra"), note);
        Drop(window, note);

        Assert.StartsWith("move Vazia ", Assert.Single(Moves(host)));
        window.Close();
    });

    [Fact]
    public Task Where_nothing_would_change_or_there_is_no_folder_nothing_happens() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var from = RecordingAt(window, vm, "Outra");

        // its own place
        var own = RecordingAt(window, vm, "Antiga");
        Drag(window, from, own);
        Assert.Equal("Já está em Sem pasta", Said(window)[1]);
        Assert.False(LooseLit(window));
        Drop(window, own);

        // not a folder at all
        var nowhere = Center(window, Named<Button>(window, "TimelineTab"));
        Drag(window, RecordingAt(window, vm, "Outra"), nowhere);
        Assert.Equal("Solte numa pasta", Said(window)[1]);
        Drop(window, nowhere);

        Assert.Empty(Moves(host));
        Assert.Null(Label(window));
        window.Close();
    });

    // a hand that shakes while clicking must not send the rest of the selection anywhere
    [Theory]
    [InlineData("Acme")] // in a folder: the others would join it
    [InlineData("Solta")] // in no folder: the others would be taken out of theirs
    public Task A_row_being_dragged_is_not_a_place_to_drop(string held) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Acme"));
        Run();
        Click(window, RecordingAt(window, vm, "Solta"));
        Click(window, RecordingAt(window, vm, "Acme"), RawInputModifiers.Control);
        var from = RecordingAt(window, vm, held);
        var to = from + new Point(0, 6);

        Press(window, from);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        Run();
        System(window, RawDragEventType.DragEnter, to);
        System(window, RawDragEventType.DragOver, to);
        Assert.Equal(["2 gravações", "Solte numa pasta"], Said(window));
        Assert.False(LooseLit(window));
        Assert.False(Lit(window, vm, "Acme"));
        Drop(window, to);

        Assert.Empty(Moves(host));
        window.Close();
    });

    [Theory]
    [InlineData(2, "2 gravações")]
    [InlineData(1, "Solta")]
    public Task The_label_counts_only_what_will_move(int moving, string what) => Ui(async () =>
    {
        Library();
        Make(5, "Dentro", "Vazia");
        var (window, vm, host) = await OpenAsync(); // the newest is open: its folder is too
        Click(window, RecordingAt(window, vm, "Dentro"));
        Click(window, RecordingAt(window, vm, "Solta"), RawInputModifiers.Control);
        if (moving == 2) Click(window, RecordingAt(window, vm, "Outra"), RawInputModifiers.Control);
        var target = FolderAt(window, vm, "Vazia");

        Drag(window, RecordingAt(window, vm, "Solta"), target);

        Assert.Equal([what, "Mover para Vazia"], Said(window));
        Drop(window, target);
        Assert.Equal(moving, Assert.Single(Moves(host)).Split(',').Length);
        window.Close();
    });

    [Fact]
    public Task A_cancelled_drag_leaves_everything_as_it_was() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = FolderAt(window, vm, "Vazia");
        Drag(window, RecordingAt(window, vm, "Outra"), target);
        Assert.NotNull(Label(window));

        Cancel(window, target);
        Assert.Null(Label(window));
        Assert.False(Lit(window, vm, "Vazia"));

        Assert.Empty(Moves(host));
        window.Close();
    });

    [Fact]
    public Task A_closed_folder_opens_when_the_drag_rests_on_it() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        var sidebar = window.GetVisualDescendants().OfType<SidebarView>().Single();
        sidebar.HoverTime = TimeSpan.FromMilliseconds(150);
        var target = FolderAt(window, vm, "Clientes");

        Drag(window, RecordingAt(window, vm, "Outra"), target);
        Assert.True(Folder(vm, "Clientes").IsCollapsed);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Run();

        Assert.False(Folder(vm, "Clientes").IsCollapsed);
        Assert.Contains("Acme", vm.TreeRows.OfType<FolderRow>().Select(f => f.Name));
        Cancel(window, target);
        window.Close();
    });

    [Fact]
    public Task The_list_scrolls_when_the_drag_is_near_its_edge() => Ui(async () =>
    {
        for (var i = 0; i < 30; i++) Make(10, $"R{i:00}", minute: i);
        var (window, vm, _) = await OpenAsync();
        var list = Named<ListBox>(window, "LooseList");
        var scroll = list.FindDescendantOfType<ScrollViewer>()!;
        var bottom = list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 6), window)!.Value;

        Drag(window, RecordingAt(window, vm, "R29"), bottom);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Run();

        Assert.True(scroll.Offset.Y > 0);
        Cancel(window, bottom);
        var stopped = scroll.Offset.Y;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Run();
        Assert.Equal(stopped, scroll.Offset.Y);
        window.Close();
    });

    [Fact]
    public Task A_click_on_one_of_several_selects_only_it_when_the_button_comes_up() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Click(window, RecordingAt(window, vm, "Solta"));
        Click(window, RecordingAt(window, vm, "Antiga"), RawInputModifiers.Shift);
        Assert.Equal(["Antiga", "Outra", "Solta"], Marked(vm));

        var at = RecordingAt(window, vm, "Outra");
        Press(window, at);
        Assert.Equal(["Antiga", "Outra", "Solta"], Marked(vm));
        Release(window, at);

        Assert.Equal(["Outra"], Marked(vm));
        Assert.Equal("Outra", vm.SelectedItem!.Title);
        Assert.Single(Named<ListBox>(window, "LooseList").SelectedItems!);

        // and the keyboard and Shift go on from it
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Run();
        Assert.Equal(["Antiga"], Marked(vm));
        Click(window, RecordingAt(window, vm, "Antiga"));
        Click(window, RecordingAt(window, vm, "Solta"), RawInputModifiers.Shift);
        Assert.Equal(["Antiga", "Outra", "Solta"], Marked(vm));
        window.Close();
    });

    [Fact]
    public Task A_recording_folded_away_is_not_dragged_along() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        vm.ToggleFolderCommand.Execute(Folder(vm, "Acme"));
        Run();
        Click(window, RecordingAt(window, vm, "Acme"));
        Click(window, RecordingAt(window, vm, "Outra"), RawInputModifiers.Control);
        vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        var target = FolderAt(window, vm, "Vazia");

        Drag(window, RecordingAt(window, vm, "Outra"), target);
        Drop(window, target);

        Assert.DoesNotContain(",", Assert.Single(Moves(host)));
        Assert.Equal("Clientes/Acme", Item(vm, "Acme").Folder!.ToString());
        window.Close();
    });

    [Fact]
    public Task The_timeline_has_nowhere_to_drop_so_nothing_is_dragged() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders: false);
        var list = Named<ListBox>(window, "RecordingsList");
        var from = Center(window, (Control)list.ContainerFromItem(Item(vm, "Outra"))!);

        Drag(window, from, Center(window, Named<Button>(window, "FoldersTab")));

        Assert.Null(Label(window));
        window.Close();
    });
}
