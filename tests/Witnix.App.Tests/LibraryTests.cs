using Avalonia.Threading;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.Contracts;
using Witnix.Core.Recordings;

namespace Witnix.App.Tests;

/// The list is read off the UI thread, kept in memory, and only what changed is read again.
public sealed class LibraryTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("tt-library-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { Tr.Instance.Use("pt-BR"); await test(); return true; }, TestContext.Current.CancellationToken);

    RecordingFolder Make(int day, string name, params string[] tags)
    {
        var at = new DateTime(2026, 10, day, 9, 0, 0);
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, RecordingFolder.NewName(at))).FullName);
        Write(rec, at, name, tags);
        return rec;
    }

    static void Write(RecordingFolder rec, DateTime at, string name, params string[] tags)
    {
        var meta = RecordingMetadata.Start(rec, at);
        meta.Stop(at.AddMinutes(1), 60, new Dictionary<string, string>());
        meta.Name = name;
        meta.Tags = tags;
        rec.WriteMetadata(meta);
    }

    static void Rename(RecordingFolder rec, string name)
    {
        var meta = rec.ReadMetadata()!;
        meta.Name = name;
        rec.WriteMetadata(meta);
    }

    static FileStream Hold(RecordingFolder rec, string file) => new(rec.PathOf(file), FileMode.Open, FileAccess.Read, FileShare.None);

    (MainViewModel Vm, FakeHost Host) New()
    {
        var host = new FakeHost(root);
        return (new MainViewModel(host, a => Dispatcher.UIThread.Post(a), new FakePlayer()), host);
    }

    async Task<(MainViewModel Vm, FakeHost Host)> LoadedAsync()
    {
        var (vm, host) = New();
        await vm.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        return (vm, host);
    }

    static void Run() => Dispatcher.UIThread.RunJobs();

    static IEnumerable<string> Titles(MainViewModel vm) => vm.Recordings.Select(r => r.Title);

    /// Holds the background read after it has read, so that a test can act before it arrives.
    static (Task Load, ManualResetEventSlim Release) LoadHeld(MainViewModel vm)
    {
        var read = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        vm.AfterLibraryRead = () => { read.Set(); release.Wait(TimeSpan.FromSeconds(10)); };
        var load = vm.LoadAsync();
        Assert.True(read.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "the library was not read");
        vm.AfterLibraryRead = null;
        return (load, release);
    }

    [Fact]
    public Task The_library_is_read_off_the_ui_thread() => Ui(async () =>
    {
        Make(1, "One");
        var (vm, _) = New();
        bool? onUiThread = null;
        using var returned = new ManualResetEventSlim();
        vm.AfterLibraryRead = () =>
        {
            onUiThread = Dispatcher.UIThread.CheckAccess();
            // a read that ends before it is awaited would fill the list within the call
            if (onUiThread == false) returned.Wait(TimeSpan.FromSeconds(20));
        };

        var load = vm.LoadAsync();
        Assert.Empty(vm.Recordings); // nothing was read before the call returned
        returned.Set();
        await load;

        Assert.False(onUiThread);
        Assert.Equal(["One"], Titles(vm));
    });

    [Fact]
    public Task A_state_change_reads_nothing_from_disk() => Ui(async () =>
    {
        var rec = Make(1, "One");
        var (vm, host) = await LoadedAsync();
        Rename(rec, "Changed behind its back");

        host.Raise(host.State with { QueuedJobs = [rec.Directory] });
        Run();
        Assert.Equal("Na fila", vm.Recordings[0].Status);
        host.Raise(host.State with { QueuedJobs = [] });
        Run();

        Assert.Equal(["One"], Titles(vm));
        Assert.Equal("Sem texto", vm.Recordings[0].Status);
    });

    [Fact]
    public Task Only_the_recording_that_changed_is_read_again() => Ui(async () =>
    {
        var one = Make(1, "One");
        var two = Make(2, "Two");
        var (vm, host) = await LoadedAsync();
        var items = vm.Recordings.ToList();
        Rename(one, "One renamed");
        Rename(two, "Two renamed");

        host.RaiseChanged(one.Directory);
        Run();
        Assert.Equal(["Two", "One renamed"], Titles(vm));

        // a new one joins at its place; the others stay as they were
        var three = Make(3, "Three", "x");
        host.RaiseChanged(three.Directory);
        Run();
        Assert.Equal(["Three", "Two", "One renamed"], Titles(vm));
        Assert.Same(items[0], vm.Recordings[1]);
        Assert.Equal(["x"], vm.TagFilters.Select(t => t.Name));
        Assert.Equal("3", vm.AllCount);

        Directory.Delete(one.Directory, recursive: true);
        host.RaiseChanged(one.Directory);
        Run();
        Assert.Equal(["Three", "Two"], Titles(vm));
    });

    [Fact]
    public Task A_folder_outside_the_library_is_not_added() => Ui(async () =>
    {
        var (vm, host) = await LoadedAsync();
        var elsewhere = Directory.CreateTempSubdirectory("recording_").FullName;
        try
        {
            Write(new RecordingFolder(elsewhere), new DateTime(2026, 10, 1), "Elsewhere");
            host.RaiseChanged(elsewhere);
            Run();
            Assert.Empty(vm.Recordings);
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    });

    [Fact]
    public Task Changes_that_arrive_during_the_load_are_neither_lost_nor_overwritten() => Ui(async () =>
    {
        var renamed = Make(1, "Old name");
        var deleted = Make(2, "To delete");
        var (vm, host) = New();
        var (load, release) = LoadHeld(vm);

        Rename(renamed, "New name");
        host.RaiseChanged(renamed.Directory);
        Directory.Delete(deleted.Directory, recursive: true);
        host.RaiseChanged(deleted.Directory);
        var created = Make(3, "Created");
        host.RaiseChanged(created.Directory);
        Run();
        release.Set();
        await load;

        Assert.Equal(["Created", "New name"], Titles(vm));
    });

    [Fact]
    public Task A_recording_that_starts_during_the_load_is_selected_when_it_ends() => Ui(async () =>
    {
        Make(5, "Newer by date");
        var (vm, host) = New();
        var (load, release) = LoadHeld(vm);

        var live = Make(2, "Live");
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = live.Directory, RecordingStartedUtc = DateTime.UtcNow });
        Run();
        release.Set();
        await load;

        Assert.Equal("Live", vm.SelectedItem?.Title);
        Assert.Equal(live.Directory, vm.Selected?.Folder.Directory);
        Assert.Same(vm.Live, vm.Selected!.Live);
    });

    [Fact]
    public Task A_search_made_during_the_load_has_the_titles_when_it_ends() => Ui(async () =>
    {
        var rec = Make(1, "Weekly sync");
        var t = Transcript.Create("pt", 10);
        t.Add(0, 2, "bom dia", "SPEAKER_00");
        rec.SaveTranscript(t);
        var (vm, _) = New();
        var (load, release) = LoadHeld(vm);

        vm.SearchText = "bom dia";
        var search = vm.SearchCommand.ExecuteAsync(null);
        Run();
        release.Set();
        await load;
        await search;

        var hit = Assert.Single(vm.SearchResults);
        Assert.Equal("Weekly sync", hit.RecordingTitle);
        vm.Open(hit);
        Assert.Equal("Weekly sync", vm.SelectedItem?.Title);
    });

    [Fact]
    public Task The_names_given_to_the_speakers_are_kept_as_participants() => Ui(async () =>
    {
        var rec = Make(1, "One");
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = " Ana ", ["SPEAKER_01"] = "", ["SPEAKER_02"] = "Bruno", ["SPEAKER_03"] = "Ana" });
        var (vm, host) = await LoadedAsync();
        Assert.Equal(["Ana", "Bruno"], vm.Recordings[0].Participants);

        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Carla" });
        using (Hold(rec, RecordingFolder.SpeakerNamesFile))
        {
            host.RaiseChanged(rec.Directory);
            Run();
            Assert.Equal(["Ana", "Bruno"], vm.Recordings[0].Participants); // held: what was there stays
        }

        host.Raise(host.State with { MeetingName = null }); // what was not read is tried again
        Run();
        Assert.Equal(["Carla"], vm.Recordings[0].Participants);
    });

    [Fact]
    public Task A_recording_held_while_the_library_is_read_is_listed_and_read_later() => Ui(async () =>
    {
        var rec = Make(1, "One");
        var (vm, host) = New();
        using (Hold(rec, RecordingFolder.MetadataFile))
        {
            await vm.LoadAsync();
            Assert.Equal(rec.Directory, Assert.Single(vm.Recordings).Directory);
        }

        host.Raise(host.State with { MeetingName = null });
        Run();
        Assert.Equal(["One"], Titles(vm));
    });

    [Fact]
    public Task A_reload_keeps_what_it_had_of_a_held_recording() => Ui(async () =>
    {
        var rec = Make(1, "One");
        var (vm, _) = await LoadedAsync();
        using (Hold(rec, RecordingFolder.MetadataFile)) await vm.LoadAsync();
        Assert.Equal(["One"], Titles(vm));
    });

    [Fact]
    public Task Another_recordings_folder_replaces_the_list() => Ui(async () =>
    {
        Make(1, "One");
        var (vm, host) = await LoadedAsync();
        var other = Directory.CreateTempSubdirectory("tt-library-other-").FullName;
        try
        {
            var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(other, "recording_20261002_090000")).FullName);
            Write(rec, new DateTime(2026, 10, 2), "Other");

            await vm.SaveSettingsAsync(new() { Output = { Directory = other } });

            Assert.Equal(["Other"], Titles(vm));
            Assert.Equal("Other", vm.SelectedItem?.Title);
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    });

    [Fact]
    public Task A_recordings_folder_written_another_way_does_not_duplicate_a_row() => Ui(async () =>
    {
        var rec = Make(1, "One");
        var (vm, host) = New();
        host.Settings.Output.Directory = root.Replace('\\', '/') + "/";
        await vm.LoadAsync();

        host.RaiseChanged(rec.Directory);
        Run();

        Assert.Equal(["One"], Titles(vm));
    });

    [Fact]
    public Task A_recording_never_read_takes_the_place_its_folder_name_gives() => Ui(async () =>
    {
        Make(5, "Newer");
        var held = Make(1, "Older");
        Directory.SetCreationTime(held.Directory, new DateTime(2030, 1, 1));
        var (vm, _) = New();
        using (Hold(held, RecordingFolder.MetadataFile)) await vm.LoadAsync();

        Assert.Equal(held.Directory, vm.Recordings[^1].Directory);
    });

    [Theory]
    [InlineData(RecordingFolder.SpeakerNamesFile)]
    [InlineData(RecordingFolder.MetadataFile)]
    public Task Trying_a_held_file_again_keeps_what_is_being_typed(string file) => Ui(async () =>
    {
        var rec = Make(1, "One");
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Ana" });
        var (vm, host) = await LoadedAsync();
        using (Hold(rec, file))
        {
            host.RaiseChanged(rec.Directory);
            Run();
            vm.Selected!.Name = "being typed";

            host.Raise(host.State with { MeetingName = null });
            Run();

            Assert.Equal("being typed", vm.Selected.Name);
        }
    });

    [Fact]
    public Task A_held_background_read_does_not_replace_what_was_read_since() => Ui(async () =>
    {
        var rec = Make(1, "One");
        var (vm, host) = await LoadedAsync();
        var held = Hold(rec, RecordingFolder.MetadataFile);
        var (load, release) = LoadHeld(vm); // read while held: it has only the old name

        held.Dispose();
        Rename(rec, "Two");
        host.RaiseChanged(rec.Directory);
        Run();
        Assert.Equal(["Two"], Titles(vm));
        using (Hold(rec, RecordingFolder.MetadataFile))
        {
            release.Set();
            await load;
        }

        Assert.Equal(["Two"], Titles(vm));
    });

    [Theory]
    [InlineData(RecordingFolder.SpeakerNamesFile)]
    [InlineData(RecordingFolder.MetadataFile)]
    public Task A_released_file_keeps_the_name_typed_since(string file) => Ui(async () =>
    {
        var rec = Make(1, "One");
        rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Ana" });
        var (vm, host) = await LoadedAsync();
        using (Hold(rec, file))
        {
            host.RaiseChanged(rec.Directory);
            Run();
        }
        vm.Selected!.Name = "being typed";

        host.Raise(host.State with { MeetingName = null });
        Run();

        Assert.Equal("being typed", vm.Selected.Name);
        Assert.False(vm.Recordings[0].Data!.Unread);
    });

    [Fact]
    public Task A_view_opened_while_held_is_filled_once_released_without_losing_what_was_typed() => Ui(async () =>
    {
        var rec = Make(1, "One", "x");
        var (vm, host) = New();
        using (Hold(rec, RecordingFolder.MetadataFile)) await vm.LoadAsync();
        Assert.Empty(vm.Selected!.Tags);
        vm.Selected.Name = "being typed";

        host.Raise(host.State with { MeetingName = null });
        Run();

        Assert.Equal(["x"], vm.Selected.Tags.Select(t => t.Name));
        Assert.Equal("being typed", vm.Selected.Name);
    });
}
