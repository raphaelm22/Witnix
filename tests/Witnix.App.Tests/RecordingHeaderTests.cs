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

/// The compact header above the conversation: who spoke and for how long, and what is left of
/// it when the conversation is scrolled.
public class RecordingHeaderTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-header-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => UiSession.Instance.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    async Task<(MainWindow Window, MainViewModel Vm)> OpenAsync(int width = 1240, int height = 800, int people = 3, int turns = 12, string[]? tags = null, string title = "Retro")
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261023_100000")).FullName);
        var started = new DateTime(2026, 10, 23, 10, 0, 0);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(42), 42 * 60, new Dictionary<string, string>());
        meta.Name = title;
        meta.Tags = tags ?? ["Produto"];
        rec.WriteMetadata(meta);
        File.WriteAllBytes(rec.PathOf("combined_audio.wav"), Silence());
        var t = Transcript.Create("pt", 2000);
        for (var i = 0; i < turns; i++)
            t.Add(i * 10, i * 10 + 4, "Uma frase de teste.", $"SPEAKER_{i % people:00}");
        rec.SaveTranscript(t);

        Tr.Instance.Use("pt-BR");
        var vm = new MainViewModel(new FakeHost(root), a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        await SettleAsync();
        return (window, vm);
    }

    static byte[] Silence()
    {
        var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        w.Write("RIFF"u8);
        w.Write(36 + 3200);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(16000);
        w.Write(32000);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(3200);
        w.Write(new byte[3200]);
        return bytes.ToArray();
    }

    static async Task SettleAsync()
    {
        for (var i = 0; i < 15; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
    }

    static IEnumerable<T> All<T>(Window window) where T : Control => window.GetVisualDescendants().OfType<T>();
    static List<Button> Voices(Window w) => All<Button>(w).Where(b => b.Classes.Contains("voice")).ToList();
    static ScrollViewer Scroller(Window w) => All<ListBox>(w).Single(l => l.Name == "Transcript").GetVisualDescendants().OfType<ScrollViewer>().First();
    static Rect In(Window window, Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);

    [Theory]
    [InlineData(new double[0], new int[0])]
    [InlineData(new double[] { 12 }, new[] { 100 })]
    [InlineData(new double[] { 1, 1, 1 }, new[] { 34, 33, 33 })]
    [InlineData(new double[] { 2, 1, 1, 1, 1, 1, 1, 1, 1 }, new[] { 20, 10, 10, 10, 10, 10, 10, 10, 10 })]
    [InlineData(new double[] { 0, 0 }, new[] { 0, 0 })]
    public void Talk_percentages_add_up_to_a_hundred(double[] seconds, int[] expected) =>
        Assert.Equal(expected, RecordingViewModel.Percentages(seconds));

    [Fact]
    public Task Each_person_has_their_share_of_the_talk_and_a_click_filters_it() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(people: 9, turns: 27); // more people than colors
        var rec = vm.Selected!;
        Assert.True(rec.HasTalk);
        Assert.Equal(9, rec.Talk.Count);
        Assert.Equal(100, rec.Speakers.Sum(s => s.Percent));
        Assert.True(All<TalkBar>(window).Single().IsEffectivelyVisible);
        var voices = Voices(window);
        Assert.Equal(9, voices.Count);
        Assert.Contains(voices[0].GetVisualDescendants().OfType<TextBlock>(), t => t.Text == rec.Speakers[0].PercentText);

        voices[1].Command!.Execute(voices[1].CommandParameter);
        await SettleAsync();
        Assert.Same(rec.Speakers[1], rec.FilterSpeaker);
        Assert.Contains("on", voices[1].Classes);
        Assert.All(rec.Shown, s => Assert.Equal("SPEAKER_01", s.Speaker));
        voices[1].Command!.Execute(voices[1].CommandParameter);
        Assert.Null(rec.FilterSpeaker);

        // naming and "next turn" stay one click away, beside each person
        Assert.Equal(9, All<Button>(window).Count(b => b.Classes.Contains("voice-more") && b.Flyout is Flyout));
        window.Close();
    });

    [Fact]
    public Task The_recording_menu_has_report_a_problem_before_delete_and_the_notes_bar_has_none() => Ui(async () =>
    {
        var (window, _) = await OpenAsync();
        var menu = All<Button>(window).Select(b => b.Flyout).OfType<MenuFlyout>().Single(f => f.Items.OfType<MenuItem>().Any(i => i.Header as string == Tr.Get("recording.delete")));
        var headers = menu.Items.OfType<MenuItem>().Select(i => i.Header as string).ToList();
        var report = headers.IndexOf(Tr.Get("report.open"));
        Assert.True(report >= 0, "the menu has the report item");
        Assert.True(report < headers.IndexOf(Tr.Get("recording.delete")), "and it comes before delete");
        Assert.Null(window.FindControl<Button>("NotesReport"));
        window.Close();
    });

    [Fact]
    public Task A_recording_without_text_has_no_talk_bar() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(turns: 0);
        Assert.False(vm.Selected!.HasTalk);
        Assert.DoesNotContain(All<TalkBar>(window), b => b.IsEffectivelyVisible);

        File.Delete(vm.Selected.Folder.PathOf(RecordingFolder.TranscriptFile));
        vm.Selected.Reload();
        await SettleAsync();
        Assert.False(vm.Selected.HasTalk);
        Assert.DoesNotContain(All<TalkBar>(window), b => b.IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task The_conversation_starts_high_in_the_window() => Ui(async () =>
    {
        var (window, _) = await OpenAsync();
        var first = All<Border>(window).First(b => b.Classes.Contains("turn"));
        Assert.InRange(In(window, first).Top, 0, 800 * 0.375); // the words filter sits above the turns, not in the header
        window.Close();
    });

    [Theory]
    [InlineData(1240, 800)]
    [InlineData(960, 600)]
    public Task The_words_filter_sits_right_above_the_turns_and_is_as_wide(int width, int height) => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(width, height);
        var rec = vm.Selected!;
        var box = All<TextBox>(window).Single(t => t.Name == "FilterBox");
        Assert.Empty(box.GetVisualAncestors().OfType<RecordingHeaderView>());

        async Task CheckPlaceAsync()
        {
            await SettleAsync();
            var bar = In(window, box.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("panel")));
            var turn = In(window, All<Border>(window).First(b => b.Classes.Contains("turn")));
            Assert.InRange(bar.Height, 28, 32);
            Assert.InRange(turn.Top - bar.Bottom, 0, 8);
            Assert.InRange(bar.Left - turn.Left, -1, 1);
            Assert.InRange(bar.Right - turn.Right, -1, 1); // never over the notes
        }

        await CheckPlaceAsync();

        // one person: the chip is in the same bar, and takes no row of its own
        rec.Speakers[0].OnlyCommand.Execute(null);
        await CheckPlaceAsync();
        var chip = All<Button>(window).Single(b => b.Classes.Contains("tag") && b.IsEffectivelyVisible && b.Command == rec.FilterSpeaker!.OnlyCommand);
        Assert.Contains(box.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("panel")), chip.GetVisualAncestors());

        rec.Filter = "frase";
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = box });
        Assert.False(rec.HasFilter);
        window.Close();
    });

    [Fact]
    public Task Scrolling_folds_the_voices_and_the_top_brings_them_back() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(turns: 60);
        var player = All<Button>(window).Single(b => b.Classes.Contains("round"));
        Assert.True(Voices(window)[0].IsEffectivelyVisible);

        Scroller(window).Offset = new Vector(0, 30); // a nudge changes nothing
        await SettleAsync();
        Assert.False(vm.Selected!.Compact);

        Scroller(window).Offset = new Vector(0, 300);
        await SettleAsync();
        Assert.True(vm.Selected.Compact);
        Assert.False(Voices(window)[0].IsEffectivelyVisible);
        Assert.True(player.IsEffectivelyVisible);

        Scroller(window).Offset = new Vector(0, 20); // not yet at the top: no flicker
        await SettleAsync();
        Assert.True(vm.Selected.Compact);

        Scroller(window).Offset = default;
        await SettleAsync();
        Assert.False(vm.Selected.Compact);
        Assert.True(Voices(window)[0].IsEffectivelyVisible);
        window.Close();
    });

    [Theory] // the window at its smallest, the list at its default 320
    [InlineData("Engenharia,Diretoria")]
    [InlineData("Produto,Engenharia,Diretoria,Parceiros,Roadmap,Trimestre,Suporte,Design,Vendas,Marketing")]
    public Task A_small_window_with_a_long_title_and_tags_cuts_nothing(string tags) => Ui(async () =>
    {
        var (window, _) = await OpenAsync(960, 600, people: 9, turns: 27, tags: tags.Split(','),
            title: "Planejamento trimestral de produto, engenharia, design e suporte com a diretoria e os parceiros");
        var header = All<RecordingHeaderView>(window).Single();
        var area = In(window, header);
        foreach (var c in header.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox or AutoCompleteBox && c.IsEffectivelyVisible))
        {
            // what a capped list scrolls to is inside its viewport's width, not necessarily its height
            var r = In(window, c);
            Assert.True(r.Left >= area.Left - 8 && r.Right <= area.Right + 1, $"{c.GetType().Name} {r} outside {area}");
        }
        // the box to add a tag is never scrolled out of sight
        var add = header.GetVisualDescendants().OfType<AutoCompleteBox>().Single(c => c.Classes.Contains("newtag"));
        var box = In(window, add);
        foreach (var view in add.GetVisualAncestors().OfType<ScrollViewer>().Select(v => In(window, v)).Append(area))
            Assert.True(box.Top >= view.Top - 1 && box.Bottom <= view.Bottom + 1, $"tag box {box} cut by {view}");
        Assert.True(Scroller(window).Bounds.Height >= 150, $"conversation is {Scroller(window).Bounds.Height} tall");
        window.Close();
    });

    /// The sentence that starts at a time is inside the conversation's view.
    static bool InSight(Window w, RecordingViewModel rec, double start)
    {
        var segment = rec.Segments.Single(s => s.Start == start);
        var scroll = Scroller(w);
        if (All<TurnText>(w).FirstOrDefault(t => t.Turn == segment.Turn) is not { IsEffectivelyVisible: true } text || text.BoundsOf(segment) is not { } r) return false;
        var y = text.TranslatePoint(r.Position, scroll)!.Value.Y;
        return y >= 0 && y + r.Height <= scroll.Viewport.Height;
    }

    [Theory]
    [InlineData(3)] // a card for each sentence
    [InlineData(1)] // one person: turns longer than the view
    public Task The_conversation_follows_the_audio_until_the_user_scrolls(int people) => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(people: people, turns: 120);
        var rec = vm.Selected!;
        var player = (FakePlayer)typeof(PlayerViewModel).GetField("player", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(rec.Player)!;
        async Task HearAsync(double at)
        {
            player.Position = at;
            rec.Player.Tick();
            await SettleAsync();
        }

        rec.PlayNoteTimeCommand.Execute(800.0); // a time in the notes
        await SettleAsync();
        Assert.True(InSight(window, rec, 800));
        var before = Scroller(window).Offset.Y;
        await HearAsync(811);
        Assert.Equal(before, Scroller(window).Offset.Y); // in sight already: nothing moves
        for (var at = 820; at <= 1000; at += 60) await HearAsync(at + 1);
        await HearAsync(1001);
        Assert.True(InSight(window, rec, 1000));

        rec.Player.PlayFrom(607); // a silence: to what is said next
        await SettleAsync();
        Assert.True(InSight(window, rec, 610));

        var middle = Scroller(window).TranslatePoint(new Point(100, 100), window)!.Value;
        window.MouseWheel(middle, new Vector(0, 40));
        await SettleAsync();
        var there = Scroller(window).Offset.Y;
        await HearAsync(1101);
        Assert.Equal(there, Scroller(window).Offset.Y); // the user is reading elsewhere
        Assert.False(InSight(window, rec, 1100));

        rec.Player.PlayFrom(300);
        await SettleAsync();
        Assert.True(InSight(window, rec, 300)); // a jump follows again
        window.Close();
    });

    [Fact]
    public Task Back_from_the_notes_the_conversation_is_where_the_audio_is() => Ui(async () =>
    {
        var (window, vm) = await OpenAsync(turns: 120);
        var rec = vm.Selected!;
        rec.NotesExpanded = true;
        await SettleAsync();
        rec.PlayNoteTimeCommand.Execute(900.0);
        await SettleAsync();
        Assert.True(rec.NotesExpanded); // the notes stay

        rec.NotesExpanded = false;
        await SettleAsync();
        Assert.True(InSight(window, rec, 900));
        window.Close();
    });
}
