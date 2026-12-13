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

/// Folders dragged into another folder of the tree, or to the top level.
public class DragFolderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-drag-folder-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    void Make(int day, string title, string? folder = null, int minute = 0)
    {
        var started = new DateTime(2026, 9, day, 9, minute, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
    }

    /// Folders: Clientes/Acme/Sprints and Produto.
    void Library(params string[] more)
    {
        Make(4, "Solta");
        Make(3, "Acme", "Clientes/Acme");
        Make(2, "Sprint", "Clientes/Acme/Sprints");
        var folders = string.Join(",", ((string[])["Clientes", "Produto", .. more]).Select(f => $"\"{f}\""));
        File.WriteAllText(Path.Combine(root, FolderList.FileName), $$"""{"folders":[{{folders}}]}""");
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(bool open = true)
    {
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = 1240, Height = 1100 };
        window.Show();
        Run();
        (data, ended) = (null, null);
        window.GetVisualDescendants().OfType<SidebarView>().Single().RunDrag = (_, transfer, _) =>
        {
            data = transfer;
            ended = new TaskCompletionSource<DragDropEffects>();
            return ended.Task;
        };
        await vm.SetViewAsync(true);
        Run();
        if (open)
            foreach (var name in (string[])["Clientes", "Acme", "Sprints"])
                if (Folder(vm, name).IsCollapsed)
                {
                    vm.ToggleFolderCommand.Execute(Folder(vm, name));
                    Run();
                }
        return (window, vm, host);
    }

    static void Run()
    {
        for (var i = 0; i < 4; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static FolderRow Folder(MainViewModel vm, string name) => vm.TreeRows.OfType<FolderRow>().First(f => f.Name == name);
    static List<string> Relocations(FakeHost host) => host.Calls.Where(c => c.StartsWith("relocate ")).ToList();

    static Point Center(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    static Button FolderButton(MainWindow window, MainViewModel vm, string name) =>
        Named<ListBox>(window, "TreeList").ContainerFromItem(Folder(vm, name))!.FindDescendantOfType<Button>()!;

    static Point FolderAt(MainWindow window, MainViewModel vm, string name) => Center(window, FolderButton(window, vm, name));

    static Point RecordingAt(MainWindow window, MainViewModel vm, string title)
    {
        var item = vm.Recordings.Single(r => r.Title == title);
        var list = Named<ListBox>(window, vm.TreeRows.Contains(item) ? "TreeList" : "LooseList");
        return Center(window, (Control)list.ContainerFromItem(item)!);
    }

    static Point Heading(MainWindow window) => Center(window, Named<Button>(window, "FoldersPaneTitle"));

    static Point BelowTheTree(MainWindow window)
    {
        var list = Named<ListBox>(window, "TreeList");
        return list.TranslatePoint(new Point(list.Bounds.Width / 2, list.Bounds.Height - 4), window)!.Value;
    }

    IDataTransfer? data;
    TaskCompletionSource<DragDropEffects>? ended;

    static void Press(Window window, Point at)
    {
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        Run();
    }

    static void Release(Window window, Point at)
    {
        window.MouseUp(at, MouseButton.Left);
        Run();
    }

    void System(Window window, RawDragEventType type, Point at)
    {
        window.DragDrop(at, type, (IDataTransfer)data!, DragDropEffects.Move);
        Run();
    }

    void Over(Window window, Point at)
    {
        System(window, RawDragEventType.DragEnter, at);
        System(window, RawDragEventType.DragOver, at);
    }

    void Drag(Window window, Point from, Point to)
    {
        Press(window, from);
        window.MouseMove(from + new Point(0, 12), RawInputModifiers.LeftMouseButton);
        Run();
        Assert.NotNull(ended);
        Over(window, to);
    }

    void Drop(Window window, Point at)
    {
        System(window, RawDragEventType.Drop, at);
        End(window, at, DragDropEffects.Move);
    }

    void End(Window window, Point at, DragDropEffects effect)
    {
        ended!.SetResult(effect);
        ended = null;
        Run();
        // the headless pointer is still down; a dialog may be up by now
        Release(window, at);
    }

    static Control? Label(MainWindow window) =>
        OverlayLayer.GetOverlayLayer(window)!.Children.OfType<Control>().SingleOrDefault(c => c.Name == "DragLabel");

    static string[] Said(MainWindow window) =>
        Label(window)?.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text!).ToArray() ?? [];

    static string Text(Window window) => string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text));

    static bool Lit(MainWindow window, MainViewModel vm, string folder) => FolderButton(window, vm, folder).Classes.Contains("droptarget");
    static bool TopLit(MainWindow window) => Named<Border>(window, "FoldersHead").Classes.Contains("droptarget");

    static Window Answer(MainWindow window, bool yes)
    {
        var confirm = Assert.IsType<ConfirmWindow>(Assert.Single(window.OwnedWindows));
        confirm.Close(yes);
        Run();
        return confirm;
    }

    [Fact]
    public Task A_folder_dropped_on_another_is_asked_about_as_the_menu_does() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = FolderAt(window, vm, "Produto");

        Drag(window, FolderAt(window, vm, "Acme"), target);

        Assert.Equal(["Pasta Clientes › Acme", "Mover para Produto"], Said(window));
        Assert.True(Lit(window, vm, "Produto"));
        Assert.False(TopLit(window));
        Drop(window, target);

        Assert.Null(Label(window));
        Assert.False(Lit(window, vm, "Produto"));
        Assert.Empty(Relocations(host)); // not before the yes
        var said = Text(Assert.Single(window.OwnedWindows));
        Assert.Contains("De: Clientes › Acme", said);
        Assert.Contains("Para: Produto › Acme", said);
        Assert.Contains("2 gravações e 1 subpasta", said);
        Answer(window, true);

        Assert.Equal(["relocate Clientes/Acme > Produto/Acme"], Relocations(host));
        Assert.Equal("Pasta movida: Clientes › Acme → Produto › Acme", vm.MoveNotice);
        Assert.True(vm.CanUndoMove);
        window.Close();
    });

    [Fact]
    public Task Saying_no_moves_nothing() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = FolderAt(window, vm, "Produto");
        Drag(window, FolderAt(window, vm, "Acme"), target);
        Drop(window, target);

        Answer(window, false);

        Assert.Empty(Relocations(host));
        Assert.Null(vm.MoveNotice);
        window.Close();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_heading_and_the_room_below_the_tree_are_the_top_level(bool heading) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = heading ? Heading(window) : BelowTheTree(window);

        Drag(window, FolderAt(window, vm, "Acme"), target);

        Assert.Equal(["Pasta Clientes › Acme", "Mover para Nível principal"], Said(window));
        Assert.True(TopLit(window));
        Drop(window, target);
        Assert.False(TopLit(window));
        Answer(window, true);
        Assert.Equal(["relocate Clientes/Acme > Acme"], Relocations(host));
        window.Close();
    });

    [Theory]
    [InlineData("Clientes", "Clientes", "Uma pasta não vai para dentro dela mesma")]
    [InlineData("Clientes", "Acme", "Uma pasta não vai para dentro dela mesma")]
    [InlineData("Acme", "rec:Sprint", "Uma pasta não vai para dentro dela mesma")]
    [InlineData("Acme", "Clientes", "Já está em Clientes")]
    [InlineData("Clientes", "Produto", "Passaria de 3 níveis")]
    [InlineData("Clientes", "top", "Já está em Nível principal")]
    [InlineData("Acme", "rec:Solta", "Solte numa pasta ou no nível principal")]
    public Task Where_a_folder_cannot_go_is_said_and_dropping_does_nothing(string dragged, string over, string why) => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = over == "top" ? Heading(window)
            : over.StartsWith("rec:") ? RecordingAt(window, vm, over[4..])
            : FolderAt(window, vm, over);

        Drag(window, FolderAt(window, vm, dragged), target);

        Assert.Equal(why, Said(window)[1]);
        Assert.False(TopLit(window));
        Assert.All(vm.TreeRows.OfType<FolderRow>(), f => Assert.False(f.IsDropTarget));
        Drop(window, target);
        Assert.Empty(window.OwnedWindows);
        Assert.Empty(Relocations(host));
        window.Close();
    });

    [Fact]
    public Task A_shaky_click_on_a_folder_moves_nothing_and_a_plain_one_still_folds_it() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var from = FolderAt(window, vm, "Acme");

        // under the threshold: a click
        Press(window, from);
        window.MouseMove(from + new Point(3, 3), RawInputModifiers.LeftMouseButton);
        Run();
        Assert.Null(ended);
        Release(window, from + new Point(3, 3));
        Assert.True(Folder(vm, "Acme").IsCollapsed);

        // past it: a drag, and its own row is no place
        var to = FolderAt(window, vm, "Acme") + new Point(0, 6);
        Press(window, FolderAt(window, vm, "Acme"));
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        Run();
        Over(window, to);
        Assert.False(Lit(window, vm, "Acme"));
        Drop(window, to);

        Assert.True(Folder(vm, "Acme").IsCollapsed); // no click came of it
        Assert.Empty(window.OwnedWindows);
        Assert.Empty(Relocations(host));
        window.Close();
    });

    [Fact]
    public Task A_drag_given_up_leaves_everything_as_it_was() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var target = FolderAt(window, vm, "Produto");
        Drag(window, FolderAt(window, vm, "Acme"), target);

        System(window, RawDragEventType.DragLeave, target); // Escape
        End(window, target, DragDropEffects.None);

        Assert.Null(Label(window));
        Assert.False(Lit(window, vm, "Produto"));
        Assert.False(Folder(vm, "Acme").IsCollapsed);
        Assert.Empty(window.OwnedWindows);
        Assert.Empty(Relocations(host));
        window.Close();
    });

    [Fact]
    public Task Moving_onto_a_folder_of_the_same_name_warns_of_the_merge() => Ui(async () =>
    {
        Library("Produto/Acme");
        var (window, vm, host) = await OpenAsync();
        var target = FolderAt(window, vm, "Produto");
        Drag(window, FolderAt(window, vm, "Acme"), target);
        Drop(window, target);

        Assert.Contains("mescladas", Text(Assert.Single(window.OwnedWindows)));
        Answer(window, true);

        Assert.Equal(["relocate Clientes/Acme > Produto/Acme merge"], Relocations(host));
        window.Close();
    });

    [Theory]
    [InlineData("Produto", "Clientes", true)]
    [InlineData("Clientes", "Clientes", false)] // what is inside it is no place: no use opening it
    public Task A_closed_folder_opens_when_a_folder_rests_on_it(string dragged, string over, bool opens) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(open: false);
        window.GetVisualDescendants().OfType<SidebarView>().Single().HoverTime = TimeSpan.FromMilliseconds(150);
        if (!Folder(vm, "Clientes").IsCollapsed) vm.ToggleFolderCommand.Execute(Folder(vm, "Clientes"));
        Run();
        var target = FolderAt(window, vm, over);

        Drag(window, FolderAt(window, vm, dragged), target);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Run();

        Assert.Equal(opens, !Folder(vm, "Clientes").IsCollapsed);
        System(window, RawDragEventType.DragLeave, target);
        End(window, target, DragDropEffects.None);
        window.Close();
    });

    [Fact]
    public Task The_tree_scrolls_when_a_folder_is_dragged_near_its_edge() => Ui(async () =>
    {
        Library([.. Enumerable.Range(1, 40).Select(i => $"Zeta{i:00}")]);
        var (window, vm, _) = await OpenAsync(open: false);
        var scroll = Named<ListBox>(window, "TreeList").FindDescendantOfType<ScrollViewer>()!;
        var bottom = BelowTheTree(window);

        Drag(window, FolderAt(window, vm, "Produto"), bottom);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        Run();

        Assert.True(scroll.Offset.Y > 0);
        System(window, RawDragEventType.DragLeave, bottom);
        End(window, bottom, DragDropEffects.None);
        window.Close();
    });

    [Fact]
    public Task A_folder_being_renamed_is_not_dragged() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        var from = FolderAt(window, vm, "Produto");
        vm.BeginRename(Folder(vm, "Produto"));
        Run();

        Press(window, from);
        window.MouseMove(from + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        Run();

        Assert.Null(ended);
        Release(window, from);
        window.Close();
    });
}
