using System.Text.Json.Nodes;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Renaming, moving and removing folders: the "folder" key and folders.json, nothing else.
public sealed class ManageFolderTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-tree-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;
    readonly List<string> changed = [];

    public ManageFolderTests()
    {
        core = new HostCore(new AppPaths(home), new MemorySecrets(), exit) { CaptureSources = () => (null, [new FakeMic()]) };
        core.SaveSettings(new AppSettings { Output = { Directory = Root }, General = { MinRecordingLength = 0, AutoTranscribe = false } });
        Directory.CreateDirectory(Root);
        core.RecordingChanged += (_, d) => changed.Add(d);
    }

    public void Dispose()
    {
        exit.Cancel();
        exit.Dispose();
        try { Directory.Delete(home, recursive: true); } catch (IOException) { }
    }

    sealed class FakeMic : ICaptureSource
    {
        public string Name => "fake mic";
        public int SampleRate => AudioFile.SpeechRate;
        public event Action<float[]>? Samples;
        public void Start() => Samples?.Invoke(Enumerable.Repeat(0.5f, AudioFile.SpeechRate).ToArray());
        public void Stop() { }
        public void Dispose() { }
    }

    string Root => Path.Combine(home, "recordings");
    string ListFile => Path.Combine(Root, FolderList.FileName);
    IEnumerable<string> Listed() => FolderList.TryRead(Root)!.Select(f => f.ToString()).Order();
    void List(params string[] folders) =>
        File.WriteAllText(ListFile, new JsonObject { ["version"] = 1, ["folders"] = new JsonArray(folders.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()) }.ToJsonString());

    string Make(string name, string? folder = null)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(Root, "recording_" + name)).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 23, 10, 30, 0), 1800, new Dictionary<string, string>());
        meta.Node["custom"] = "kept";
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        File.WriteAllText(rec.PathOf("combined_audio.wav"), "audio");
        return rec.Directory;
    }

    static string? Stored(string dir) => (string?)new RecordingFolder(dir).ReadMetadata()!.Node["folder"];

    string[] Files() => Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories)
        .Where(p => !p.StartsWith(ListFile, StringComparison.Ordinal)).Order().ToArray();

    static FileStream Held(string dir, FileShare share = FileShare.None) =>
        new(new RecordingFolder(dir).PathOf(RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, share);

    [Fact]
    public void Renaming_takes_the_subfolders_and_their_recordings_and_nothing_else()
    {
        string a = Make("a", "Clientes/Acme"), b = Make("b", "clientes/acme/Sprints"), c = Make("c", "Clientes/Acme2"), d = Make("d");
        List("Clientes/Acme/Vazia", "Outra");
        var before = Files();

        var change = core.RelocateFolder("Clientes/Acme", "Clientes/Beta", merge: false);

        Assert.Equal(FolderOutcome.Done, change.Outcome);
        Assert.Equal("Clientes/Beta", Stored(a));
        Assert.Equal("Clientes/Beta/Sprints", Stored(b));
        Assert.Equal("Clientes/Acme2", Stored(c));
        Assert.Null(Stored(d));
        Assert.Equal("kept", (string?)new RecordingFolder(a).ReadMetadata()!.Node["custom"]);
        Assert.Equal(["Clientes", "Clientes/Beta", "Clientes/Beta/Sprints", "Clientes/Beta/Vazia", "Outra"], Listed());
        Assert.Equal([a, b], change.Moved.Select(m => m.RecordingDirectory).Order());
        Assert.Equal(0, change.Failed);
        Assert.Equal([a, b], changed.Order());
        Assert.Equal(before, Files());
    }

    [Fact]
    public void A_change_of_case_alone_is_written()
    {
        var a = Make("a", "acme");
        List("acme");

        Assert.Equal(FolderOutcome.Done, core.RelocateFolder("acme", "ACME", merge: false).Outcome);

        Assert.Equal("ACME", Stored(a));
        Assert.Equal(["ACME"], Listed());
    }

    [Fact]
    public void A_name_a_sibling_has_is_refused_until_merging_is_asked()
    {
        string a = Make("a", "Um/x"), b = Make("b", "Dois");
        List("Um", "Dois");

        Assert.Equal(FolderOutcome.Exists, core.RelocateFolder("Um", "dois", merge: false).Outcome);
        Assert.Equal("Um/x", Stored(a));
        Assert.Equal(["Dois", "Um"], Listed());

        Assert.Equal(FolderOutcome.Done, core.RelocateFolder("Um", "dois", merge: true).Outcome);
        Assert.Equal("Dois/x", Stored(a));
        Assert.Equal("Dois", Stored(b));
        Assert.Equal(["Dois", "Dois/x"], Listed());
    }

    [Theory]
    [InlineData("A", "A/B/A", FolderOutcome.IntoItself)]
    [InlineData("A/B", "X/Y/B", FolderOutcome.TooDeep)]
    public void A_folder_does_not_go_into_itself_nor_past_three_levels(string folder, string destination, FolderOutcome outcome)
    {
        var a = Make("a", "A/B/C");
        List("X/Y");

        Assert.Equal(outcome, core.RelocateFolder(folder, destination, merge: false).Outcome);

        Assert.Equal("A/B/C", Stored(a));
        Assert.Equal(["X/Y"], Listed());
    }

    [Theory]
    [InlineData(@"a\b")]
    [InlineData("a/b/c/d")]
    [InlineData("")]
    public void A_destination_out_of_the_rules_changes_nothing(string destination)
    {
        var a = Make("a", "Um");
        Assert.Throws<ArgumentException>(() => core.RelocateFolder("Um", destination, merge: false));
        Assert.Equal("Um", Stored(a));
    }

    [Fact]
    public void Removing_brings_the_content_up_and_deletes_no_recording()
    {
        string a = Make("a", "P/Some"), b = Make("b", "P/Some/Filha"), c = Make("c", "P/Some/Some"), d = Make("d", "P");
        List("P/Some", "P/Some/Vazia", "P/Some/Some");
        var before = Files();

        var change = core.RemoveFolder("P/Some");

        Assert.Equal(FolderOutcome.Done, change.Outcome);
        Assert.Equal("P", Stored(a));
        Assert.Equal("P/Filha", Stored(b));
        Assert.Equal("P/Some", Stored(c)); // the child with the same name takes its place
        Assert.Equal("P", Stored(d));
        Assert.Equal(["P/Some", "P/Vazia"], Listed().Where(f => f != "P" && f != "P/Filha"));
        Assert.Equal(before, Files());
    }

    [Fact]
    public void Removing_a_top_folder_leaves_its_recordings_in_none()
    {
        var a = Make("a", "Um");
        List("Um");

        core.RemoveFolder("Um");

        Assert.False(new RecordingFolder(a).ReadMetadata()!.Node.ContainsKey("folder"));
        Assert.Empty(Listed());
    }

    [Fact]
    public void Undo_puts_recordings_and_list_back_and_twice_is_once()
    {
        string a = Make("a", "P/Some"), b = Make("b", "P/Some/Filha");
        List("P/Some/Vazia");
        var change = core.RemoveFolder("P/Some");

        Assert.Equal(new FolderUndo(0), core.UndoFolderChange(change));
        Assert.Equal(new FolderUndo(0), core.UndoFolderChange(change));

        Assert.Equal("P/Some", Stored(a));
        Assert.Equal("P/Some/Filha", Stored(b));
        Assert.Equal(["P/Some/Vazia"], Listed());
    }

    [Fact]
    public void Undo_of_a_rename_leaves_what_was_moved_since_where_it_went()
    {
        string a = Make("a", "Um"), b = Make("b", "Um");
        List("Um");
        var change = core.RelocateFolder("Um", "UM", merge: false);
        core.MoveToFolder([a], "Outra");

        core.UndoFolderChange(change);

        Assert.Equal("Outra", Stored(a));
        Assert.Equal("Um", Stored(b));
        Assert.Contains("Um", Listed());
    }

    [Fact]
    public void Undo_says_when_the_list_could_not_be_put_back_and_again_completes_it()
    {
        var a = Make("a", "Um");
        List("Um/Vazia");
        var change = core.RelocateFolder("Um", "Dois", merge: false);
        FolderUndo held;
        using (new FileStream(ListFile, FileMode.Open, FileAccess.Read, FileShare.None))
            held = core.UndoFolderChange(change);

        Assert.Equal(new FolderUndo(0, ListNotUpdated: true), held);
        Assert.Equal("Um", Stored(a));

        Assert.Equal(new FolderUndo(0), core.UndoFolderChange(change));
        Assert.Equal(["Um/Vazia"], Listed());
    }

    [Fact]
    public void Undoing_a_merge_that_stopped_halfway_leaves_the_name_a_clash_again()
    {
        string a = Make("a", "Um"), b = Make("b", "Um");
        Make("c", "Dois");
        List("Um", "Dois");
        FolderTreeChange change;
        using (Held(b, FileShare.Read))
            change = core.RelocateFolder("Um", "Dois", merge: true);

        core.UndoFolderChange(change);

        Assert.Equal("Um", Stored(a));
        Assert.Equal(FolderOutcome.Exists, core.RelocateFolder("Um", "Dois", merge: false).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unreadable_recording_stops_everything_before_it_starts(bool remove)
    {
        string a = Make("a", "Um"), b = Make("b", "Um");
        List("Um");
        var list = File.ReadAllText(ListFile);
        FolderTreeChange change;
        using (Held(b))
            change = remove ? core.RemoveFolder("Um") : core.RelocateFolder("Um", "Dois", merge: false);

        Assert.Equal(FolderOutcome.Unreadable, change.Outcome);
        Assert.Equal([b], change.Unreadable);
        Assert.Empty(change.Moved);
        Assert.Equal("Um", Stored(a));
        Assert.Equal(list, File.ReadAllText(ListFile));
    }

    [Fact]
    public void A_failure_midway_keeps_the_old_folder_and_repeating_completes_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        string a = Make("a", "Um"), b = Make("b", "Um");
        List("Um");
        FolderTreeChange change;
        using (Held(b, FileShare.Read)) // read, not written
            change = core.RelocateFolder("Um", "Dois", merge: false);

        Assert.Equal(1, change.Failed);
        Assert.Equal([a], change.Moved.Select(m => m.RecordingDirectory));
        Assert.Equal("Um", Stored(b));
        Assert.Equal(["Dois", "Um"], Listed());

        // the same rename again: the destination there is its own doing, not a clash
        var again = core.RelocateFolder("Um", "Dois", merge: false);

        Assert.Equal(FolderOutcome.Done, again.Outcome);
        Assert.Equal("Dois", Stored(b));
        Assert.Equal(["Dois"], Listed());
    }

    [Fact]
    public void Once_completed_the_name_is_a_clash_again()
    {
        var a = Make("a", "Um");
        using (Held(a, FileShare.Read)) core.RelocateFolder("Um", "Dois", merge: false);
        core.RelocateFolder("Um", "Dois", merge: false);
        List("Um", "Dois");

        Assert.Equal(FolderOutcome.Exists, core.RelocateFolder("Um", "Dois", merge: false).Outcome);
    }

    [Fact]
    public void When_no_recording_could_be_written_nothing_changes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "only Windows keeps a file open in one program from the others");
        var a = Make("a", "Um");
        List("Um");
        FolderTreeChange change;
        using (Held(a, FileShare.Read))
            change = core.RelocateFolder("Um", "Dois", merge: false);

        Assert.Equal(1, change.Failed);
        Assert.Empty(change.Moved);
        Assert.Equal(["Um"], Listed());
    }

    [Fact]
    public void A_held_list_changes_nothing()
    {
        var a = Make("a", "Um");
        List("Um");
        using (new FileStream(ListFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => core.RelocateFolder("Um", "Dois", merge: false));
        Assert.Equal("Um", Stored(a));
    }

    [Fact]
    public void Entries_and_keys_this_app_does_not_know_stay()
    {
        File.WriteAllText(ListFile, """{"version":1,"colors":{"x":"red"},"folders":["Um",7]}""");

        core.RemoveFolder("Um");

        var list = JsonNode.Parse(File.ReadAllText(ListFile))!;
        Assert.Equal("""{"x":"red"}""", list["colors"]!.ToJsonString());
        Assert.Equal("[7]", list["folders"]!.ToJsonString());
    }

    [Fact]
    public async Task The_recording_in_progress_goes_with_its_folder_and_stays_there_after_stop()
    {
        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
        var dir = core.State.RecordingDirectory!;
        core.MoveToFolder([dir], "Um");

        core.RelocateFolder("Um", "Dois", merge: false);
        await core.StopRecordingAsync();

        Assert.Equal("Dois", Stored(dir));
    }

    [Fact]
    public async Task The_changes_cross_the_pipe()
    {
        var a = Make("a", "Um");
        var ct = TestContext.Current.CancellationToken;
        var pipe = Ipc.NewWorkerPipeName();
        var serving = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);
        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), ct);
        using var rpc = Ipc.Attach(stream);
        var api = rpc.Attach<IHostApi>();
        rpc.StartListening();

        var renamed = await api.RelocateFolderAsync("Um", "Dois", false, ct);
        Assert.Equal(FolderOutcome.Done, renamed.Outcome);
        Assert.Equal([new FolderTreeMove(a, "Um", "Dois")], renamed.Moved);
        Assert.Equal(new FolderUndo(0), await api.UndoFolderChangeAsync(renamed, ct));
        Assert.Equal("Um", Stored(a));

        var removed = await api.RemoveFolderAsync("Um", ct);
        Assert.Equal([new FolderTreeMove(a, "Um", null)], removed.Moved);
        Assert.Null(Stored(a));
    }
}
