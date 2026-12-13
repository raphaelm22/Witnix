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

/// Renaming, moving and removing folders from the tree, and the text boxes' menu.
public class ManageFoldersViewTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-manage-folders-").FullName;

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

    void Library()
    {
        Make(4, "Solta");
        Make(3, "Acme", "Clientes/Acme");
        Make(2, "Sprint", "Clientes/Acme/Sprints");
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Clientes","Produto"]}""");
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(string language = "pt-BR", int width = 1240, int height = 800)
    {
        Tr.Instance.Use(language);
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        Run();
        await vm.SetViewAsync(true);
        Run();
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

    static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Run();
    }

    // a key that closes its dialog: there is no window left to release it on
    static void Enter(Window dialog)
    {
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Run();
    }

    static FolderRow Folder(MainViewModel vm, string name) => vm.TreeRows.OfType<FolderRow>().Single(f => f.Name == name);
    static IEnumerable<string> Folders(MainViewModel vm) => vm.TreeRows.OfType<FolderRow>().Select(f => f.Path.ToString());

    static void Expand(MainViewModel vm, params string[] names)
    {
        foreach (var name in names) vm.ToggleFolderCommand.Execute(Folder(vm, name));
        Run();
    }

    static ListBox Tree(MainWindow window) => window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "TreeList");
    static Control Container(MainWindow window, ListEntry row) => Tree(window).ContainerFromItem(row)!;
    static Button RowButton(MainWindow window, ListEntry row) => Container(window, row).GetVisualDescendants().OfType<Button>().First();
    static T In<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
    static string? Stored(string dir) => (string?)new RecordingFolder(dir).ReadMetadata()!.Node["folder"];
    static string Said(Window window) => string.Join("\n", window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text));

    static TextBox BeginRename(MainWindow window, MainViewModel vm, string name)
    {
        var row = Folder(vm, name);
        RowButton(window, row).Focus(NavigationMethod.Directional);
        Press(window, Key.F2, PhysicalKey.F2);
        var box = In<TextBox>(Container(window, row), "FolderName");
        Assert.True(box.IsFocused);
        Assert.Equal(name, box.Text);
        return box;
    }

    [Fact]
    public Task The_folder_menu_opens_with_the_mouse_and_stops_subfolders_at_the_third_level() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Expand(vm, "Clientes", "Acme");

        foreach (var (name, canNest) in new[] { ("Clientes", true), ("Sprints", false) })
        {
            var button = RowButton(window, Folder(vm, name));
            var at = button.TranslatePoint(new Point(40, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Run();
            var menu = button.ContextMenu!;
            Assert.True(menu.IsOpen);
            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Nova subpasta", "Renomear", "Mover pasta para…", "Apagar pasta"], items.Select(i => i.Header));
            Assert.Equal(canNest, items[0].IsEnabled);
            menu.Close();
            Run();
        }
        window.Close();
    });

    [Fact]
    public Task F2_renames_in_the_row_and_Undo_takes_it_back() => Ui(async () =>
    {
        Library();
        var sprint = Path.Combine(root, "recording_20260902_090000");
        var (window, vm, host) = await OpenAsync();
        Expand(vm, "Clientes", "Acme");

        var box = BeginRename(window, vm, "Acme");
        box.Text = "Beta";
        Press(window, Key.Enter, PhysicalKey.Enter);

        Assert.Contains("relocate Clientes/Acme > Clientes/Beta", host.Calls);
        Assert.Equal("Clientes/Beta/Sprints", Stored(sprint));
        Assert.Contains("Clientes/Beta/Sprints", Folders(vm)); // what was open stays open
        Assert.Equal("Pasta renomeada: Clientes › Acme → Clientes › Beta", vm.MoveNotice);

        await vm.UndoMoveCommand.ExecuteAsync(null);
        Run();

        Assert.Equal("Clientes/Acme/Sprints", Stored(sprint));
        Assert.Contains("Clientes/Acme/Sprints", Folders(vm));
        window.Close();
    });

    [Theory]
    [InlineData("  ", "Dê um nome à pasta")]
    [InlineData("a/b", @"O nome não pode ter / nem \")]
    [InlineData(@"a\b", @"O nome não pode ter / nem \")]
    [InlineData("produto", "Já existe uma pasta com esse nome aqui")]
    [InlineData("sem pasta", "Já existe uma pasta com esse nome aqui")]
    public Task What_is_wrong_with_a_name_is_said_in_the_row(string typed, string error) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        var box = BeginRename(window, vm, "Clientes");

        box.Text = typed;
        Press(window, Key.Enter, PhysicalKey.Enter);

        var row = Folder(vm, "Clientes");
        Assert.True(row.IsEditing);
        Assert.Equal(typed, box.Text);
        Assert.Equal(error, In<TextBlock>(Container(window, row), "FolderNameError").Text);
        Assert.Equal("Clientes/Acme", Stored(Path.Combine(root, "recording_20260903_090000")));
        window.Close();
    });

    [Fact]
    public Task Escape_and_leaving_the_box_give_the_rename_up() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();

        BeginRename(window, vm, "Clientes").Text = "Outra";
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(Folder(vm, "Clientes").IsEditing);

        BeginRename(window, vm, "Clientes").Text = "Outra";
        RowButton(window, Folder(vm, "Produto")).Focus(NavigationMethod.Pointer);
        Run();
        Assert.False(Folder(vm, "Clientes").IsEditing);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("relocate"));
        window.Close();
    });

    [Fact]
    public Task Deleting_says_the_whole_path_and_what_is_affected_and_keeps_the_recordings() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        Expand(vm, "Clientes");
        RowButton(window, Folder(vm, "Acme")).Focus(NavigationMethod.Directional);

        Press(window, Key.Delete, PhysicalKey.Delete);

        var confirm = Assert.Single(window.OwnedWindows);
        var said = Said(confirm);
        Assert.Contains("“Clientes › Acme”", said);
        Assert.Contains("2 gravações e 1 subpasta", said);
        Assert.Contains("sobe para “Clientes”", said);
        confirm.Close(true);
        Run();

        Assert.Contains("remove Clientes/Acme", host.Calls);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("delete"));
        Assert.Equal("Clientes", Stored(Path.Combine(root, "recording_20260903_090000")));
        Assert.Equal("Clientes/Sprints", Stored(Path.Combine(root, "recording_20260902_090000")));
        Assert.True(vm.CanUndoMove);
        window.Close();
    });

    [Fact]
    public Task Moving_offers_only_where_it_can_go_and_asks_with_both_paths() => Ui(async () =>
    {
        Library();
        Make(1, "Outra", "Produto/Acme");
        var (window, vm, host) = await OpenAsync();
        var acme = FolderPath.Parse("Clientes/Acme")!;

        // its child makes it two levels: not into "Produto/Acme", not where it is
        Assert.Equal([null, "Produto"], vm.MoveTargets(acme).Select(f => f?.ToString()));
        var (question, merge) = vm.MoveFolderQuestion(acme, FolderPath.Parse("Produto"));
        Assert.True(merge);
        Assert.Contains("De: Clientes › Acme", question);
        Assert.Contains("Para: Produto › Acme", question);
        Assert.Contains("2 gravações e 1 subpasta", question);
        Assert.Contains("mescladas", question);

        await vm.MoveFolderAsync(acme, FolderPath.Parse("Produto"), merge);
        Run();

        Assert.Contains("relocate Clientes/Acme > Produto/Acme merge", host.Calls);
        Assert.Equal("Pasta movida: Clientes › Acme → Produto › Acme", vm.MoveNotice);
        window.Close();
    });

    [Fact]
    public Task The_menu_moves_through_the_picker_and_the_question() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        Expand(vm, "Clientes");
        var button = RowButton(window, Folder(vm, "Acme"));
        var move = button.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Name == "MenuMoveFolder");
        button.RaiseEvent(new ContextRequestedEventArgs());
        Run();

        move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();
        var picker = Assert.IsType<MoveWindow>(Assert.Single(window.OwnedWindows));
        Assert.Contains("“Clientes › Acme”", Said(picker));
        Enter(picker); // the top level comes first

        var confirm = Assert.Single(window.OwnedWindows);
        Assert.Contains("Para: Acme", Said(confirm));
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("relocate"));
        confirm.Close(true);
        Run();
        Assert.Contains("relocate Clientes/Acme > Acme", host.Calls);
        window.Close();
    });

    [Fact]
    public Task A_folder_made_there_after_the_question_is_not_merged_with() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var acme = FolderPath.Parse("Clientes/Acme")!;
        var (question, merge) = vm.MoveFolderQuestion(acme, FolderPath.Parse("Produto"));
        Assert.False(merge);
        Assert.DoesNotContain("mescladas", question);
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Clientes","Produto/Acme"]}""");

        await vm.MoveFolderAsync(acme, FolderPath.Parse("Produto"), merge);
        Run();

        Assert.Contains("relocate Clientes/Acme > Produto/Acme", host.Calls);
        Assert.Equal("Já existe uma pasta com esse nome aqui", vm.Error);
        Assert.Equal("Clientes/Acme", Stored(Path.Combine(root, "recording_20260903_090000")));
        Assert.Null(vm.MoveNotice);
        window.Close();
    });

    [Fact]
    public Task An_undo_that_could_not_write_the_list_is_said_and_can_be_tried_again() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        await vm.DeleteFolderAsync(FolderPath.Parse("Produto")!);
        host.UndoAnswers.Enqueue(new FolderUndo(0, ListNotUpdated: true));

        await vm.UndoMoveCommand.ExecuteAsync(null);
        Run();

        Assert.Contains("lista de pastas", vm.Error);
        Assert.True(In<Button>(window, "RetryButton").IsVisible);
        Assert.False(vm.CanUndoMove);

        await vm.RetryCommand.ExecuteAsync(null);
        Run();

        Assert.Equal(2, host.Calls.Count(c => c == "undo-folder"));
        Assert.Null(vm.Error);
        Assert.Contains("Produto", Folders(vm));
        window.Close();
    });

    [Fact]
    public Task A_new_subfolder_is_made_inside_the_folder_it_was_asked_from() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var button = RowButton(window, Folder(vm, "Produto"));
        button.RaiseEvent(new ContextRequestedEventArgs());
        Run();
        button.ContextMenu!.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Run();

        var dialog = Assert.IsType<NewFolderWindow>(Assert.Single(window.OwnedWindows));
        Assert.Contains("“Produto”", Said(dialog));
        In<TextBox>(dialog, "NewFolderName").Text = "Roadmap";
        Run();
        Enter(dialog);

        Assert.Contains("create Produto/Roadmap", host.Calls);
        Assert.Contains("Produto/Roadmap", Folders(vm));
        window.Close();
    });

    [Fact]
    public Task A_partial_change_stays_said_and_trying_again_asks_the_same() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.NoticeTime = TimeSpan.Zero;
        host.TreeAnswers.Enqueue(new FolderTreeChange(FolderOutcome.Done,
            [new FolderTreeMove(Path.Combine(root, "recording_20260903_090000"), "Clientes/Acme", "Clientes/Beta")], ["Clientes/Beta"], [], Failed: 1));

        var box = BeginRename(window, vm, "Clientes");
        box.Text = "Gente";
        Press(window, Key.Enter, PhysicalKey.Enter);

        Assert.Contains("1 gravação continua em “Clientes”", vm.Error);
        Assert.Contains("só em parte", vm.MoveNotice); // not dismissed by itself
        Assert.True(In<Button>(window, "RetryButton").IsVisible);

        await vm.RetryCommand.ExecuteAsync(null);
        Run();

        Assert.Equal(2, host.Calls.Count(c => c == "relocate Clientes > Gente"));
        window.Close();
    });

    [Fact]
    public Task An_unreadable_recording_is_named_and_nothing_is_said_done() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        host.TreeAnswers.Enqueue(new FolderTreeChange(FolderOutcome.Unreadable, [], [], [],
            Unreadable: [Path.Combine(root, "recording_20260903_090000")]));

        await vm.DeleteFolderAsync(FolderPath.Parse("Clientes")!);

        Assert.StartsWith("Nada foi alterado", vm.Error);
        Assert.Contains("Acme", vm.Error);
        Assert.Null(vm.MoveNotice);
        window.Close();
    });

    [Theory]
    [InlineData("pt-BR", "Recortar", "Copiar", "Colar")]
    [InlineData("en", "Cut", "Copy", "Paste")]
    public Task The_text_boxes_menu_is_in_the_apps_language(string language, string cut, string copy, string paste) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(language == "en" ? "pt-BR" : "en");
        Tr.Instance.Use(language); // changed while the app is open
        Run();
        var box = BeginRename(window, vm, "Clientes");

        box.ContextFlyout!.ShowAt(box);
        Run();

        var items = ((MenuFlyout)box.ContextFlyout).Items.OfType<MenuItem>().Select(i => i.Header);
        Assert.Equal([cut, copy, paste], items);
        Assert.True(Folder(vm, "Clientes").IsEditing); // its own menu is not leaving the box
        box.ContextFlyout.Hide();
        Tr.Instance.Use("pt-BR");
        window.Close();
    });
}
