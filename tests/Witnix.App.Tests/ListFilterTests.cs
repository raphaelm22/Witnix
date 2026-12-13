using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The magnifier of the sidebar: narrows the list by title or folder, people and tags.
public class ListFilterTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-filter-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    string Make(int day, string title, string? folder = null, string[]? people = null, params string[] tags)
    {
        var started = new DateTime(2026, 9, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        meta.Tags = [.. tags];
        rec.WriteMetadata(meta);
        if (people is not null) rec.WriteSpeakerNames(people.Select((p, i) => (p, i)).ToDictionary(x => $"SPEAKER_{x.i:00}", x => x.p));
        return rec.Directory;
    }

    /// Newest first: Solta, Contrato, Planejamento, Antiga. Folders: Clientes/Acme and Vazia.
    void Library()
    {
        Make(4, "Solta", people: ["Ana"]);
        Make(3, "Contrato", "Clientes/Acme", ["Ana", "Lívia"], "cliente");
        Make(2, "Planejamento", null, ["Bruno"], "interno");
        Make(1, "Antiga", "Clientes");
        File.WriteAllText(Path.Combine(root, FolderList.FileName), """{"folders":["Vazia"]}""");
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(bool folders = false, int width = 1240, int height = 800, double? sidebar = null)
    {
        Tr.Instance.Use("pt-BR");
        var host = new FakeHost(root);
        host.Settings.Ui.FoldersView = folders;
        if (sidebar is { } w) host.Settings.Ui.SidebarWidth = w;
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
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

    static T Named<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    static bool InSight(Visual root, string name) =>
        root.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    static string[] Listed(MainViewModel vm) => vm.Entries.OfType<RecordingItem>().Select(r => r.Title).ToArray();
    static string[] Rows(IEnumerable<ListEntry> rows) => rows.Select(e => e switch
    {
        FolderRow f => $"{new string('.', f.Depth)}{f.Name} ({f.Count})",
        RecordingItem r => r.Title,
        _ => "-",
    }).ToArray();

    static string[] Chips(MainViewModel vm) => vm.FilterChips.Select(c => c.Label).ToArray();
    static PersonFilter Person(MainViewModel vm, string name) => vm.PeopleShown.Single(p => p.Name == name);
    static TagFilter Tag(MainViewModel vm, string name) => vm.TagFilters.Single(t => t.Name == name);

    static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Run();
    }

    static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Run();
    }

    [Fact]
    public Task Text_people_and_tags_narrow_the_list_each_shown_as_a_chip() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Assert.Equal(["Ana (2)", "Bruno (1)", "Lívia (1)"], vm.PeopleShown.Select(p => $"{p.Name} ({p.Count})"));
        Assert.False(vm.Filtering);
        Assert.Equal("Todas as gravações", vm.ListTitle);

        Person(vm, "Lívia").IsChecked = true;
        Person(vm, "Bruno").IsChecked = true; // any of them
        Run();
        Assert.Equal(["Contrato", "Planejamento"], Listed(vm));
        Assert.Equal("2 de 4 gravações", vm.ListTitle);
        Assert.Equal(["Bruno", "Lívia"], Chips(vm));
        Assert.Equal(2, vm.FilterCount);

        Tag(vm, "cliente").PickCommand.Execute(null); // and every group
        Run();
        Assert.Equal(["Contrato"], Listed(vm));
        Tag(vm, "interno").PickCommand.Execute(null);
        Run();
        Assert.Equal(["Contrato", "Planejamento"], Listed(vm));
        Assert.Equal(["Bruno", "Lívia", "#cliente", "#interno"], Chips(vm));

        vm.FilterText = "acme"; // a folder's name
        Run();
        Assert.Equal(["Contrato"], Listed(vm));
        Assert.Equal("“acme”", Chips(vm)[0]);

        vm.FilterChips[0].RemoveCommand.Execute(null);
        Run();
        Assert.Equal("", vm.FilterText);
        vm.FilterChips.Single(c => c.Label == "Bruno").RemoveCommand.Execute(null);
        Run();
        Assert.False(Person(vm, "Bruno").IsChecked);
        Assert.Equal(["Contrato"], Listed(vm));

        Assert.True(InSight(window, "ClearFilterButton"));
        Click(window, Named<Button>(window, "ClearFilterButton"));
        Assert.False(vm.Filtering);
        Assert.Empty(vm.FilterChips);
        Assert.Equal(4, Listed(vm).Length);
        Assert.All(vm.TagFilters, t => Assert.False(t.IsActive));
        Assert.All(vm.PeopleShown, p => Assert.False(p.IsChecked));
        window.Close();
    });

    [Fact]
    public Task The_people_are_searched_without_accents_and_kept_checked() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Person(vm, "Ana").IsChecked = true;

        vm.PersonQuery = "livi";
        Assert.Equal(["Lívia"], vm.PeopleShown.Select(p => p.Name));
        Assert.Null(vm.PeopleHint);
        vm.PersonQuery = "zz";
        Assert.Empty(vm.PeopleShown);
        Assert.Equal("Ninguém com esse nome.", vm.PeopleHint);
        vm.PersonQuery = "";
        Assert.True(Person(vm, "Ana").IsChecked);
        window.Close();
    });

    [Fact]
    public Task With_nobody_named_the_panel_says_so() => Ui(async () =>
    {
        Make(1, "Só");
        var (window, vm, _) = await OpenAsync();
        Assert.Equal("Nenhum participante com nome.", vm.PeopleHint);
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Nothing_found_says_so_and_offers_to_clear(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        vm.FilterText = "nada disso";
        Run();
        Assert.True(vm.NoMatches);
        Assert.True(InSight(window, "NoMatchesPanel"));
        Assert.Equal("0 de 4 gravações", vm.ListTitle);

        Click(window, Named<Button>(window, "NoMatchesClear"));
        Assert.False(vm.NoMatches);
        Assert.False(InSight(window, "NoMatchesPanel"));
        Assert.True(InSight(window, folders ? "LooseList" : "RecordingsList"));
        window.Close();
    });

    [Fact]
    public Task The_folders_view_shows_only_folders_with_results_open_and_gets_back_as_it_was() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders: true);
        var before = Rows(vm.TreeRows);
        Assert.Equal(["Clientes (2)", "Vazia (0)"], before);

        vm.FilterText = "contrato";
        Run();
        Assert.Equal(["Clientes (1)", ".Acme (1)", "Contrato"], Rows(vm.TreeRows));
        Assert.Empty(vm.LooseRows);
        Assert.False(vm.NoMatches);

        // a folder can be closed while filtering, and a new criterion opens it again
        vm.ToggleFolderCommand.Execute(vm.TreeRows.OfType<FolderRow>().First());
        Run();
        Assert.Equal(["Clientes (1)"], Rows(vm.TreeRows));
        vm.FilterText = "contra";
        Run();
        Assert.Equal(3, vm.TreeRows.Count);

        vm.FilterText = "vazia"; // a folder's name is a result by itself
        Run();
        Assert.Equal(["Vazia (0)", "-"], Rows(vm.TreeRows));
        Assert.False(vm.NoMatches);

        vm.ClearListFilterCommand.Execute(null);
        Run();
        Assert.Equal(before, Rows(vm.TreeRows));
        window.Close();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task What_the_filter_hides_leaves_the_selection_and_the_open_recording_stays(bool folders) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders);
        var solta = vm.Recordings.Single(r => r.Title == "Solta");
        var plan = vm.Recordings.Single(r => r.Title == "Planejamento");
        vm.SelectedItem = solta;
        vm.ToggleChecked(solta);
        vm.ToggleChecked(plan);
        Run();
        var open = vm.Selected;

        vm.FilterText = "planej";
        Run();
        Assert.Equal([plan], vm.Marked);
        Assert.Same(solta, vm.SelectedItem);
        Assert.Same(open, vm.Selected);

        vm.FilterText = "zzz";
        Run();
        Assert.Empty(vm.Marked);
        Assert.False(vm.BatchActive);
        Assert.Same(open, vm.Selected);
        Assert.DoesNotContain(window.SelectedRecordings(), r => r != solta); // only the open one, by its page

        vm.ClearListFilterCommand.Execute(null);
        Run();
        Assert.Equal([solta], vm.Marked);
        window.Close();
    });

    [Fact]
    public Task The_magnifier_and_the_shortcut_open_the_panel_and_escape_closes_it() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Assert.False(InSight(window, "FilterPanel"));

        Click(window, Named<Button>(window, "FilterButton"));
        Assert.True(InSight(window, "FilterPanel"));
        Assert.Same(Named<TextBox>(window, "FilterTextBox"), window.FocusManager!.GetFocusedElement());
        window.KeyTextInput("contr");
        Run();
        Assert.Equal(["Contrato"], Listed(vm));
        var badge = Named<Border>(window, "FilterBadge");
        Assert.True(badge.IsEffectivelyVisible);
        Assert.True(badge.Bounds.Width < 20 && badge.Bounds.Height < 20, badge.Bounds.ToString()); // it leaves the magnifier in sight

        Press(window, PhysicalKey.Escape);
        Assert.False(InSight(window, "FilterPanel"));
        Assert.Equal(["Contrato"], Listed(vm)); // closing keeps the filter

        Press(window, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(InSight(window, "FilterPanel"));
        Assert.False(vm.Selected!.FindVisible); // Ctrl+F is the conversation's
        window.Close();
    });

    [Fact]
    public Task The_global_search_is_left_alone_and_the_filter_is_not_saved() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.FilterText = "contrato";
        vm.SearchText = "plane";
        await vm.SearchCommand.ExecuteAsync(null);
        Run();
        Assert.Equal(["Planejamento"], vm.SearchResults.Select(g => g.RecordingTitle)); // all the meetings
        Assert.False(InSight(window, "FilterChips"));

        Press(window, PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.False(vm.ShowingResults); // the list is back, filtered
        Assert.True(InSight(window, "FilterChips"));
        Press(window, PhysicalKey.Escape);

        // opening a result the filter hides clears it
        vm.SearchText = "plane";
        await vm.SearchCommand.ExecuteAsync(null);
        Run();
        vm.Open(vm.SearchResults[0]);
        Run();
        Assert.False(vm.Filtering);
        window.Close();

        vm.FilterText = "contrato";
        var again = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await again.LoadAsync();
        Assert.False(again.Filtering);
    });

    [Fact]
    public Task A_renamed_speaker_or_title_moves_in_and_out_of_the_results() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        Person(vm, "Bruno").IsChecked = true;
        Run();
        Assert.Equal(["Planejamento"], Listed(vm));

        var solta = vm.Recordings.Single(r => r.Title == "Solta");
        new RecordingFolder(solta.Directory).WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Bruno" });
        host.RaiseChanged(solta.Directory);
        Run();
        Assert.Equal(["Solta", "Planejamento"], Listed(vm));
        Assert.Equal(2, Person(vm, "Bruno").Count);
        Assert.True(Person(vm, "Bruno").IsChecked);
        window.Close();
    });

    [Fact]
    public Task The_last_chosen_person_renamed_away_leaves_the_whole_list() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        Person(vm, "Bruno").IsChecked = true;
        Run();
        var plan = vm.Recordings.Single(r => r.Title == "Planejamento");
        new RecordingFolder(plan.Directory).WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Beto" });
        host.RaiseChanged(plan.Directory);
        Run();
        Assert.False(vm.Filtering);
        Assert.Empty(vm.FilterChips);
        Assert.Equal(4, Listed(vm).Length);
        window.Close();
    });

    [Fact]
    public Task A_tag_under_the_list_with_nothing_to_show_keeps_the_open_recording() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        var item = vm.SelectedItem;
        var open = vm.Selected;
        vm.FilterText = "nada disso";
        Run();

        Tag(vm, "cliente").ToggleCommand.Execute(null);
        Run();

        Assert.True(vm.NoMatches);
        Assert.Same(item, vm.SelectedItem);
        Assert.Same(open, vm.Selected);
        window.Close();
    });

    [Fact]
    public Task A_filtered_tree_counts_the_folders_it_shows_and_says_when_it_has_none() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(folders: true);
        Assert.Equal("3", vm.FolderCount);

        vm.FilterText = "contrato"; // Clientes and Acme
        Run();
        Assert.Equal("2", vm.FolderCount);
        Assert.Equal("2 pastas", vm.FolderCountTip);
        Assert.Null(vm.TreeHint);

        vm.FilterText = "solta"; // only one in no folder
        Run();
        Assert.Equal("0", vm.FolderCount);
        Assert.Empty(vm.TreeRows);
        Assert.Equal("Nenhuma pasta com resultado.", vm.TreeHint);
        Assert.True(Named<TextBlock>(window, "TreeHintText").IsEffectivelyVisible);

        vm.ClearListFilterCommand.Execute(null);
        Run();
        Assert.Equal("3", vm.FolderCount);
        Assert.Null(vm.TreeHint);
        Assert.False(InSight(window, "TreeHintText"));
        window.Close();
    });

    [Theory]
    [InlineData(220, "pt-BR")]
    [InlineData(280, "pt-BR")]
    [InlineData(320, "en")]
    public Task The_magnifier_fits_beside_the_views(double width, string language) => Ui(async () =>
    {
        Library();
        var (window, _, _) = await OpenAsync(sidebar: width, width: 1400);
        Tr.Instance.Use(language);
        Run();
        foreach (var name in (string[])["TimelineTab", "FoldersTab"])
        {
            var tab = Named<Button>(window, name);
            var label = tab.GetVisualDescendants().OfType<TextBlock>().Single();
            var needed = new TextBlock { Text = label.Text, FontSize = label.FontSize, FontWeight = label.FontWeight, FontFamily = label.FontFamily };
            needed.Measure(Size.Infinity);
            var from = label.TranslatePoint(default, tab)!.Value.X;
            Assert.True(from >= -0.5 && from + needed.DesiredSize.Width <= tab.Bounds.Width + 0.5,
                $"{label.Text}: from {from}, {needed.DesiredSize.Width} wide in {tab.Bounds.Width}");
        }
        Assert.True(Named<Button>(window, "FilterButton").Bounds.Width >= 28);
        Tr.Instance.Use("pt-BR");
        window.Close();
    });

    /// Many named people, for the list to have to give way.
    void Crowd(int people)
    {
        for (var i = 0; i < people; i++) Make(5 + i, "Reunião " + i, people: ["Pessoa " + i.ToString("00")]);
    }

    static double Bottom(Window window, Control control) => control.TranslatePoint(new Point(0, control.Bounds.Height), window)!.Value.Y;

    [Fact]
    public Task The_panel_has_a_heading_and_a_footer_that_counts_clears_and_closes() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        Click(window, Named<Button>(window, "FilterButton"));
        var panel = Named<ListFilterPanel>(window, "FilterPanel");
        Assert.True(panel.Bounds.Width >= 330, panel.Bounds.Width.ToString());
        string[] said = [.. panel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];
        foreach (var expected in (string[])["Filtrar lista", "Ctrl+Shift+F", "Participantes", "Tags", "4 gravações"]) Assert.Contains(expected, said);
        Assert.False(InSight(panel, "PeopleChosenText"));

        Person(vm, "Ana").IsChecked = true;
        Run();
        Assert.Equal("2 de 4 gravações", Named<TextBlock>(panel, "MatchText").Text);
        Assert.Equal("1 escolhido", Named<TextBlock>(panel, "PeopleChosenText").Text);

        Click(window, Named<Button>(panel, "PanelClear"));
        Assert.False(vm.Filtering);
        Assert.True(InSight(window, "FilterPanel"));
        Assert.Equal("4 gravações", Named<TextBlock>(panel, "MatchText").Text);

        Click(window, Named<Button>(panel, "PanelDone"));
        Assert.False(InSight(window, "FilterPanel"));
        Click(window, Named<Button>(window, "FilterButton"));
        Click(window, Named<Button>(window, "PanelClose"));
        Assert.False(InSight(window, "FilterPanel"));
        window.Close();
    });

    [Fact]
    public Task A_person_has_their_initials_in_the_color_the_rows_give_them() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        var livia = vm.Recordings.Single(r => r.Title == "Contrato").Voices.Single(v => v.Name == "Lívia");

        Assert.Equal("LÍ", Person(vm, "Lívia").Initials); // as the recording's page writes them
        Assert.Equal(livia.Color, Person(vm, "Lívia").Color);

        Click(window, Named<Button>(window, "FilterButton"));
        var row = Named<ListFilterPanel>(window, "FilterPanel").GetVisualDescendants().OfType<CheckBox>()
            .Single(c => c.DataContext == Person(vm, "Lívia"));
        var avatar = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("avatar"));
        Assert.Same(Themes.SpeakerAvatarBrush(livia.Color), avatar.Background);
        Assert.True(row.Bounds.Height <= 30, row.Bounds.Height.ToString());

        // the keyboard checks, as with any box
        row.Focus(NavigationMethod.Tab);
        Press(window, PhysicalKey.Space);
        Assert.Equal(["Contrato"], Listed(vm));
        window.Close();
    });

    [Theory]
    [InlineData(960, 600)]
    [InlineData(1240, 800)]
    public Task The_panel_fits_the_window_and_the_people_give_way(int width, int height) => Ui(async () =>
    {
        Library();
        Crowd(20);
        var (window, _, _) = await OpenAsync(width: width, height: height);
        Click(window, Named<Button>(window, "FilterButton"));
        var panel = Named<ListFilterPanel>(window, "FilterPanel");

        Assert.True(Bottom(window, panel) <= height, $"{Bottom(window, panel)} of {height}");
        Assert.True(Bottom(window, Named<Button>(panel, "PanelDone")) <= height);
        var people = Named<ScrollViewer>(panel, "PeopleScroll");
        Assert.True(people.Extent.Height > people.Viewport.Height);
        Assert.True(people.Bounds.Height >= 56, people.Bounds.Height.ToString()); // two of them at least
        window.Close();
    });
}

