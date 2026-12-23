using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// Settings > Storage: what weighs, and deleting the audio or the whole meeting.
public sealed class StorageTests : IDisposable
{
    static readonly UiDispatcher Session = UiSession.Instance;
    readonly string root = Directory.CreateTempSubdirectory("tt-storage-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> body) => Session.Dispatch(async () =>
    {
        Tr.Instance.Use("pt-BR");
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    static StorageRecording Item(string name, int daysOld, long bytes, long audio, bool transcribed = true, bool speakers = true, bool busy = false) =>
        new(new RecordingUse(Path.Combine("lib", name), DateTime.Now.AddDays(-daysOld), bytes, audio, false, transcribed, speakers), name, busy);

    static FakeSettingsStore Store() => new()
    {
        Storage =
        [
            Item("old", 90, 3_000_000, 2_000_000),
            Item("big", 5, 9_000_000_000, 8_000_000_000),
            Item("raw", 60, 5_000_000, 4_000_000, transcribed: false, speakers: false),
            Item("working", 50, 7_000_000, 6_000_000, busy: true),
            Item("silent", 100, 1_000_000, 0),
        ],
    };

    static async Task<(StorageViewModel Vm, List<string> Asked)> LoadAsync(FakeSettingsStore store, Func<int, bool>? answer = null)
    {
        var asked = new List<string>();
        var vm = new StorageViewModel(store)
        {
            Confirm = (title, message, _) =>
            {
                asked.Add(title + "|" + message);
                return Task.FromResult(answer?.Invoke(asked.Count) ?? true);
            },
        };
        await vm.LoadAsync();
        return (vm, asked);
    }

    static string[] Titles(StorageViewModel vm) => vm.Rows.Select(r => r.Title).ToArray();
    static StorageRow Row(StorageViewModel vm, string title) => vm.Rows.Single(r => r.Title == title);

    [Fact]
    public Task It_shows_the_total_and_the_audio_sorted_by_size_or_age() => Ui(async () =>
    {
        var (vm, _) = await LoadAsync(Store());

        Assert.Contains(9.0.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " GB", vm.TotalText);
        Assert.Contains(8.0.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " GB", vm.TotalText);
        Assert.Equal(["big", "working", "raw", "old", "silent"], Titles(vm));
        vm.Sort = vm.Sorts[1];
        Assert.Equal(["silent", "old", "raw", "working", "big"], Titles(vm));
        Assert.True(Row(vm, "old").Recommended);
        Assert.False(Row(vm, "raw").Recommended);
        Assert.False(Row(vm, "big").Recommended);
        Assert.False(Row(vm, "working").Recommended);
        Assert.False(Row(vm, "working").CanSelect);
        Assert.Equal("3 MB", Row(vm, "old").SizeText);
    });

    [Fact]
    public Task Selecting_says_how_much_will_be_freed_and_keeps_the_choice_when_read_again() => Ui(async () =>
    {
        var (vm, _) = await LoadAsync(Store());
        Assert.False(vm.DeleteAudioCommand.CanExecute(null));
        Assert.False(vm.DeleteMeetingsCommand.CanExecute(null));

        vm.SelectRecommendedCommand.Execute(null);
        Assert.Equal(["old"], vm.Rows.Where(r => r.IsSelected).Select(r => r.Title));

        Row(vm, "raw").IsSelected = true;
        Row(vm, "working").IsSelected = true; // not selectable
        Assert.False(Row(vm, "working").IsSelected);
        Assert.Contains("6 MB", vm.SelectionText); // 2 + 4 of audio
        Assert.Contains("8 MB", vm.SelectionText); // 3 + 5 of everything
        Assert.True(vm.DeleteAudioCommand.CanExecute(null));

        await vm.LoadAsync();
        Assert.Equal(["old", "raw"], vm.Rows.Where(r => r.IsSelected).Select(r => r.Title).Order());

        foreach (var r in vm.Rows) r.IsSelected = false;
        Row(vm, "silent").IsSelected = true; // no audio: only the whole meeting
        Assert.False(vm.DeleteAudioCommand.CanExecute(null));
        Assert.True(vm.DeleteMeetingsCommand.CanExecute(null));
    });

    [Fact]
    public Task Deleting_the_audio_says_what_is_lost_and_warns_about_what_has_no_transcript() => Ui(async () =>
    {
        var store = Store();
        var (vm, asked) = await LoadAsync(store, _ => false);
        Row(vm, "old").IsSelected = true;
        Row(vm, "silent").IsSelected = true;

        await vm.DeleteAudioCommand.ExecuteAsync(null);
        var message = Assert.Single(asked);
        foreach (var lost in new[] { "ouvir", "transcrever", "continuar", "2 MB", OperatingSystem.IsMacOS() ? "Lixo" : "Lixeira", "esvazi" }) Assert.Contains(lost, message);
        Assert.DoesNotContain("sem transcrição", message);
        Assert.Empty(store.Calls); // said no

        Row(vm, "raw").IsSelected = true;
        await vm.DeleteAudioCommand.ExecuteAsync(null);
        Assert.Contains("sem transcrição", asked[^1]);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Each_action_deletes_what_it_says_and_reads_the_list_again(bool audioOnly) => Ui(async () =>
    {
        var store = Store();
        var (vm, asked) = await LoadAsync(store);
        Row(vm, "old").IsSelected = true;
        Row(vm, "silent").IsSelected = true;
        var reads = store.StorageReads;

        await (audioOnly ? vm.DeleteAudioCommand : vm.DeleteMeetingsCommand).ExecuteAsync(null);

        Assert.Equal([audioOnly ? "storage audio old" : "storage all old,silent"], store.Calls);
        Assert.Contains(audioOnly ? "2 MB" : "4 MB", Assert.Single(asked));
        Assert.Equal(reads + 2, store.StorageReads); // before deleting, and after
        Assert.False(vm.HasError);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Without_a_bin_it_asks_before_deleting_for_good_and_failures_are_shown(bool yes) => Ui(async () =>
    {
        var store = Store();
        store.Deletion = new([Path.Combine("lib", "old")], ["recording_raw: in use"]);
        var (vm, asked) = await LoadAsync(store, n => n == 1 || yes);
        Row(vm, "old").IsSelected = true;
        Row(vm, "raw").IsSelected = true;

        await vm.DeleteAudioCommand.ExecuteAsync(null);

        Assert.StartsWith("Excluir definitivamente?", asked[1]);
        Assert.Contains("old", asked[1]);
        Assert.DoesNotContain("raw", asked[1]);
        Assert.Equal(yes ? ["storage audio raw,old", "storage audio old for good"] : ["storage audio raw,old"], store.Calls);
        Assert.Contains("in use", vm.Error);
    });

    [Theory]
    [InlineData(1)] // while the first question is open
    [InlineData(2)] // while the permanent one is
    public Task What_became_busy_while_asking_is_left_out_and_said(int question) => Ui(async () =>
    {
        var store = Store();
        store.Deletion = new([Path.Combine("lib", "old"), Path.Combine("lib", "raw")], []);
        var (vm, _) = await LoadAsync(store, n =>
        {
            if (n == question) store.Storage[store.Storage.FindIndex(r => r.Title == "old")] = Item("old", 90, 3_000_000, 2_000_000, busy: true);
            return true;
        });
        Row(vm, "old").IsSelected = true;
        Row(vm, "raw").IsSelected = true;

        await vm.DeleteMeetingsCommand.ExecuteAsync(null);

        Assert.Equal(question == 1 ? ["storage all raw", "storage all raw for good"] : ["storage all raw,old", "storage all raw for good"], store.Calls);
        Assert.Contains("old", vm.Error);
        Assert.Contains("gravada ou transcrita", vm.Error);
    });

    [Fact]
    public Task While_one_deletion_runs_the_other_cannot_start() => Ui(async () =>
    {
        var answer = new TaskCompletionSource<bool>();
        var vm = new StorageViewModel(Store()) { Confirm = (_, _, _) => answer.Task };
        await vm.LoadAsync();
        Row(vm, "old").IsSelected = true;

        var running = vm.DeleteAudioCommand.ExecuteAsync(null);

        Assert.False(vm.DeleteMeetingsCommand.CanExecute(null));
        answer.SetResult(false);
        await running;
        Assert.True(vm.DeleteMeetingsCommand.CanExecute(null));
    });

    [Fact]
    public Task A_recording_whose_audio_stayed_still_hears_the_player_end() => Ui(async () =>
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261023_110000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 11, 0, 0));
        meta.Stop(new DateTime(2026, 10, 23, 12, 0, 0), 60, new Dictionary<string, string> { ["mic"] = rec.PathOf("mic_audio.wav") });
        rec.WriteMetadata(meta);
        File.WriteAllBytes(rec.PathOf("mic_audio.wav"), new byte[100]);
        var player = new FakePlayer();
        var vm = new MainViewModel(new FakeHost(root), a => Dispatcher.UIThread.Post(a), player);
        await vm.LoadAsync();

        await ((ISettingsStore)vm).DeleteStorageAsync([rec.Directory], audioOnly: true, forGood: false); // nothing goes
        vm.Selected!.Player.PlayPauseCommand.Execute(null);
        Assert.True(vm.Selected.Player.IsPlaying);
        player.End();

        Assert.False(vm.Selected.Player.IsPlaying);

        await vm.DeleteAsync([vm.Recordings.Single()]); // the list's own Delete, nothing goes either
        vm.Selected.Player.PlayPauseCommand.Execute(null);
        player.End();

        Assert.False(vm.Selected.Player.IsPlaying);
    });

    [Fact]
    public Task A_host_that_fails_is_said() => Ui(async () =>
    {
        var store = Store();
        var (vm, _) = await LoadAsync(store);
        Row(vm, "old").IsSelected = true;
        store.DeleteFails = new IOException("pipe closed");

        await vm.DeleteMeetingsCommand.ExecuteAsync(null);

        Assert.Contains("pipe closed", vm.Error);
    });

    [Fact]
    public Task Storage_is_a_settings_category_of_its_own() => Ui(async () =>
    {
        var store = Store();
        var vm = new SettingsViewModel(new AppSettings(), hasToken: false, store: store);
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == "storage");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Armazenamento", vm.Category.Label);
        Assert.Equal(5, vm.Storage.Rows.Count);
        var view = window.GetVisualDescendants().OfType<StorageView>().Single();
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "big");
        Assert.NotNull(vm.Storage.Confirm);
        var delete = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.Storage.DeleteAudioCommand);
        Assert.False(delete.IsEffectivelyEnabled);
        Row(vm.Storage, "old").IsSelected = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(delete.IsEffectivelyEnabled);
        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is { } shots)
        {
            vm.Storage.SelectRecommendedCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            using var frame = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
#pragma warning disable CS0618 // the encoder-options overload adds nothing for a test screenshot
            frame?.Save(Path.Combine(shots, "settings-storage.png"));
#pragma warning restore CS0618
        }
        window.Close();
    });

    [Fact]
    public Task A_recording_with_part_of_its_audio_deleted_is_not_played_nor_continued() => Ui(async () =>
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261023_100000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        string[] tracks = ["combined", "mic"];
        meta.Stop(new DateTime(2026, 10, 23, 11, 0, 0), 60, tracks.ToDictionary(t => t, t => rec.PathOf(t + "_audio.wav")));
        rec.WriteMetadata(meta);
        foreach (var t in tracks) File.WriteAllBytes(rec.PathOf(t + "_audio.wav"), new byte[100]);
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer());
        await vm.LoadAsync();
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Selected!.Player.HasAudio);
        Assert.True(vm.Selected.CanContinue);

        File.Delete(rec.PathOf("mic_audio.wav"));
        var after = rec.ReadMetadata()!;
        after.AudioDeletedAt = new DateTime(2026, 12, 22, 9, 0, 0);
        after.AudioDeletedFiles = ["mic_audio.wav"];
        rec.WriteMetadata(after);
        host.RaiseChanged(rec.Directory);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.Selected!.Player.HasAudio);
        Assert.False(vm.Selected.CanContinue);
        Assert.Equal("Áudio apagado em 22/12/2026", vm.Selected.AudioDeletedText);
        var calls = host.Calls.Count;
        await vm.ReprocessCommand.ExecuteAsync(null);
        Assert.Equal(calls, host.Calls.Count);

        File.WriteAllBytes(rec.PathOf("mic_audio.wav"), new byte[100]); // restored
        await vm.ReloadIfFoldersChangedAsync(); // the window comes to the front
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.Selected!.Player.HasAudio);
        Assert.True(vm.Selected.CanContinue);
        Assert.Equal("", vm.Selected.AudioDeletedText);
        window.Close();
    });

    [Fact]
    public Task The_main_window_lists_the_library_and_the_open_recording_says_its_audio_is_gone() => Ui(async () =>
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, "recording_20261023_100000")).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 23, 11, 0, 0), 60, new Dictionary<string, string>());
        meta.Name = "Daily";
        rec.WriteMetadata(meta);
        File.WriteAllBytes(rec.PathOf("mic_audio.wav"), new byte[100]);
        var output = new FakePlayer();
        var host = new FakeHost(root);
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), output);
        await vm.LoadAsync();
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        ISettingsStore store = vm;

        var item = Assert.Single(await store.ListStorageAsync());
        Assert.Equal(("Daily", 100L, false), (item.Title, item.Use.AudioBytes, item.Busy));
        Assert.True(vm.Selected!.Player.HasAudio);
        Assert.Equal("", vm.Selected.AudioDeletedText);

        await store.DeleteStorageAsync([rec.Directory], audioOnly: true, forGood: false);
        Assert.Equal("release", output.Calls[^1]); // the player lets go first
        Assert.Equal("delete-audio recording_20261023_100000", host.Calls[^1]);
        await store.DeleteStorageAsync([rec.Directory], audioOnly: true, forGood: true);
        await store.DeleteStorageAsync([rec.Directory], audioOnly: false, forGood: false);
        await store.DeleteStorageAsync([rec.Directory], audioOnly: false, forGood: true);
        Assert.Equal(["delete-audio-permanently recording_20261023_100000", "delete", "delete-permanently recording_20261023_100000"], host.Calls.TakeLast(3));

        // as the Host leaves it
        File.Delete(rec.PathOf("mic_audio.wav"));
        var after = rec.ReadMetadata()!;
        after.AudioDeletedAt = new DateTime(2026, 12, 22, 9, 0, 0);
        after.AudioDeletedFiles = ["mic_audio.wav"];
        rec.WriteMetadata(after);
        host.RaiseChanged(rec.Directory);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.Selected!.Player.HasAudio);
        Assert.False(vm.Selected.CanContinue);
        Assert.Equal("Áudio apagado em 22/12/2026", vm.Selected.AudioDeletedText);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == vm.Selected.AudioDeletedText && t.IsEffectivelyVisible);

        var calls = host.Calls.Count;
        await vm.ReprocessCommand.ExecuteAsync(null);
        Assert.Equal(calls, host.Calls.Count);
        Assert.Contains("apagado", vm.Error);
        window.Close();
    });
}
