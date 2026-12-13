using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// Ctrl+K: titles, what was said, notes and tags, grouped by meeting.
public class GlobalSearchTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-gsearch-app-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    RecordingFolder Make(int day, string? name, string? folder = null, string[]? lines = null, string? notes = null, string[]? tags = null)
    {
        var started = new DateTime(2026, 9, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(started))).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(42), 42 * 60, new Dictionary<string, string>());
        meta.Name = name;
        meta.Tags = tags ?? [];
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        var t = Transcript.Create("pt", 100);
        var said = lines ?? ["bom dia"];
        for (var i = 0; i < said.Length; i++) t.Add(i * 10, i * 10 + 5, said[i], "SPEAKER_00");
        rec.SaveTranscript(t);
        if (notes is not null) File.WriteAllText(rec.PathOf(RecordingFolder.NotesFile), notes);
        return rec;
    }

    void Library()
    {
        Make(1, "Contrato anual", "Clientes/Acme", ["vamos revisar o CONTRATO hoje"]);
        Make(2, "Semanal", "Clientes", ["nada", "o contrato venceu"]);
        Make(3, "Retro", notes: "Ações\n- assinar o contráto\n", lines: ["tudo certo"]);
        Make(4, "Plano", "Produto", tags: ["Contratos"]);
        Make(5, "Outra");
    }

    static void Run()
    {
        for (var i = 0; i < 4; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(string language = "pt-BR", double width = 1240, double height = 800)
    {
        Tr.Instance.Use(language);
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), null);
        await vm.LoadAsync();
        vm.TypingDelay = TimeSpan.FromMilliseconds(1);
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        Run();
        return (window, vm, host);
    }

    static async Task SearchAsync(MainViewModel vm, string text)
    {
        vm.SearchText = text;
        await vm.SearchCommand.ExecuteAsync(null);
        Run();
    }

    static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 300 && !ready(); i++)
        {
            await Task.Delay(10);
            Run();
        }
        Assert.True(ready());
    }

    static string Plain(IEnumerable<Core.Search.TextPart> parts) => string.Concat(parts.Select(p => p.Hit ? "[" + p.Text + "]" : p.Text));
    static IEnumerable<string> Titles(MainViewModel vm) => vm.SearchResults.Select(g => g.RecordingTitle);

    [Fact]
    public Task Finds_titles_speech_notes_and_tags_grouped_by_meeting_titles_first() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        await SearchAsync(vm, "contrato");

        Assert.Equal(["Contrato anual", "Plano", "Retro", "Semanal"], Titles(vm));
        var first = vm.SearchResults[0];
        Assert.Equal("[Contrato] anual", Plain(first.TitleParts));
        Assert.Equal("Clientes › Acme · 01/09 · 42 min", first.Meta);
        Assert.Equal("vamos revisar o [CONTRATO] hoje", Plain(Assert.Single(first.Hits).Parts));
        Assert.Equal(("Tag", "#[Contrato]s"), (vm.SearchResults[1].Hits[0].Where, Plain(vm.SearchResults[1].Hits[0].Parts)));
        Assert.Equal(("Nota", "- assinar o [contráto]"), (vm.SearchResults[2].Hits[0].Where, Plain(vm.SearchResults[2].Hits[0].Parts)));
        Assert.Equal("00:10", vm.SearchResults[3].Hits[0].Where);
        Assert.Equal("4 reuniões encontradas", vm.SearchStatus);
        window.Close();
    });

    [Fact]
    public Task In_english() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync("en");
        await SearchAsync(vm, "contrato");
        Assert.Equal("4 meetings found", vm.SearchStatus);
        Assert.Equal("Note", vm.SearchResults[2].Hits[0].Where);
        await SearchAsync(vm, "zzz");
        Assert.True(vm.NothingFound);
        Assert.Equal("Nothing found for “zzz”", vm.NothingFoundTitle);
        window.Close();
        Tr.Instance.Use("pt-BR");
    });

    [Fact]
    public Task A_speech_hit_opens_the_recording_at_the_sentence_and_a_note_hit_at_the_notes() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(width: 960, height: 600);
        await SearchAsync(vm, "contrato");
        var buttons = () => window.GetVisualDescendants().OfType<Button>().Where(b => b.DataContext is SearchResult && b.IsEffectivelyVisible).ToList();

        void Open(string meeting)
        {
            var hit = vm.SearchResults.Single(g => g.RecordingTitle == meeting).Hits[0];
            buttons().Single(b => ReferenceEquals(b.DataContext, hit)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Run();
        }

        Open("Retro");
        Assert.Equal("Retro", vm.SelectedItem!.Title);
        Assert.True(vm.Selected!.ShowNotes);

        Open("Semanal");
        Assert.Equal("Semanal", vm.SelectedItem!.Title);
        Assert.True(vm.Selected!.ShowConversation);
        Assert.True(vm.Selected.Segments[1].IsFound);
        Assert.True(vm.ShowingResults);
        Assert.Equal("contrato", vm.SearchText);
        window.Close();
    });

    [Fact]
    public Task A_result_opens_a_recording_the_tag_filter_hides() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        vm.ActiveTag = "Contratos";
        await SearchAsync(vm, "venceu");
        vm.Open(vm.SearchResults[0].Hits[0]);
        Assert.Equal("Semanal", vm.SelectedItem?.Title);
        Assert.Null(vm.ActiveTag);
        window.Close();
    });

    [Fact]
    public Task Only_in_the_current_folder_takes_its_subfolders_and_is_not_offered_without_one() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        vm.SelectedItem = vm.Recordings.Single(r => r.Title == "Outra");
        await SearchAsync(vm, "contrato");
        Assert.False(vm.HasScope);
        vm.ClearSearchCommand.Execute(null);

        vm.SelectedItem = vm.Recordings.Single(r => r.Title == "Semanal");
        await SearchAsync(vm, "contrato");
        Assert.True(vm.HasScope);
        Assert.Equal("Só em Clientes", vm.ScopeText);
        vm.ScopeOnly = true;
        Assert.Equal(["Contrato anual", "Semanal"], Titles(vm));
        Assert.Equal("2 reuniões encontradas", vm.SearchStatus);
        // opening one elsewhere in the folder keeps the folder that was asked
        vm.Open(vm.SearchResults[0].Hits[0]);
        await SearchAsync(vm, "contrato");
        Assert.Equal("Só em Clientes", vm.ScopeText);
        Assert.Equal(["Contrato anual", "Semanal"], Titles(vm));
        vm.ScopeOnly = false;
        Assert.Equal(4, vm.SearchResults.Count);
        window.Close();
    });

    [Fact]
    public Task Held_and_corrupt_files_leave_the_others_and_what_was_not_read_is_said() => Ui(async () =>
    {
        Library();
        var held = Make(6, "Presa", lines: ["o contrato preso"], notes: "contrato");
        var corrupt = Make(7, "Quebrada");
        File.WriteAllText(corrupt.PathOf(RecordingFolder.TranscriptFile), "{ quebrado");
        var (window, vm, _) = await OpenAsync();
        using var notes = new FileStream(held.PathOf(RecordingFolder.NotesFile), FileMode.Open, FileAccess.Read, FileShare.None);
        using var said = new FileStream(held.PathOf(RecordingFolder.TranscriptFile), FileMode.Open, FileAccess.Read, FileShare.None);

        await SearchAsync(vm, "contrato");

        Assert.Equal(["Contrato anual", "Plano", "Retro", "Semanal"], Titles(vm));
        Assert.Equal("2 gravações não puderam ser lidas e ficaram de fora, em parte ou no todo.", vm.SearchNotice);
        window.Close();
    });

    [Fact]
    public Task Typing_searches_and_an_older_answer_does_not_take_the_newer_ones_place() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        var slow = new TaskCompletionSource();
        host.SearchGate = q => q == "venceu" ? slow.Task : Task.CompletedTask;

        vm.SearchText = "venceu";
        await Until(() => host.Searches.Contains("venceu"));
        vm.SearchText = "revisar ";
        await Until(() => Titles(vm).SequenceEqual(["Contrato anual"]));
        slow.SetResult();
        await Task.Delay(100);
        Run();

        Assert.Equal(["Contrato anual"], Titles(vm));
        Assert.False(vm.Searching);
        Assert.Equal("revisar ", vm.SearchText); // as typed
        vm.SearchText = "";
        Assert.False(vm.ShowingResults);
        window.Close();
    });

    [Fact]
    public Task Smart_search_waits_for_Enter_and_keeps_literal_matches() => Ui(async () =>
    {
        Library();
        var (window, vm, host) = await OpenAsync();
        vm.SemanticSearch = true;
        vm.SearchText = "contrato";
        await Task.Delay(100);
        Run();
        Assert.Empty(host.Searches);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal(["contrato"], host.Searches);
        Assert.Equal("Contrato anual", vm.SearchResults[0].RecordingTitle);
        Assert.Contains("Plano", Titles(vm));
        window.Close();
    });

    [Fact]
    public Task Ctrl_K_goes_to_the_box_and_the_arrow_down_to_the_results() => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync();
        window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, "k");
        Run();
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchBox");
        Assert.True(box.IsFocused);
        await SearchAsync(vm, "contrato");
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Run();
        Assert.IsType<SearchGroup>(Assert.IsType<Button>(window.FocusManager!.GetFocusedElement()).DataContext);
        window.Close();
    });

    [Theory]
    [InlineData("pt-BR", 1240, 800)]
    [InlineData("pt-BR", 960, 600)]
    [InlineData("en", 1240, 800)]
    [InlineData("en", 960, 600)]
    public Task The_box_shows_its_whole_placeholder(string language, int width, int height) => Ui(async () =>
    {
        Library();
        var (window, vm, _) = await OpenAsync(language, width, height);
        var placeholder = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchBox")
            .GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");
        Assert.Single(placeholder.TextLayout.TextLines);
        // what the box leaves between its paddings: more than that is cut
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchBox");
        var free = box.Bounds.Width - box.Padding.Left - box.Padding.Right - box.BorderThickness.Left - box.BorderThickness.Right;
        var needed = new Avalonia.Media.FormattedText(placeholder.Text!, Tr.Culture, Avalonia.Media.FlowDirection.LeftToRight,
            new Avalonia.Media.Typeface(placeholder.FontFamily), placeholder.FontSize, null).Width;
        Assert.True(needed <= free, $"{placeholder.Text}: {needed} in {free}");

        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is { Length: > 0 } dir)
        {
            async Task Shot(string name)
            {
                for (var i = 0; i < 20; i++) // the transitions of the theme and of the rows
                {
                    Run();
                    await Task.Delay(20);
                }
#pragma warning disable CS0618 // as the other screenshots
                window.CaptureRenderedFrame()!.Save(Path.Combine(dir, $"search-{name}-{language}-{width}x{height}.png"));
#pragma warning restore CS0618
            }
            vm.SelectedItem = vm.Recordings.Single(r => r.Title == "Semanal");
            foreach (var theme in new[] { ThemeChoice.Dracula, ThemeChoice.Hero })
            {
                Themes.Apply(theme);
                var name = theme == ThemeChoice.Dracula ? "dark" : "light";
                vm.ClearSearchCommand.Execute(null);
                await Shot("idle-" + name);
                await SearchAsync(vm, "contrato");
                vm.Open(vm.SearchResults.Single(g => g.RecordingTitle == "Semanal").Hits[0]);
                vm.Selected!.Reveal(vm.Selected.Segments[1]);
                await Shot("results-" + name);
                await SearchAsync(vm, "zzz");
                await Shot("none-" + name);
            }
            Themes.Apply(ThemeChoice.Dracula);
        }
        window.Close();
        Tr.Instance.Use("pt-BR");
    });
}
