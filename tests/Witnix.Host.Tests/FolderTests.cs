using System.Text.Json.Nodes;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

/// Moving recordings between virtual folders: metadata.json and folders.json only.
public sealed class FolderTests : IDisposable
{
    readonly string home = Directory.CreateTempSubdirectory("tt-move-").FullName;
    readonly CancellationTokenSource exit = new();
    readonly HostCore core;
    readonly List<string> changed = [];

    public FolderTests()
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

    static readonly HashSet<string> InTeams = ["Microsoft Teams"];

    [Theory]
    [InlineData(false, 0.5)] // left: what came after the call is cut from the second of audio
    [InlineData(true, 1)] // joined again: all of it stays
    public async Task What_is_captured_after_the_meeting_is_over_is_left_out(bool joinedAgain, double expected)
    {
        var start = DateTime.UtcNow;
        var passed = TimeSpan.Zero;
        core.Clocks = new Clocks(() => start + passed, () => passed);
        await core.StartRecordingAsync(new StartRecording("mic", null, null, CaptureSystem: false));
        var dir = core.State.RecordingDirectory!;
        await core.CheckMeetingEndAsync(() => InTeams);
        passed += TimeSpan.FromSeconds(0.1);
        await core.CheckMeetingEndAsync(() => new HashSet<string>());
        passed += TimeSpan.FromSeconds(0.5);
        if (joinedAgain) await core.CheckMeetingEndAsync(() => InTeams);

        await core.AnswerMeetingEndAsync(keepRecording: false);

        var folder = new RecordingFolder(dir);
        var seconds = WavJoiner.Frames(folder.AudioPath("combined", retry: true)) / (double)AudioFile.SpeechRate;
        // the track is 1 s long, the clock ran 0.6 s: the cut is taken from the end
        Assert.Equal(expected, seconds, 2);
    }

    string Root => Path.Combine(home, "recordings");
    string ListFile => Path.Combine(Root, FolderList.FileName);
    IEnumerable<string> Listed() => FolderList.TryRead(Root)!.Select(f => f.ToString());