/// The magnifier's captures, in both themes: they change the app's theme, so they run alone.
[Collection(nameof(ScreenshotCollection))]
public sealed class ListFilterShots : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-filter-shots-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    void Make(int day, string title, string? folder, string[] people, params string[] tags)
    {
        var started = new DateTime(2026, 9, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(30), 1800, new Dictionary<string, string>());
        meta.Name = title;
        if (folder is not null) meta.Node["folder"] = folder;
        meta.Tags = [.. tags];
        rec.WriteMetadata(meta);
        rec.WriteSpeakerNames(people.Select((p, i) => (p, i)).ToDictionary(x => $"SPEAKER_{x.i:00}", x => x.p));
    }

    static void Run()
    {
        for (var i = 0; i < 4; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Theory]
    [InlineData(ThemeChoice.Dracula, 1240, 800)]
    [InlineData(ThemeChoice.Hero, 1240, 800)]
    [InlineData(ThemeChoice.Dracula, 960, 600)]
    [InlineData(ThemeChoice.Hero, 960, 600)]
    public Task Screens_of_the_filter(ThemeChoice theme, int width, int height) => UiSession.Instance.Dispatch(async () =>
    {
        Make(9, "Daily do time", "Produto", ["Rafael Martins", "Lívia Sampaio", "Bruno Costa"], "daily", "produto");
        Make(8, "Contrato anual", "Clientes/Acme", ["Ana Ribeiro", "Lívia Sampaio"], "cliente");
        Make(7, "Planejamento", null, ["Carla Nunes", "Diego Alves", "Rafael Martins"], "planejamento", "produto");
        Make(6, "Entrevista", null, ["Eduarda Lima", "Felipe Rocha", "Gabriela Souza"], "contratação");
        Make(5, "Retrospectiva", "Produto", ["Henrique Dias", "Isabela Prado", "Lívia Sampaio"], "daily");
        Tr.Instance.Use("pt-BR");
        Themes.Apply(theme);
        try
        {
            var vm = new MainViewModel(new FakeHost(root), a => Dispatcher.UIThread.Post(a), new FakePlayer());
            await vm.LoadAsync();
            var window = new MainWindow(vm) { Width = width, Height = height };
            window.Show();
            Run();
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FilterButton");
            button.Flyout!.ShowAt(button);
            Run();
            void Save(string what)
            {
                Run();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is not { Length: > 0 } dir) return;
#pragma warning disable CS0618 // as the other screenshots
                frame.Save(Path.Combine(dir, $"panel-{(theme == ThemeChoice.Hero ? "light" : "dark")}-{width}x{height}-{what}.png"));
#pragma warning restore CS0618
            }
            Save("idle");
            vm.PeopleShown.Single(p => p.Name == "Lívia Sampaio").IsChecked = true;
            vm.TagFilters.Single(t => t.Name == "daily").PickCommand.Execute(null);
            Save("chosen");
            window.Close();
        }
        finally
        {
            Themes.Apply(ThemeChoice.Dracula);
        }
        return true;
    }, TestContext.Current.CancellationToken);
}