    string Make(string name, JsonNode? folder = null)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(Root, name)).FullName);
        var meta = RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 10, 0, 0));
        meta.Stop(new DateTime(2026, 10, 23, 10, 30, 0), 1800, new Dictionary<string, string>());
        meta.Node["custom"] = "kept";
        if (folder is not null) meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        File.WriteAllText(rec.PathOf("combined_audio.wav"), "audio");
        return rec.Directory;
    }

    static string? Stored(string dir) => (string?)new RecordingFolder(dir).ReadMetadata()!.Node["folder"];

    static string[] Tree(string dir) => Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order().ToArray();

    [Fact]
    public void Moving_writes_the_folder_and_the_list_and_nothing_else_on_disk()
    {
        string a = Make("recording_a"), b = Make("recording_b", "Antiga");
        var before = Tree(Root);

        var change = core.MoveToFolder([a, b], "Clientes/Acme");

        Assert.Equal("Clientes/Acme", Stored(a));
        Assert.Equal("Clientes/Acme", Stored(b));
        Assert.Equal("kept", (string?)new RecordingFolder(a).ReadMetadata()!.Node["custom"]);
        Assert.Equal(["Clientes/Acme"], Listed());
        Assert.Equal([new FolderMove(a, null), new FolderMove(b, "Antiga")], change.Moved);
        Assert.Equal(["Clientes/Acme"], change.AddedFolders);
        Assert.Equal(0, change.Failed);
        Assert.Equal([a, b], changed);
        Assert.Equal(before, Tree(Root).Where(p => p != ListFile));
    }

    [Fact]
    public void Undo_puts_each_back_and_drops_the_folder_it_made_and_twice_is_once()
    {
        string a = Make("recording_a"), b = Make("recording_b", "Antiga");
        var change = core.MoveToFolder([a, b], "Nova");

        Assert.Equal(0, core.UndoMove(change));
        Assert.Equal(0, core.UndoMove(change));

        Assert.Null(Stored(a));
        Assert.False(new RecordingFolder(a).ReadMetadata()!.Node.ContainsKey("folder"));
        Assert.Equal("Antiga", Stored(b));
        Assert.Empty(Listed());
    }

    [Fact]
    public void Undo_leaves_what_was_moved_again_where_it_went()
    {
        var a = Make("recording_a");
        var first = core.MoveToFolder([a], "Um");
        core.MoveToFolder([a], "Dois");

        core.UndoMove(first);

        Assert.Equal("Dois", Stored(a));
    }

    [Fact]
    public void To_no_folder_removes_the_key_and_keeps_the_list()
    {
        var a = Make("recording_a");
        core.MoveToFolder([a], "Um");

        var change = core.MoveToFolder([a], null);

        Assert.False(new RecordingFolder(a).ReadMetadata()!.Node.ContainsKey("folder"));
        Assert.Equal(["Um"], Listed());
        core.UndoMove(change);
        Assert.Equal("Um", Stored(a));
    }

    [Fact]
    public void An_existing_folder_is_reused_whatever_the_case()
    {
        string a = Make("recording_a"), b = Make("recording_b");
        core.MoveToFolder([a], "Clientes/Acme");

        var change = core.MoveToFolder([b], "clientes/ACME");

        Assert.Equal("Clientes/Acme", Stored(b));
        Assert.Equal("Clientes/Acme", change.Folder);
        Assert.Empty(change.AddedFolders);
        Assert.Equal(["Clientes/Acme"], Listed());
        Assert.Empty(core.MoveToFolder([b], "CLIENTES/acme").Moved);
    }

    [Theory]
    [InlineData(@"a\b")]
    [InlineData("a/b/c/d")]
    [InlineData("")]
    public void A_name_out_of_the_rules_changes_nothing(string folder)
    {
        var a = Make("recording_a", "Antiga");
        Assert.Throws<ArgumentException>(() => core.MoveToFolder([a], folder));
        Assert.Equal("Antiga", Stored(a));
        Assert.False(File.Exists(ListFile));
    }

    [Fact]
    public void A_held_recording_is_counted_and_the_others_move()
    {
        string a = Make("recording_a"), b = Make("recording_b"), gone = Path.Combine(Root, "recording_gone");
        FolderChange change;
        using (new FileStream(new RecordingFolder(a).PathOf(RecordingFolder.MetadataFile), FileMode.Open, FileAccess.Read, FileShare.None))
            change = core.MoveToFolder([a, b, gone], "Um");

        Assert.Null(Stored(a));
        Assert.Equal("Um", Stored(b));
        Assert.Equal(2, change.Failed);
        Assert.Equal([b], change.Moved.Select(m => m.RecordingDirectory));
        Assert.False(Directory.Exists(gone));
    }

    [Fact]
    public void When_nothing_could_be_moved_no_folder_is_left_behind()
    {
        var change = core.MoveToFolder([Path.Combine(Root, "recording_gone")], "Um");
        Assert.Equal(1, change.Failed);
        Assert.Empty(change.AddedFolders);
        Assert.Empty(Listed());
    }

    [Fact]
    public void A_held_list_is_not_written_over_and_the_move_still_happens()
    {
        var a = Make("recording_a");
        File.WriteAllText(ListFile, """{"version":1,"folders":["Guardada"]}""");
        FolderChange change;
        using (new FileStream(ListFile, FileMode.Open, FileAccess.Read, FileShare.None))
            change = core.MoveToFolder([a], "Nova");

        Assert.Equal("Nova", Stored(a));
        Assert.Empty(change.AddedFolders);
        Assert.Equal(["Guardada"], Listed());
    }

    [Fact]
    public void A_corrupt_list_is_set_aside_before_a_new_one_is_written()
    {
        var a = Make("recording_a");
        File.WriteAllText(ListFile, "{ Guardada");

        core.MoveToFolder([a], "Nova");

        Assert.Equal("{ Guardada", File.ReadAllText(ListFile + ".bak"));
        Assert.Equal(["Nova"], Listed());
    }

    [Fact]
    public void Keys_and_entries_this_app_does_not_know_stay_in_the_list()
    {
        var a = Make("recording_a");
        File.WriteAllText(ListFile, """{"version":1,"colors":{"x":"red"},"folders":["Velha",7]}""");

        var change = core.MoveToFolder([a], "Nova");
        core.UndoMove(change);

        var list = JsonNode.Parse(File.ReadAllText(ListFile))!;
        Assert.Equal("""{"x":"red"}""", list["colors"]!.ToJsonString());
        Assert.Equal("""["Velha",7]""", list["folders"]!.ToJsonString());
    }

    [Theory]
    [InlineData("a/b/c/d/e")]
    [InlineData("///")]
    public void An_invalid_stored_folder_can_be_moved_and_undone_as_it_was(string stored)
    {
        var a = Make("recording_a", stored);
        var change = core.MoveToFolder([a], "Nova");
        core.UndoMove(change);
        Assert.Equal(stored, Stored(a));
    }

    [Fact]
    public async Task A_move_and_its_undo_cross_the_pipe()
    {
        var a = Make("recording_a", "Antiga");
        var pipe = Ipc.NewWorkerPipeName();
        var serving = Ipc.ServeAsync<IHostApi>(pipe, () => new HostService(core), exit.Token);
        await using var stream = await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var rpc = Ipc.Attach(stream);
        var api = rpc.Attach<IHostApi>();
        rpc.StartListening();

        var change = await api.MoveToFolderAsync([a], "Nova", TestContext.Current.CancellationToken);
        Assert.Equal("Nova", change.Folder);
        Assert.Equal([new FolderMove(a, "Antiga")], change.Moved);
        Assert.Equal(["Nova"], change.AddedFolders);
        Assert.Equal(0, await api.UndoMoveAsync(change, TestContext.Current.CancellationToken));
        Assert.Equal("Antiga", Stored(a));

        Assert.Null((await api.MoveToFolderAsync([a], null, TestContext.Current.CancellationToken)).Folder);
        Assert.Null(Stored(a));
    }

    [Fact]
    public async Task Moving_during_a_recording_and_a_continuation_stays_after_stop()
    {
        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false));
        var dir = core.State.RecordingDirectory!;
        Assert.Null(new RecordingFolder(dir).ReadMetadata()!.Folder); // a new recording has none
        core.MoveToFolder([dir], "Um");
        await core.StopRecordingAsync();
        Assert.Equal("Um", Stored(dir));

        await core.StartRecordingAsync(new StartRecording(null, null, null, CaptureSystem: false, ContinueDirectory: dir));
        Assert.Equal("Um", Stored(dir));
        core.MoveToFolder([dir], "Dois");
        await core.StopRecordingAsync();
        Assert.Equal("Dois", Stored(dir));
    }
}
