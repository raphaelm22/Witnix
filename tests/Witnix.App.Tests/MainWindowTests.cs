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
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont();
}

/// One headless app per test process, shared by every class that shows windows.
static class UiSession
{
    public static readonly UiDispatcher Instance = new(HeadlessUnitTestSession.StartNew(typeof(TestApp)));
}

/// Runs a test on the UI thread and leaves no window of it open, however it ends: one left by a
/// failed test goes on rendering with the fonts of an app that is gone, and fails the next one.
sealed class UiDispatcher
{
    readonly HeadlessUnitTestSession session;
    readonly List<Window> open = []; // UI thread only

    public UiDispatcher(HeadlessUnitTestSession session)
    {
        this.session = session;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => open.Add(window));
    }

    public Task<T> Dispatch<T>(Func<Task<T>> test, CancellationToken ct) => session.Dispatch(async () =>
    {
        try { return await test(); }
        finally { CloseLeft(); }
    }, ct);

    public Task<T> Dispatch<T>(Func<T> test, CancellationToken ct) => session.Dispatch(() =>
    {
        try { return test(); }
        finally { CloseLeft(); }
    }, ct);

    public Task Dispatch(Action test, CancellationToken ct) => Dispatch(() =>
    {
        test();
        return true;
    }, ct);

    void CloseLeft()
    {
        // the newest first: a dialog before the window it is over
        for (var i = open.Count - 1; i >= 0; i--)
        {
            if (!open[i].IsVisible) continue;
            // the app's window only goes to the tray (or asks) when closed
            if (open[i] is MainWindow) open[i].Hide();
            else open[i].Close();
        }
        open.Clear();
    }
}

/// A Host that records the calls it gets.
sealed class FakeHost(string recordingsDir) : IHostApi
{
    public readonly List<string> Calls = [];
    public HostState State = new(RecordingStatus.Idle, null, null, [], null, null, false);
    public AppSettings Settings = new() { Output = { Directory = recordingsDir } };

    public event EventHandler<HostState>? StateChanged;
    public event EventHandler<LevelUpdate>? Levels;
    public event EventHandler<string>? RecordingChanged;
    public event EventHandler<LiveUpdate>? LiveTranscript;

    public string? Self;
    public LiveUpdate? LiveSoFar { get; set; }

    public void Raise(HostState s) { State = s; StateChanged?.Invoke(this, s); }
    public void RaiseChanged(string dir) => RecordingChanged?.Invoke(this, dir);
    public void RaiseLevels(LevelUpdate l) => Levels?.Invoke(this, l);
    public void RaiseLive(LiveUpdate u) => LiveTranscript?.Invoke(this, u);

    public Task<HostHello> HelloAsync(int v, ClientKind client = ClientKind.Tool, CancellationToken ct = default) => Task.FromResult(new HostHello(v, "test", 0));
    public Exception? StateError;
    public Task<HostState> GetStateAsync(CancellationToken ct = default) =>
        StateError is { } e ? Task.FromException<HostState>(e) : Task.FromResult(State);
    public AudioDevices Devices = new([new("mic1", "Microfone (Headset)", true)], [new("out1", "Alto-falantes", true)]);
    public Task<AudioDevices> ListDevicesAsync(CancellationToken ct = default) => Task.FromResult(Devices);
    public Task<IReadOnlyList<AudioAppInfo>> ListAppsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AudioAppInfo>>([new("Microsoft Teams", [10, 11], true, true), new("Spotify", [20], false, false)]);
    public Exception? StartError;
    public Task StartRecordingAsync(StartRecording r, CancellationToken ct = default)
    {
        if (StartError is { } e) return Task.FromException(e);
        Calls.Add($"start {r.MicDeviceId} {r.OutputDeviceId} {r.CaptureSystem}" + (r.ContinueDirectory is { } c ? " continue " + Path.GetFileName(c) : ""));
        return Task.CompletedTask;
    }
    public Task<string?> StopRecordingAsync(CancellationToken ct = default) { Calls.Add("stop"); return Task.FromResult<string?>(null); }
    public Task DiscardRecordingAsync(CancellationToken ct = default) { Calls.Add("discard"); return Task.CompletedTask; }
    public Task SetMicMutedAsync(bool m, CancellationToken ct = default) { Calls.Add($"mute {m}"); return Task.CompletedTask; }
    public Task SetPausedAsync(bool p, CancellationToken ct = default) { Calls.Add($"pause {p}"); return Task.CompletedTask; }
    public Task SetMicGainAsync(float g, CancellationToken ct = default) => Task.CompletedTask;
    public Task AnswerMeetingEndAsync(bool keep, CancellationToken ct = default) { Calls.Add($"meeting-end keep={keep}"); return Task.CompletedTask; }
    public Task DismissErrorAsync(CancellationToken ct = default) { Calls.Add("dismiss-error"); return Task.CompletedTask; }
    public Task EnqueueAsync(string d, CancellationToken ct = default) { Calls.Add("enqueue " + Path.GetFileName(d)); return Task.CompletedTask; }
    public Task CancelJobAsync(CancellationToken ct = default) { Calls.Add("cancel"); return Task.CompletedTask; }
    public readonly List<string> Searches = [];
    public Func<string, Task>? SearchGate;
    public async Task<IReadOnlyList<Witnix.Core.Search.SearchHit>> SearchAsync(string q, bool semantic, CancellationToken ct = default)
    {
        Searches.Add(q);
        if (SearchGate is { } gate) await gate(q);
        return Witnix.Core.Search.TranscriptSearch.Text(Directory.GetDirectories(recordingsDir), q);
    }
    public Task SaveSpeakerNamesAsync(string d, IReadOnlyDictionary<string, string> n, CancellationToken ct = default)
    {
        Calls.Add("names " + string.Join(",", n.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}")));
        return NamesSave?.Invoke() ?? Task.CompletedTask;
    }
    /// What a names save or a correction does before it answers.
    public Func<Task>? NamesSave;
    public Func<string, Task>? SegmentSave;
    public Task EditSegmentAsync(string d, int i, string t, CancellationToken ct = default) { Calls.Add($"edit {i} {t}"); return SegmentSave?.Invoke(t) ?? Task.CompletedTask; }
    public Task EditSegmentsAsync(string d, IReadOnlyList<SegmentEdit> edits, CancellationToken ct = default)
    {
        Calls.Add("edits " + string.Join("; ", edits.Select(e => $"{e.Index} {e.Text}")));
        return SegmentSave?.Invoke(edits[0].Text) ?? Task.CompletedTask;
    }
    /// What a notes save does before it answers (held, fails, writes the file).
    public Func<string, Task>? NotesSave;
    public Task SaveNotesAsync(string d, string n, string? loaded = null, CancellationToken ct = default) { Calls.Add("notes " + n); return NotesSave?.Invoke(n) ?? Task.CompletedTask; }
    public Task AddNotesAsync(string d, string? title, string author, string text, CancellationToken ct = default) { Calls.Add("add notes " + text); return Task.CompletedTask; }
    public IReadOnlyList<AiToolInfo> AiTools = [new("claude-code", "Claude Code")];
    public Task<IReadOnlyList<AiToolInfo>> ListAiToolsAsync(CancellationToken ct = default) => Task.FromResult(AiTools);
    public Exception? PromptError;
    public Task RunPromptAsync(string d, AiPrompt p, CancellationToken ct = default) { Calls.Add($"prompt {p.Id} {Path.GetFileName(d)}"); return PromptError is { } e ? Task.FromException(e) : Task.CompletedTask; }
    public Task CancelPromptAsync(string d, CancellationToken ct = default) { Calls.Add("prompt-cancel " + Path.GetFileName(d)); return Task.CompletedTask; }
    public Task DismissPromptAskAsync(string d, CancellationToken ct = default) { Calls.Add("prompt-dismiss " + Path.GetFileName(d)); return Task.CompletedTask; }
    public long MeetingWindow { get; set; }
    public Task<long> GetMeetingWindowAsync(CancellationToken ct = default) => Task.FromResult(MeetingWindow);
    public Task<string?> GetSelfSpeakerAsync(string d, CancellationToken ct = default) => Task.FromResult(Self);
    public Task<LiveUpdate?> GetLiveTranscriptAsync(CancellationToken ct = default) => Task.FromResult(LiveSoFar);
    public Task SetLiveTranscriptionAsync(bool on, CancellationToken ct = default) { Calls.Add(on ? "live on" : "live off"); return Task.CompletedTask; }
    public Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<VoiceProfileInfo>>([new("Ana", 3), new("Bruno", 1)]);
    public Task DeleteVoiceProfileAsync(string n, CancellationToken ct = default) { Calls.Add("delete-voice " + n); return Task.CompletedTask; }
    public Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StatusCheck>>([new("check.mic", CheckLevel.Ok, "check.value", ["Headset"]), new("check.gpu", CheckLevel.Warning, "check.gpu.none", [])]);
    public Task RenameRecordingAsync(string d, string n, CancellationToken ct = default) { Calls.Add("rename " + n); return Task.CompletedTask; }
    public Task SetTagsAsync(string d, IReadOnlyList<string> t, CancellationToken ct = default) { Calls.Add("tags " + string.Join(",", t)); Tagged.Add((d, t)); return Task.CompletedTask; }
    public List<(string Directory, IReadOnlyList<string> Tags)> Tagged = [];
    public List<string> Deleted = [];
    public Exception? MoveError;
    public int MoveFails;

    /// As the Host: the folder goes to metadata.json and the recording is said to have changed.
    public Task<FolderChange> MoveToFolderAsync(IReadOnlyList<string> dirs, string? folder, CancellationToken ct = default)
    {
        Calls.Add($"move {folder ?? "-"} {string.Join(",", dirs.Select(Path.GetFileName))}");
        if (MoveError is { } e) return Task.FromException<FolderChange>(e);
        var moved = dirs.Skip(MoveFails).Select(d => new FolderMove(d, SetFolder(d, folder))).ToList();
        return Task.FromResult(new FolderChange(folder, moved, [], MoveFails));
    }

    public Exception? FolderError;

    /// As the Host: the folder goes to folders.json.
    public Task<string> CreateFolderAsync(string folder, CancellationToken ct = default)
    {
        Calls.Add("create " + folder);
        if (FolderError is { } e) return Task.FromException<string>(e);
        var path = Path.Combine(Settings.Output.Directory, FolderList.FileName);
        var listed = (FolderList.TryRead(Settings.Output.Directory) ?? []).Select(f => f.ToString()).Append(folder).Distinct();
        File.WriteAllText(path, $$"""{"folders":{{System.Text.Json.JsonSerializer.Serialize(listed)}}}""");
        return Task.FromResult(folder);
    }

    /// What the next rename, move or removal answers instead of doing it.
    public Queue<FolderTreeChange> TreeAnswers = new();

    public Task<FolderTreeChange> RelocateFolderAsync(string folder, string destination, bool merge, CancellationToken ct = default)
    {
        Calls.Add($"relocate {folder} > {destination}{(merge ? " merge" : "")}");
        if (FolderError is { } e) return Task.FromException<FolderTreeChange>(e);
        if (TreeAnswers.TryDequeue(out var answer)) return Task.FromResult(answer);
        var (from, to) = (FolderPath.Parse(folder)!, FolderPath.Parse(destination)!);
        if (!merge && !from.Equals(to) && AllFolders().Contains(to)) return Task.FromResult(new FolderTreeChange(FolderOutcome.Exists, [], [], []));
        return Task.FromResult(Reshape(from, to));
    }

    public Task<FolderTreeChange> RemoveFolderAsync(string folder, CancellationToken ct = default)
    {
        Calls.Add("remove " + folder);
        if (TreeAnswers.TryDequeue(out var answer)) return Task.FromResult(answer);
        var from = FolderPath.Parse(folder)!;
        return Task.FromResult(Reshape(from, from.Parent));
    }

    public Queue<FolderUndo> UndoAnswers = new();

    public Task<FolderUndo> UndoFolderChangeAsync(FolderTreeChange change, CancellationToken ct = default)
    {
        Calls.Add("undo-folder");
        if (UndoAnswers.TryDequeue(out var answer)) return Task.FromResult(answer);
        foreach (var m in change.Moved) SetFolder(m.RecordingDirectory, m.PreviousFolder);
        ListFolders(Listed().Except(change.AddedFolders).Concat(change.RemovedFolders));
        return Task.FromResult(new FolderUndo(0));
    }

    IEnumerable<string> Listed() => (FolderList.TryRead(Settings.Output.Directory) ?? []).Select(f => f.ToString());

    IEnumerable<FolderPath> AllFolders() => FolderPath.Union(Listed().Select(f => FolderPath.Parse(f)!),
        Directory.GetDirectories(Settings.Output.Directory, RecordingFolder.Prefix + "*")
            .Select(d => new RecordingFolder(d).ReadMetadata()?.Folder).OfType<FolderPath>());

    void ListFolders(IEnumerable<string> folders) => File.WriteAllText(Path.Combine(Settings.Output.Directory, FolderList.FileName),
        $$"""{"folders":{{System.Text.Json.JsonSerializer.Serialize(folders.Distinct())}}}""");

    /// As the Host, roughly: the prefix is rewritten in the recordings and in the list.
    FolderTreeChange Reshape(FolderPath from, FolderPath? to)
    {
        var before = Listed().ToList();
        var after = before.Select(f => FolderPath.Parse(f)!).Select(f => f.IsIn(from) ? f.Rebase(from, to).Path : f)
            .Append(to).Append(from.Parent).OfType<FolderPath>().Select(f => f.ToString()).Distinct().ToList();
        ListFolders(after);
        var moved = new List<FolderTreeMove>();
        foreach (var dir in Directory.GetDirectories(Settings.Output.Directory, RecordingFolder.Prefix + "*"))
        {
            if (new RecordingFolder(dir).ReadMetadata()?.Folder is not { } folder || !folder.IsIn(from)) continue;
            var target = folder.Rebase(from, to).Path?.ToString();
            moved.Add(new FolderTreeMove(dir, SetFolder(dir, target), target));
        }
        return new FolderTreeChange(FolderOutcome.Done, moved, [.. after.Except(before)], [.. before.Except(after)]);
    }

    public Task<int> UndoMoveAsync(FolderChange change, CancellationToken ct = default)
    {
        Calls.Add($"undo {change.Folder ?? "-"}");
        foreach (var m in change.Moved) SetFolder(m.RecordingDirectory, m.PreviousFolder);
        return Task.FromResult(0);
    }

    string? SetFolder(string dir, string? folder)
    {
        var rec = new RecordingFolder(dir);
        var meta = rec.ReadMetadata()!;
        var had = (string?)meta.Node["folder"];
        if (folder is null) meta.Node.Remove("folder");
        else meta.Node["folder"] = folder;
        rec.WriteMetadata(meta);
        RaiseChanged(dir);
        return had;
    }

    public Exception? DeleteError;
    public DeleteResult Deletion = new([], []);
    public Task<DeleteResult> DeleteRecordingsAsync(IReadOnlyList<string> d, CancellationToken ct = default) { Calls.Add("delete"); Deleted.AddRange(d); return DeleteError is { } e ? Task.FromException<DeleteResult>(e) : Task.FromResult(Deletion); }
    public Task<DeleteResult> DeletePermanentlyAsync(IReadOnlyList<string> d, CancellationToken ct = default) { Calls.Add("delete-permanently " + string.Join(",", d.Select(Path.GetFileName))); return Task.FromResult(new DeleteResult([], [])); }
    public DeleteResult AudioDeletion = new([], []);
    public Task<DeleteResult> DeleteAudioAsync(IReadOnlyList<string> d, CancellationToken ct = default) { Calls.Add("delete-audio " + string.Join(",", d.Select(Path.GetFileName))); return Task.FromResult(AudioDeletion); }
    public Task<DeleteResult> DeleteAudioPermanentlyAsync(IReadOnlyList<string> d, CancellationToken ct = default) { Calls.Add("delete-audio-permanently " + string.Join(",", d.Select(Path.GetFileName))); return Task.FromResult(new DeleteResult([], [])); }
    public Task<AppSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(Settings);
    public Exception? SaveFails;
    public Task SaveSettingsAsync(AppSettings s, CancellationToken ct = default) { if (SaveFails is { } e) return Task.FromException(e); Settings = s; Calls.Add("settings"); return Task.CompletedTask; }
    public bool HasToken = true;
    public TokenCheck Check = TokenCheck.Ok;
    public Task<bool> HasHuggingFaceTokenAsync(CancellationToken ct = default) => Task.FromResult(HasToken);
    public Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct = default)
    {
        Calls.Add("check " + (token ?? "saved"));
        return Task.FromResult(Check);
    }
    public Task SetHuggingFaceTokenAsync(string? t, CancellationToken ct = default) { Calls.Add("token"); return Task.CompletedTask; }
    public int Shutdowns;
    public Task ShutdownAsync(CancellationToken ct = default) { Shutdowns++; return Task.CompletedTask; }

    public event EventHandler<WorkerProgress>? ModelsProgress;
    public ModelsStatus Models = new([new("whisper", false, 1_500_000_000, false), new("vad", true, 1_000_000, false),
        new("segmentation", false, 6_000_000, false), new("embedder", false, 27_000_000, false), new("plda", false, 0, true)]);
    public AudioTest AudioResult = new(0.3f, null, 0, null);
    public Task<ModelsStatus> GetModelsStatusAsync(CancellationToken ct = default) => Task.FromResult(Models);
    public Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct = default)
    {
        Calls.Add("download");
        ModelsProgress?.Invoke(this, new WorkerProgress(WorkerStage.Download, 750_000_000, 1_500_000_000, "whisper"));
        Models = new([.. Models.Models.Select(m => m with { Present = true })]);
        return Task.FromResult(Models);
    }
    public Task<AudioTest> TestAudioAsync(string? mic, string? output, CancellationToken ct = default)
    {
        Calls.Add($"test {mic} {output}");
        return Task.FromResult(AudioResult);
    }
}

/// An audio output that notes what it is asked; the test moves the time.
sealed class FakePlayer : IAudioPlayer
{
    public readonly List<string> Calls = [];
    public event Action? Ended;
    public double Position { get; set; }
    public double Speed { get; set; } = 1;

    public void Release() => Calls.Add("release");

    public void Play(string path, double fromSeconds)
    {
        Calls.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"play {Path.GetFileName(path)} {fromSeconds:0.0} {Speed:0.##}x"));
        Position = fromSeconds;
    }

    public void Pause() => Calls.Add("pause");
    public void End() => Ended?.Invoke();
}

/// Where the settings window saves, as the main window would through the Host.
sealed class FakeSettingsStore : ISettingsStore
{
    public AppSettings Current { get; set; } = new();
    public readonly List<string> Calls = [];
    public TokenCheck Check = TokenCheck.Ok;
    public readonly List<VoiceProfileInfo> Profiles = [new("Ana Souza", 3), new("Bruno", 1)];

    public Task SaveAsync(AppSettings settings)
    {
        Current = settings;
        Calls.Add("save");
        return Task.CompletedTask;
    }

    public Task SaveTokenAsync(string? token)
    {
        Calls.Add("token " + (token ?? "removed"));
        return Task.CompletedTask;
    }

    public Task<TokenCheck> CheckTokenAsync(string? token)
    {
        Calls.Add("check " + (token ?? "saved"));
        return Task.FromResult(Check);
    }

    public Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync() => Task.FromResult<IReadOnlyList<VoiceProfileInfo>>(Profiles.ToList());

    public IReadOnlyList<AiToolInfo> Tools = [new("claude-code", "Claude Code")];
    public Task<IReadOnlyList<AiToolInfo>> ListAiToolsAsync() => Task.FromResult(Tools);

    public Exception? DeleteFails;

    public Task DeleteVoiceProfileAsync(string name)
    {
        if (DeleteFails is { } e) return Task.FromException(e);
        Profiles.RemoveAll(p => p.Name == name);
        Calls.Add("delete " + name);
        return Task.CompletedTask;
    }

    public List<StorageRecording> Storage = [];
    public int StorageReads;
    public DeleteResult Deletion = new([], []);

    public Task<IReadOnlyList<StorageRecording>> ListStorageAsync()
    {
        StorageReads++;
        return Task.FromResult<IReadOnlyList<StorageRecording>>(Storage.ToList());
    }

    public Task<DeleteResult> DeleteStorageAsync(IReadOnlyList<string> directories, bool audioOnly, bool forGood)
    {
        if (DeleteFails is { } e) return Task.FromException<DeleteResult>(e);
        Calls.Add($"storage {(audioOnly ? "audio" : "all")} {string.Join(",", directories.Select(Path.GetFileName))}{(forGood ? " for good" : "")}");
        return Task.FromResult(forGood ? new DeleteResult([], []) : Deletion);
    }

    public Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync() => Task.FromResult<IReadOnlyList<StatusCheck>>(
        [new("check.mic", CheckLevel.Ok, "check.value", ["Microfone USB"]), new("check.gpu", CheckLevel.Warning, "check.gpu.none", [])]);
}

public class MainWindowTests : IDisposable
{
    static readonly UiDispatcher Session = UiSession.Instance;
    readonly string root = Directory.CreateTempSubdirectory("tt-ui-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    string MakeRecording(string name, DateTime started, string? title, bool transcript, params string[] tags)
    {
        var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(root, name)).FullName);
        var meta = RecordingMetadata.Start(rec, started);
        meta.Stop(started.AddMinutes(42), 42 * 60 + 7, new Dictionary<string, string>());
        meta.Name = title;
        meta.Tags = tags;
        rec.WriteMetadata(meta);
        if (transcript)
        {
            WriteSpeech(rec.PathOf("combined_audio.wav"), 36);
            var t = Transcript.Create("pt", 2527);
            t.Add(0.5, 6.2, "Bom dia, pessoal. Vamos começar pela revisão da sprint?", "SPEAKER_00");
            t.Add(6.4, 14.9, "Bom dia! Do meu lado, terminei a integração do checkout e subi o PR ontem à noite.", "SPEAKER_01");
            t.Add(15.2, 19.8, "Ótimo. Alguém viu o alerta de latência no catálogo?", "SPEAKER_00");
            t.Add(20.1, 31.0, "Vi sim, era o cache expirando junto. Já ajustei o TTL com um jitter de dez por cento.", "SPEAKER_02");
            t.Add(31.5, 35.0, "Perfeito, obrigado.", "SPEAKER_00");
            rec.WriteSpeakerNames(new Dictionary<string, string> { ["SPEAKER_00"] = "Ana", ["SPEAKER_01"] = "Bruno" });
            rec.SaveTranscript(t);
        }
        return rec.Directory;
    }

    /// Something like speech for the player: a low tone whose loudness comes and goes.
    static void WriteSpeech(string path, double seconds)
    {
        const int rate = 16000;
        var n = (int)(seconds * rate);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8);
        w.Write(36 + n * 2);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(n * 2);
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / rate;
            var loudness = Math.Abs(Math.Sin(t * 1.7)) * (0.3 + 0.7 * Math.Abs(Math.Sin(t * 0.31)));
            w.Write((short)(loudness * 12000 * Math.Sin(2 * Math.PI * 180 * t)));
        }
    }

    async Task<(MainWindow Window, MainViewModel Vm, FakeHost Host)> OpenAsync(string? self = null, IAudioPlayer? player = null, FakeHost? withHost = null)
    {
        MakeRecording("recording_20261021_090000", new DateTime(2026, 10, 21, 9, 0, 0), null, transcript: false, "1-on-1");
        MakeRecording("recording_20261023_100000", new DateTime(2026, 10, 23, 10, 0, 0), "Daily do time", transcript: true, "Produto");
        Tr.Instance.Use("pt-BR"); // the tests read Portuguese texts
        var host = withHost ?? new FakeHost(root) { Self = self };
        var vm = new MainViewModel(host, a => Dispatcher.UIThread.Post(a), player);
        await vm.LoadAsync();
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        await WaveformAsync(vm.Selected);
        return (window, vm, host);
    }

    /// The waveform is read in the background.
    static async Task WaveformAsync(RecordingViewModel? rec)
    {
        for (var i = 0; i < 200 && rec is { Player: { HasAudio: true, Peaks: null } }; i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public Task Shows_the_newest_recording_with_speakers_and_transcript() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        host.Raise(host.State with { CurrentJob = new JobState(Path.Combine(root, "recording_20261021_090000"), JobStages.Transcribing, 3, 7, "GPU"), QueuedJobs = [Path.Combine(root, "recording_20261021_090000")] });
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, vm.Recordings.Count);
        Assert.Equal("Daily do time", vm.SelectedItem!.Title);
        Assert.Equal(["SPEAKER_00", "SPEAKER_01", "SPEAKER_02"], vm.Selected!.Speakers.Select(s => s.Label));
        Assert.Equal("Ana", vm.Selected.Segments[0].SpeakerName);
        Assert.Equal("Pessoa 3", vm.Selected.Segments[3].SpeakerName);
        Assert.Equal("P3", vm.Selected.Segments[3].Initials);
        Assert.Equal("Processando", vm.Recordings[1].Status);
        Assert.Equal("Gravação das 09:00", vm.Recordings[1].Title);
        Assert.Equal("42 min", vm.Recordings[1].Subtitle);
        Assert.Equal("10:00 · 42 min", vm.Recordings[0].Subtitle);
        Assert.Equal("Transcrevendo 3/7 · GPU", vm.JobText);
        window.Close();
    });

    [Fact]
    public Task What_is_being_processed_is_said_and_cancelled_in_its_own_conversation() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var job = vm.Recordings[1]; // no transcript yet; the open one has its people
        T Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        void Process(RecordingItem item)
        {
            host.Raise(host.State with { CurrentJob = new JobState(item.Directory, JobStages.Transcribing, 3, 7, "GPU"), QueuedJobs = [item.Directory] });
            Dispatcher.UIThread.RunJobs();
        }

        Process(job);
        Assert.False(Named<Button>("CancelJob").IsEffectivelyVisible); // it is about another
        vm.ShowRunningCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(job, vm.SelectedItem);
        Assert.True(Named<Button>("CancelJob").IsEffectivelyVisible);
        Assert.False(Named<StackPanel>("JobAgain").IsEffectivelyVisible); // said beside the stage
        Screenshot(window, "job-first-time");

        // made again: the people stay, and how far it is goes beside the cancel
        vm.SelectedItem = vm.Recordings[0];
        Process(vm.Recordings[0]);
        Assert.True(vm.Selected!.ShowVoices);
        var again = Named<StackPanel>("JobAgain");
        Assert.True(again.IsEffectivelyVisible);
        Assert.Equal("42%", again.Children.OfType<TextBlock>().Single().Text);
        Assert.Equal("Transcrevendo 3/7 · GPU", ToolTip.GetTip(again));
        Screenshot(window, "job-again");

        var cancel = Named<Button>("CancelJob");
        Assert.True(cancel.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("cancel", host.Calls[^1]);
        host.Raise(host.State with { CurrentJob = null, QueuedJobs = [] });
        Dispatcher.UIThread.RunJobs();
        Assert.False(cancel.IsEffectivelyVisible);
        window.Close();
    });

    static AudioEndpoint Mic(string id, bool isDefault = false) => new(id, "Microfone " + id, isDefault);
    static AudioEndpoint Out(string id, bool isDefault = false) => new(id, "Saída " + id, isDefault);

    /// The devices now, and the three seconds until the app looks at them.
    static void Connected(MainViewModel vm, FakeHost host, AudioEndpoint[] mics, AudioEndpoint[] outputs)
    {
        host.Devices = new(mics, outputs);
        for (var i = 0; i < 3; i++) vm.Tick();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task A_headset_connected_after_the_app_opened_shows_beside_the_record_button() => Ui(async () =>
    {
        var host = new FakeHost(root) { Devices = new([Mic("mesa", true)], [Out("caixa", true)]) };
        var (window, vm, _) = await OpenAsync(withHost: host);
        // the panel open, as the lists are bound to its boxes
        var opener = window.GetVisualDescendants().OfType<Button>().Single(b => b.Flyout is Flyout { Content: StackPanel { Width: 360 } });
        opener.Flyout!.ShowAt(opener);
        Dispatcher.UIThread.RunJobs();
        var boxes = ((StackPanel)((Flyout)opener.Flyout).Content!).GetVisualDescendants().OfType<ComboBox>().ToList();
        Assert.Equal(Mic("mesa", true), boxes[0].SelectedItem);

        // Windows makes the headset the default, for the sound and for the microphone
        Connected(vm, host, [Mic("mesa"), Mic("fone", true)], [Out("caixa"), Out("fone", true)]);

        Assert.Equal(["mesa", "fone"], vm.Microphones.Select(m => m.Id));
        Assert.Equal(["", "mesa", "fone"], vm.SecondMicrophones.Select(m => m.Id));
        Assert.Equal(2, boxes[0].ItemCount);
        Assert.Equal("mesa", vm.Microphone?.Id); // the user's choice
        Assert.Equal(vm.Microphone, boxes[0].SelectedItem);
        Assert.Equal("fone", vm.Output?.Id); // the sound goes there now
        window.Close();
    });

    [Fact]
    public Task An_unplugged_microphone_is_selected_again_when_it_is_back_unless_another_was_chosen() => Ui(async () =>
    {
        var host = new FakeHost(root) { Devices = new([Mic("mesa", true), Mic("fone"), Mic("webcam")], [Out("caixa", true), Out("fone")]) };
        host.Settings.Audio.LastMic = "Microfone fone";
        var (window, vm, _) = await OpenAsync(withHost: host);
        vm.Output = vm.Outputs[1];
        vm.Microphone2 = vm.SecondMicrophones.Single(m => m.Id == "webcam");
        var all = host.Devices;

        Connected(vm, host, [Mic("mesa", true), Mic("webcam")], [Out("caixa", true)]);
        Assert.Equal(("mesa", "webcam", "caixa"), (vm.Microphone?.Id, vm.Microphone2?.Id, vm.Output?.Id));
        Connected(vm, host, [.. all.Microphones], [.. all.Outputs]);
        Assert.Equal(("fone", "webcam"), (vm.Microphone?.Id, vm.Microphone2?.Id));

        Connected(vm, host, [Mic("mesa", true), Mic("webcam")], [Out("caixa", true)]);
        vm.Microphone = vm.Microphones.Single(m => m.Id == "webcam");
        Connected(vm, host, [.. all.Microphones], [.. all.Outputs]);
        Assert.Equal("webcam", vm.Microphone?.Id);
        window.Close();
    });

    [Fact]
    public Task Record_uses_what_was_connected_a_moment_before_and_a_recording_keeps_its_devices() => Ui(async () =>
    {
        var host = new FakeHost(root) { Devices = new([Mic("mesa", true)], [Out("caixa", true)]) };
        var (window, vm, _) = await OpenAsync(withHost: host);
        host.Devices = new([Mic("fone", true)], [Out("fone", true)]);
        await vm.ToggleRecordCommand.ExecuteAsync(null);
        Assert.Contains("start fone fone True", host.Calls);

        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingMic = Mic("fone", true), RecordingOutput = Out("fone", true) });
        Dispatcher.UIThread.RunJobs();
        Connected(vm, host, [Mic("mesa", true)], [Out("caixa", true)]);
        Assert.Equal(("fone", "fone"), (vm.Microphone?.Id, vm.Output?.Id));
        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingMic = null, RecordingOutput = null });
        Dispatcher.UIThread.RunJobs();
        Connected(vm, host, [Mic("mesa", true)], [Out("caixa", true)]);
        Assert.Equal(("mesa", "caixa"), (vm.Microphone?.Id, vm.Output?.Id));
        window.Close();
    });

    [Fact]
    public Task A_failed_job_is_said_with_the_meetings_name_and_once_closed_does_not_come_back() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var problem = new JobProblem(vm.Recordings[0].Directory, JobErrors.Stuck, "The Worker made no progress for 10 minutes");
        host.Raise(host.State with { JobProblem = problem });
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("“Daily do time” não foi transcrita", vm.Error);
        Assert.DoesNotContain("Worker", vm.Error);

        await vm.DismissErrorCommand.ExecuteAsync(null);
        Assert.Contains("dismiss-error", host.Calls);
        host.Raise(host.State with { QueuedJobs = [vm.Recordings[1].Directory] }); // the Host has not forgotten it yet
        Dispatcher.UIThread.RunJobs();
        Assert.Null(vm.Error);

        // transcribed again, and wrong again
        host.Raise(host.State with { JobProblem = null });
        host.Raise(host.State with { JobProblem = problem });
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(vm.Error);
        window.Close();
    });

    [Fact]
    public Task Every_job_error_has_its_words() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        foreach (var code in typeof(JobErrors).GetFields().Select(f => (string)f.GetRawConstantValue()!))
        {
            host.Raise(host.State with { JobProblem = new JobProblem(vm.Recordings[0].Directory, code, "why") });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Tr.Format("job.error." + code, "Daily do time", "why"), vm.Error);
            Assert.StartsWith("“Daily do time”", vm.Error);
        }
        window.Close();
    });

    [Theory]
    [InlineData(HostErrors.AudioRefused, "error.record_refused")]
    [InlineData(-32000, "error.record")]
    public Task A_failed_start_is_explained(int code, string text) => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        host.StartError = new StreamJsonRpc.RemoteInvocationException("Mic: Core Audio error 0x80070057", code, errorData: null);
        await vm.ToggleRecordCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Format(text, "Mic: Core Audio error 0x80070057"), vm.Error);
        Assert.NotEqual(text, Tr.Get(text));
        window.Close();
    });

    [Fact]
    public Task Editing_a_line_saves_it_when_the_box_loses_focus() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var seg = vm.Selected!.Segments[1];
        seg.Text = "Bom dia! Terminei a integração do checkout.";
        await seg.CommitCommand.ExecuteAsync(null);
        await seg.CommitCommand.ExecuteAsync(null); // unchanged: no second save
        Assert.Equal(["edit 1 Bom dia! Terminei a integração do checkout."], host.Calls);
        window.Close();
    });

    [Fact]
    public Task Naming_a_speaker_saves_all_names_after_typing_stops() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var speaker = vm.Selected!.Speakers[2];
        speaker.Name = "C";
        speaker.Name = "Célia";
        for (var i = 0; i < 100 && host.Calls.Count == 0; i++)
        {
            await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(["names SPEAKER_00=Ana,SPEAKER_01=Bruno,SPEAKER_02=Célia"], host.Calls);
        window.Close();
    });

    [Fact]
    public Task Record_starts_with_the_chosen_devices_and_stop_stops() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        await vm.ToggleRecordCommand.ExecuteAsync(null);
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-75) });
        Dispatcher.UIThread.RunJobs();
        vm.Tick();
        Assert.Equal("Parar", vm.RecordButtonText);
        Assert.Equal("01:15", vm.Elapsed);

        // paused: the time stands still, less what was paused before
        await vm.TogglePauseCommand.ExecuteAsync(null);
        host.Raise(host.State with { PausedAtUtc = DateTime.UtcNow.AddSeconds(-20), PausedSeconds = 30 });
        Dispatcher.UIThread.RunJobs();
        vm.Tick();
        Assert.True(vm.IsPaused);
        Assert.False(vm.IsCapturing);
        Assert.Equal("00:25", vm.Elapsed); // 75 s since the start, 30 + 20 of them paused
        await vm.TogglePauseCommand.ExecuteAsync(null);
        host.Raise(host.State with { PausedAtUtc = null, PausedSeconds = 50 });
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsPaused);

        await vm.ToggleRecordCommand.ExecuteAsync(null);
        Assert.Equal(["start mic1 out1 True", "settings", "pause True", "pause False", "stop"], host.Calls);
        window.Close();
    });

    [Fact]
    public Task Meeting_end_opens_a_prompt_with_a_countdown_and_answers_the_host() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingStartedUtc = DateTime.UtcNow,
            MeetingEnd = new MeetingEndPrompt(["Microsoft Teams"], DateTime.UtcNow.AddSeconds(45)) });
        Dispatcher.UIThread.RunJobs();

        Assert.StartsWith("A reunião do Microsoft Teams parece ter acabado. A gravação para sozinha em 4", vm.MeetingEndText);
        await vm.KeepRecordingCommand.ExecuteAsync(null);
        Assert.Contains("meeting-end keep=True", host.Calls);

        host.Raise(host.State with { MeetingEnd = null });
        Dispatcher.UIThread.RunJobs();
        Assert.Null(vm.MeetingEnd);
        window.Close();
    });

    [Fact]
    public Task Search_lists_hits_and_opens_the_recording_at_the_segment() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        vm.SelectedItem = vm.Recordings[1];
        vm.SearchText = "catalogo"; // no accent: still finds "catálogo"
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.True(vm.ShowingResults);
        var hit = Assert.Single(vm.SearchResults);
        Assert.Equal("Daily do time", hit.RecordingTitle);
        var segment = vm.Open(Assert.Single(hit.Hits));
        Assert.Equal("Daily do time", vm.SelectedItem!.Title);
        Assert.Equal(2, segment!.Index);
        vm.ClearSearchCommand.Execute(null);
        Assert.False(vm.ShowingResults);
        window.Close();
    });

    [Fact]
    public Task Replace_all_then_undo_and_redo_go_through_the_host() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;
        rec.FindText = "bom dia";
        rec.ReplaceText = "Olá";
        await rec.ReplaceAllCommand.ExecuteAsync(null);
        Assert.Equal("2 trechos alterados", rec.FindStatus);
        Assert.StartsWith("Olá, pessoal", rec.Segments[0].Text);

        await rec.UndoCommand.ExecuteAsync(null);
        Assert.StartsWith("Bom dia! Do meu lado", rec.Segments[1].Text);
        await rec.RedoCommand.ExecuteAsync(null);
        Assert.StartsWith("Olá! Do meu lado", rec.Segments[1].Text);
        Assert.Single(host.Calls, c => c.StartsWith("edits ")); // replace all: one call
        Assert.Equal(2, host.Calls.Count(c => c.StartsWith("edit "))); // undo and redo: one segment each
        window.Close();
    });

    [Fact]
    public Task Notes_save_and_export_has_names() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;
        rec.Notes = "[10:05] decidir o TTL";
        await rec.SaveNotesCommand.ExecuteAsync(null);
        await rec.SaveNotesCommand.ExecuteAsync(null); // unchanged: saved once
        Assert.Equal(["notes [10:05] decidir o TTL"], host.Calls);
        Assert.StartsWith("[00:00:00 -> 00:00:06] [Ana] Bom dia", rec.ExportText());
        window.Close();
    });

    [Fact]
    public Task A_speaker_label_jumps_to_their_next_turn() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var rec = vm.Selected!;
        Assert.Equal(2, rec.NextTurn("SPEAKER_00", 0)!.Index);
        Assert.Equal(4, rec.NextTurn("SPEAKER_00", 2)!.Index);
        Assert.Equal(0, rec.NextTurn("SPEAKER_00", 4)!.Index); // wraps around
        Assert.Equal(3, rec.NextTurn("SPEAKER_02", -1)!.Index);
        window.Close();
    });

    /// Runs an async test body on the UI thread and waits for all of it.
    static Task Ui(Func<Task> body) => Session.Dispatch(async () =>
    {
        await body();
        return true;
    }, TestContext.Current.CancellationToken);

    static void Screenshot(Window window, string name)
    {
        var dir = Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS");
        if (dir is null) return;
        Dispatcher.UIThread.RunJobs();
        var shot = window.CaptureRenderedFrame();
        Assert.NotNull(shot);
#pragma warning disable CS0618 // the encoder-options overload adds nothing for a test screenshot
        shot.Save(Path.Combine(dir, name + ".png"));
#pragma warning restore CS0618
    }

    [Fact]
    public Task Me_is_marked_and_each_turn_is_a_card() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync(self: "SPEAKER_01");
        var rec = vm.Selected!;
        await Task.Yield();
        Dispatcher.UIThread.RunJobs();
        Assert.True(rec.Segments[1].IsMe);
        Assert.False(rec.Segments[0].IsMe);
        Assert.True(rec.Speakers.Single(s => s.Label == "SPEAKER_01").IsMe);
        Assert.Equal(["AN", "BR", "AN", "P3", "AN"], rec.Segments.Select(s => s.Initials));
        Assert.Equal("sexta-feira, 23 de outubro de 2026 · 10:00 · 42 min · 3 pessoas", rec.Details);
        Assert.All(rec.Segments, s => Assert.True(s.StartsTurn && s.EndsTurn)); // every segment changes speaker here
        Assert.Equal("sexta-feira, 23 de outubro de 2026", rec.DateText);
        Assert.Equal("10:00 · 42 min", rec.TimeText);
        Assert.Equal("", rec.Item!.Status); // what is as it should be takes no badge
        Assert.Equal(["Produto"], rec.Tags.Select(t => t.Name));
        Assert.True(rec.Player.HasAudio);
        Assert.NotNull(rec.Player.Peaks);
        Assert.Equal(36, rec.Player.Duration, 1);

        foreach (var theme in new[] { ThemeChoice.Dracula, ThemeChoice.Hero })
        {
            Themes.Apply(theme);
            Dispatcher.UIThread.RunJobs();
            Screenshot(window, "conversation-" + theme.ToString().ToLowerInvariant());
        }
        Themes.Apply(ThemeChoice.Dracula);
        window.Close();
    });

    [Fact]
    public Task Placeholders_are_not_faded_below_their_contrast() => Ui(async () =>
    {
        var (window, _, _) = await OpenAsync();
        var placeholders = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "PART_Placeholder").ToList();
        Assert.NotEmpty(placeholders);
        Assert.All(placeholders, t => Assert.Equal(1, t.Opacity));
        window.Close();
    });

    [Fact]
    public Task The_menus_icons_exist_and_draw() => Ui(async () =>
    {
        var (window, _, _) = await OpenAsync();
        foreach (var name in new[] { "search", "undo", "redo", "export", "copy", "folder", "trash", "recordings", "record", "stop", "pause", "play", "power" })
        {
            Assert.NotNull(Theming.Themes.Icon(name));
            var bitmap = MenuIcons.Render(name, Avalonia.Media.Brushes.Black);
            var pixels = new byte[32 * 32 * 4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bitmap.CopyPixels(new PixelRect(0, 0, 32, 32), handle.AddrOfPinnedObject(), pixels.Length, 32 * 4); }
            finally { handle.Free(); }
            Assert.Contains(pixels.Where((_, i) => i % 4 == 3), a => a > 0); // something is drawn
        }
        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is { } dir)
        {
            // a sheet of the menu icons, at 4x, for a look at the drawing
            var names = new[] { "search", "undo", "redo", "export", "copy", "folder", "trash", "recordings", "record", "stop", "pause", "play", "power" };
            var sheet = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(names.Length * 136 + 8, 144), new Vector(96, 96));
            using (var ctx = sheet.CreateDrawingContext())
            {
                ctx.DrawRectangle(Theming.Themes.Brush("SurfaceLow"), null, new Rect(0, 0, sheet.PixelSize.Width, sheet.PixelSize.Height));
                for (var i = 0; i < names.Length; i++)
                    ctx.DrawImage(MenuIcons.Render(names[i], Theming.Themes.Brush("Text"), 128), new Rect(0, 0, 128, 128), new Rect(8 + i * 136, 8, 128, 128));
            }
#pragma warning disable CS0618 // as the other screenshots
            sheet.Save(Path.Combine(dir, "menu-icons.png"));
#pragma warning restore CS0618
        }
        window.Close();
    });

    [Fact]
    public Task Deleting_a_recording_lets_go_of_its_audio_first_and_a_failure_is_shown_not_thrown() => Ui(async () =>
    {
        var output = new FakePlayer();
        var (window, vm, host) = await OpenAsync(player: output);
        vm.Selected!.Segments[0].PlayCommand.Execute(null); // the player now holds the audio

        host.DeleteError = new IOException("in use");
        await vm.DeleteAsync([vm.SelectedItem!]);

        Assert.Equal("release", output.Calls[^1]);
        Assert.Contains("in use", vm.Error);
        window.Close();
    });

    [Fact]
    public Task What_cannot_be_recycled_is_deleted_only_when_asked_for_and_failures_are_shown() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var item = vm.SelectedItem!;
        host.Deletion = new([item.Directory], ["recording_x: in use"]);

        var left = await vm.DeleteAsync([item]);

        Assert.Equal([item], left);
        Assert.Contains("recording_x: in use", vm.Error);
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("delete-permanently"));

        await vm.DeletePermanentlyAsync(left);
        Assert.Contains("delete-permanently " + Path.GetFileName(item.Directory), host.Calls);
        window.Close();
    });

    [Fact]
    public Task A_recording_restored_to_the_folder_comes_back_when_the_window_is_looked_at_again() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var dir = vm.SelectedItem!.Directory;
        var count = vm.Recordings.Count;
        Directory.Move(dir, Path.Combine(Path.GetDirectoryName(dir)!, "away"));
        await vm.ReloadIfFoldersChangedAsync();
        Assert.Equal(count - 1, vm.Recordings.Count);

        Directory.Move(Path.Combine(Path.GetDirectoryName(dir)!, "away"), dir);
        await vm.ReloadIfFoldersChangedAsync();
        Assert.Equal(count, vm.Recordings.Count);
        window.Close();
    });

    [Fact]
    public Task The_player_plays_from_a_line_follows_the_audio_and_changes_speed() => Ui(async () =>
    {
        var output = new FakePlayer();
        var (window, vm, _) = await OpenAsync(player: output);
        var rec = vm.Selected!;
        var p = rec.Player;

        rec.Segments[3].PlayCommand.Execute(null);
        Assert.Equal("play combined_audio.wav 20.1 1x", output.Calls[^1]);
        Assert.True(p.IsPlaying);
        Assert.True(rec.Segments[3].IsCurrent && rec.Segments[3].IsPlaying);

        output.Position = 32;
        p.Tick();
        Assert.True(rec.Segments[4].IsCurrent);
        Assert.False(rec.Segments[3].IsCurrent);
        Assert.Equal("00:32", p.PositionText);

        p.SpeedOptions[2].ChooseCommand.Execute(null);
        Assert.Equal(1.5, output.Speed);
        Assert.True(p.SpeedOptions[2].IsActive);
        Assert.False(p.SpeedOptions[0].IsActive);

        rec.Segments[4].PlayCommand.Execute(null); // the line playing: pauses
        Assert.Equal("pause", output.Calls[^1]);
        Assert.False(p.IsPlaying);

        p.SeekCommand.Execute(0.5); // paused: only moves the playhead
        Assert.Equal(18, p.Position, 1);
        Assert.True(rec.Segments[2].IsCurrent);
        p.ForwardCommand.Execute(null);
        Assert.Equal(33, p.Position, 1);

        p.PlayPauseCommand.Execute(null);
        Assert.Equal("play combined_audio.wav 33.0 1.5x", output.Calls[^1]);
        output.End();
        Assert.False(p.IsPlaying);
        Assert.Equal(p.Duration, p.Position);

        p.SpeedOptions[0].ChooseCommand.Execute(null); // the speed carries over to other recordings
        window.Close();
    });

    [Fact]
    public Task Until_it_has_loaded_the_window_shows_a_skeleton() => Ui(async () =>
    {
        var (window, _, _) = await OpenAsync();
        Assert.False(window.FindControl<Grid>("Loading")!.IsVisible); // built with its data: loaded
        Assert.True(window.FindControl<Grid>("Body")!.IsVisible);

        window.FindControl<Grid>("Loading")!.IsVisible = true; // as the real window starts
        window.FindControl<Grid>("Body")!.IsVisible = window.FindControl<Grid>("TopSearch")!.IsVisible = window.FindControl<StackPanel>("TopTools")!.IsVisible = false;
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "loading");
        window.Close();
    });

    [Fact]
    public Task A_meeting_continued_after_a_break_shows_its_parts() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;
        // the daily, paused for 12 minutes after 20 s and continued for 16 s
        var meta = rec.Folder.ReadMetadata()!;
        var started = meta.StartedAt!.Value;
        meta.Stop(started.AddSeconds(20), 20, meta.AudioFiles);
        meta.BeginPart(started.AddSeconds(20).AddMinutes(12), 20);
        meta.EndPart(started.AddSeconds(36).AddMinutes(12), 16, meta.AudioFiles);
        meta.TranscribeFrom = null;
        rec.Folder.WriteMetadata(meta);
        host.RaiseChanged(rec.Folder.Directory);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("2 partes", rec.PartsText);
        Assert.EndsWith("· 2 partes", rec.TimeText);
        Assert.EndsWith("· 2 partes", vm.SelectedItem!.Subtitle);
        // the turn at 20.1 s opens the second part
        var divider = rec.Turns.Single(t => t.HasPartBreak);
        Assert.Equal(3, divider.First.Index);
        Assert.Equal($"Parte 2 · {started.AddSeconds(20).AddMinutes(12).ToString("t", Tr.Culture)} · pausa de 12 min", divider.PartBreak);
        Assert.Equal([20.0 / 36], rec.Player.PartMarks!);
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "conversation-parts");
        window.Close();
    });

    [Fact]
    public Task A_stopped_meeting_can_be_continued_from_its_header_or_when_starting_soon_after() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var rec = vm.Selected!;
        string LastStart() => host.Calls.Last(c => c.StartsWith("start ", StringComparison.Ordinal));
        Assert.True(rec.CanContinue);
        await vm.ContinueRecordingCommand.ExecuteAsync(null);
        Assert.Equal("start mic1 out1 True continue recording_20261023_100000", LastStart());

        // being transcribed: it can be continued when that ends
        host.Raise(host.State with { CurrentJob = new JobState(rec.Folder.Directory, JobStages.Transcribing, 0, 0, null) });
        Dispatcher.UIThread.RunJobs();
        Assert.False(rec.CanContinue);
        host.Raise(host.State with { CurrentJob = null });
        Dispatcher.UIThread.RunJobs();
        Assert.True(rec.CanContinue);

        // Record is always a new recording, even right after one stopped: continuing is "Continue recording" on it
        var meta = rec.Folder.ReadMetadata()!;
        meta.Stop(DateTime.Now.AddMinutes(-5), meta.Duration!.Value, meta.AudioFiles);
        rec.Folder.WriteMetadata(meta);
        host.RaiseChanged(rec.Folder.Directory);
        Dispatcher.UIThread.RunJobs();
        await vm.ToggleRecordCommand.ExecuteAsync(null);
        Assert.Equal("start mic1 out1 True", LastStart());

        // while recording, there is nothing to continue
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = rec.Folder.Directory, RecordingStartedUtc = DateTime.UtcNow });
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.Selected!.CanContinue);
        window.Close();
    });

    [Fact]
    public Task A_turn_is_what_one_person_said_with_one_play_button() => Ui(async () =>
    {
        var output = new FakePlayer();
        var (window, vm, host) = await OpenAsync(player: output);
        var rec = vm.Selected!;
        Assert.Equal(5, rec.Turns.Count); // every segment changes speaker

        // a conversation where people say several sentences in a row
        var t = Transcript.Create("pt", 36);
        t.Add(0.5, 4.0, "Bom dia, pessoal.", "SPEAKER_00");
        t.Add(4.2, 9.0, "Vamos começar pela revisão da sprint?", "SPEAKER_00");
        t.Add(9.5, 14.0, "Do meu lado, terminei a integração do checkout.", "SPEAKER_01");
        t.Add(14.2, 18.0, "Subi o PR ontem à noite.", "SPEAKER_01");
        t.Add(18.3, 22.0, "Falta só a revisão do time de pagamentos.", "SPEAKER_01");
        t.Add(22.5, 26.0, "Ótimo, obrigado.", "SPEAKER_00");
        rec.Folder.WriteTranscript(t);
        rec.Reload();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["0,1", "2,3,4", "5"], rec.Turns.Select(u => string.Join(",", u.Segments.Select(s => s.Index))));
        var bruno = rec.Turns[1];
        Assert.Equal("00:09", bruno.First.Time);

        var paragraphs = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TurnText>().ToList();
        Assert.Equal(3, paragraphs.Count);
        Assert.Equal("Do meu lado, terminei a integração do checkout. Subi o PR ontem à noite. Falta só a revisão do time de pagamentos.",
            string.Concat(paragraphs[1].Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)));

        bruno.PlayCommand.Execute(null); // from the start of the turn
        Assert.Equal("play combined_audio.wav 9.5 1x", output.Calls[^1]);
        output.Position = 15;
        rec.Player.Tick();
        Assert.True(bruno.IsPlaying && bruno.IsCurrent);
        Assert.True(rec.Segments[3].IsCurrent);
        Assert.Equal(["Subi o PR ontem à noite."], paragraphs[1].On("AccentSoft")); // the sentence playing is tinted
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "conversation-turns");

        bruno.PlayCommand.Execute(null);
        Assert.Equal("pause", output.Calls[^1]);
        bruno.PlayCommand.Execute(null); // paused inside the turn: goes on from there
        Assert.Equal("play combined_audio.wav 15.0 1x", output.Calls[^1]);
        bruno.PlaySentence(rec.Segments[4]); // a sentence clicked
        Assert.Equal("play combined_audio.wav 18.3 1x", output.Calls[^1]);

        bruno.Edit(rec.Segments[3]); // double click: corrected in the box under the paragraph
        Assert.True(bruno.IsEditing);
        rec.Segments[3].Text = "Subi o PR ontem.";
        await bruno.CommitEditAsync();
        Assert.Equal("edit 3 Subi o PR ontem.", host.Calls[^1]);
        Assert.False(bruno.IsEditing);
        Assert.True(bruno.Edited);
        Assert.Contains("Subi o PR ontem. Falta", string.Concat(paragraphs[1].Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)));

        bruno.Edit(rec.Segments[2]);
        rec.Segments[2].Text = "rascunho";
        bruno.CancelEdit();
        Assert.Equal("Do meu lado, terminei a integração do checkout.", rec.Segments[2].Text);
        window.Close();
    });

    [Fact]
    public Task The_device_panel_shows_what_is_being_recorded_then_the_users_choice() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var mine = vm.Microphone;
        var headset = new AudioEndpoint("{bt-mic}", "Headset (Bluetooth)", false); // connected after the list was read
        var headphones = new AudioEndpoint("{bt-out}", "Headphones (Bluetooth)", false);
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingStartedUtc = DateTime.UtcNow, AutoStartedBy = "Microsoft Teams", RecordingMic = headset, RecordingOutput = headphones });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Headset (Bluetooth)", vm.Microphone?.Name);
        Assert.Equal("Headphones (Bluetooth)", vm.Output?.Name);
        Assert.True(vm.CaptureSystem);
        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingStartedUtc = null, AutoStartedBy = null, RecordingMic = null, RecordingOutput = null });
        Dispatcher.UIThread.RunJobs();
        Assert.Same(mine, vm.Microphone);
        window.Close();
    });

    [Fact]
    public Task A_meeting_that_starts_a_recording_says_so_in_the_corner_and_the_tray() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var started = new List<(string App, string? Name)>();
        vm.AutoRecordingStarted += (app, name) => started.Add((app, name));

        // by hand: no popup
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingStartedUtc = DateTime.UtcNow });
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(started);
        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingStartedUtc = null });

        // by a meeting: once, with its name, which keeps following the window
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingStartedUtc = DateTime.UtcNow, AutoStartedBy = "Microsoft Teams", MeetingName = "Weekly sync" });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([("Microsoft Teams", "Weekly sync")], started);
        Assert.Equal("Weekly sync", vm.MeetingName);
        host.Raise(host.State with { MeetingName = "Weekly sync | Planning" });
        Dispatcher.UIThread.RunJobs();
        Assert.Single(started);
        Assert.Equal("Weekly sync | Planning", vm.MeetingName);

        var opened = 0;
        var popup = new AutoRecordWindow(Tr.Format("auto_record.named", "Weekly sync"), () => opened++, null);
        popup.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Weekly sync", popup.MessageText);
        Assert.False(popup.IsActive); // the meeting keeps the focus
        Screenshot(popup, "auto-record-popup");
        popup.Close();

        // the X only closes the notice: it neither opens the window nor stops the recording
        var stopped = 0;
        var closing = new AutoRecordWindow("x", () => opened++, () => stopped++);
        closing.Show();
        Dispatcher.UIThread.RunJobs();
        closing.FindControl<Button>("CloseButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(closing.IsVisible);
        Assert.Equal((0, 0), (opened, stopped));

        // it stays 15 seconds unless set otherwise, the bar running down; it goes when it is empty
        var timed = new AutoRecordWindow(Tr.Format("auto_record.named", "Weekly sync"), null, null, () => { });
        timed.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, timed.TimeLeftFraction);
        timed.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(0.8, timed.TimeLeftFraction, 3);
        await Task.Delay(800, TestContext.Current.CancellationToken); // the entrance has settled
        Dispatcher.UIThread.RunJobs();
        Screenshot(timed, "auto-record-popup-timed");
        Assert.True(timed.IsVisible);
        timed.Advance(TimeSpan.FromSeconds(12));
        Assert.False(timed.IsVisible);
        var longer = new AutoRecordWindow("x", null, null, ui: new UiSettings { NoticeSeconds = 30 });
        longer.Show();
        longer.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(0.5, longer.TimeLeftFraction, 3);
        longer.Close();

        // the tray's red dot
        var dot = TrayIcons.WithDot(64);
        var pixel = new byte[4];
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        try
        {
            dot.CopyPixels(new PixelRect(46, 46, 1, 1), buffer, 4, 4); // the dot's middle
            System.Runtime.InteropServices.Marshal.Copy(buffer, pixel, 0, 4);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
        }
        if (dot.Format == Avalonia.Platform.PixelFormat.Rgba8888) (pixel[0], pixel[2]) = (pixel[2], pixel[0]);
        Assert.True(pixel[2] > 200 && pixel[1] < 100 && pixel[0] < 100, string.Join(",", pixel)); // red (BGRA)
        window.Close();
    });

    [Fact]
    public Task Every_line_of_a_long_turn_answers_the_mouse() => Ui(async () =>
    {
        var output = new FakePlayer();
        var (window, vm, _) = await OpenAsync(player: output);
        var rec = vm.Selected!;
        // one person for a while: the paragraph wraps over many lines
        var t = Transcript.Create("pt", 200);
        for (var k = 0; k < 12; k++) t.Add(k * 9, k * 9 + 8.5, $"Frase número {k} de uma fala bem longa que continua por várias linhas.", "SPEAKER_01");
        rec.Folder.WriteTranscript(t);
        rec.Reload();
        Dispatcher.UIThread.RunJobs();
        var para = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TurnText>().Single();
        Assert.True(para.TextLayout.TextLines.Count > 6);
        string? Hovered() => para.On("SurfaceHover").SingleOrDefault();

        foreach (var y in new[] { 120.0, 112.0 }) // a line's middle, and the gap above its letters
        {
            var at = para.TranslatePoint(new Point(60, y), window)!.Value;
            window.MouseMove(at);
            Dispatcher.UIThread.RunJobs();
            var expected = para.SentenceAt(new Point(60, y));
            Assert.True(expected > 0);
            Assert.Equal(rec.Segments[expected].Text, Hovered());
        }

        var on = para.TranslatePoint(new Point(60, 120), window)!.Value;
        var sentence = rec.Segments[para.SentenceAt(new Point(60, 120))];
        window.MouseDown(on, MouseButton.Left);
        window.MouseUp(on, MouseButton.Left);
        await Task.Delay(400);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(FormattableString.Invariant($"play combined_audio.wav {sentence.Start:F1} 1x"), output.Calls[^1]); // as the player writes it, on any culture

        window.MouseMove(new Point(1, 1)); // away: no tint left
        Dispatcher.UIThread.RunJobs();
        Assert.Null(Hovered());
        window.Close();
    });

    [Fact]
    public Task Tags_filter_the_list_and_are_added_and_removed_in_the_header() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        Assert.Equal(["1-on-1", "Produto"], vm.TagFilters.Select(t => t.Name));
        Assert.Equal("2", vm.AllCount);

        vm.TagFilters.Single(t => t.Name == "Produto").ToggleCommand.Execute(null);
        Assert.Equal("1 de 2 gravações", vm.ListTitle);
        Assert.Equal(["#Produto"], vm.FilterChips.Select(c => c.Label));
        Assert.False(vm.ShowingAll);
        Assert.Equal(["Daily do time"], vm.Entries.OfType<RecordingItem>().Select(r => r.Title));

        vm.TagFilters.Single(t => t.Name == "1-on-1").ToggleCommand.Execute(null);
        Assert.Equal(["Gravação das 09:00"], vm.Entries.OfType<RecordingItem>().Select(r => r.Title));
        Assert.Equal("Gravação das 09:00", vm.SelectedItem!.Title); // the one shown is in the list
        vm.ShowAllCommand.Execute(null);
        Assert.Equal(2, vm.Entries.OfType<RecordingItem>().Count());

        vm.SelectedItem = vm.Recordings.Single(r => r.Title == "Daily do time");
        var rec = vm.Selected!;
        Assert.Contains("Produto", rec.KnownTags);
        rec.NewTag = " #Sprint ";
        await rec.AddTagCommand.ExecuteAsync(null);
        Assert.Equal("tags Produto,Sprint", host.Calls[^1]);
        Assert.Equal(["Produto", "Sprint"], rec.Tags.Select(t => t.Name));
        Assert.Equal("", rec.NewTag);
        await rec.Tags[0].RemoveCommand.ExecuteAsync(null);
        Assert.Equal("tags Sprint", host.Calls[^1]);
        window.Close();
    });

    [Fact]
    public Task The_conversation_filters_by_words_and_by_person() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var rec = vm.Selected!;
        Assert.False(rec.HasFilter);

        rec.Filter = "CACHE";
        Assert.Equal([3], rec.Shown.Select(s => s.Index));
        Assert.True(rec.Shown[0].StartsTurn && rec.Shown[0].EndsTurn);

        rec.Filter = "";
        rec.Speakers.Single(s => s.Label == "SPEAKER_00").OnlyCommand.Execute(null);
        Assert.Equal([0, 2, 4], rec.Shown.Select(s => s.Index));
        Assert.All(rec.Shown, s => Assert.True(s.StartsTurn && s.EndsTurn)); // what others said between them is only out of sight
        Assert.Equal(3, rec.Turns.Count);
        Assert.Equal("3 de 5", rec.FilterCount);
        Assert.True(rec.Speakers.Single(s => s.Label == "SPEAKER_00").IsFilter);
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "conversation-filtered");

        rec.Filter = "nada disso";
        Assert.True(rec.NothingMatches);

        rec.Reveal(rec.Segments[1]); // a search hit the filter hides: the filter goes
        Assert.False(rec.HasFilter);
        Assert.Equal(5, rec.Shown.Count);
        window.Close();
    });

    [Fact]
    public Task A_narrow_window_turns_the_notes_into_a_tab() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var rec = vm.Selected!;
        Assert.True(rec.ShowConversation && rec.ShowNotes && !rec.ShowTabs);

        window.Width = 1000;
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.Wide);
        Assert.True(rec.ShowTabs);
        Assert.False(rec.ShowNotes);
        rec.ShowNotesTabCommand.Execute(null);
        Assert.True(rec.ShowNotes);
        Assert.False(rec.ShowConversation);
        Assert.Equal(0, rec.NotesColumn);
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "narrow-notes");
        window.Close();
    });

    [Fact]
    public Task Panel_widths_are_kept_and_never_squeeze_the_conversation() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        window.Width = 1600;
        Dispatcher.UIThread.RunJobs();
        await vm.SaveSidebarWidthAsync(300); // as the edges leave them when let go
        await vm.SaveNotesWidthAsync(500);
        window.Close();

        // the next start: the same widths
        (window, vm, _) = await OpenAsync(withHost: host);
        window.Width = 1600;
        Dispatcher.UIThread.RunJobs();
        var body = window.FindControl<Grid>("Body")!;
        Assert.Equal(300, body.ColumnDefinitions[0].Width.Value);
        Assert.Equal(500, vm.Selected!.NotesPanelWidth);

        // a smaller window: the notes give way to the conversation; larger again, back to 500
        window.Width = 1250;
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Wide);
        Assert.True(1250 - 300 - vm.Selected.NotesPanelWidth >= UiSettings.MinConversationWidth);
        window.Width = 1600;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(500, vm.Selected.NotesPanelWidth);
        Assert.Equal(500, host.Settings.Ui.NotesWidth); // resizing the window saves nothing
        window.Close();

        // widths from the settings file are bounded, and the window bounds them further
        host.Settings.Ui.SidebarWidth = 5000;
        host.Settings.Ui.NotesWidth = double.NaN;
        (window, vm, _) = await OpenAsync(withHost: host);
        window.Width = 1200;
        Dispatcher.UIThread.RunJobs();
        body = window.FindControl<Grid>("Body")!;
        var side = body.ColumnDefinitions[0].Width.Value;
        Assert.True(side <= UiSettings.MaxSidebarWidth);
        Assert.InRange(vm.Selected!.NotesPanelWidth, UiSettings.MinNotesWidth, UiSettings.DefaultNotesWidth); // not a number: the default, as much as fits
        Assert.True(1200 - side - vm.Selected.NotesPanelWidth >= UiSettings.MinConversationWidth);
        // a wide screen: the notes as wide as the window allows, the conversation keeping its least
        Assert.Equal(2560 - 240 - UiSettings.MinConversationWidth, UiSettings.NotesLimit(2560, 240));
        Assert.Equal(UiSettings.MinNotesWidth, UiSettings.NotesLimit(700, 240));
        window.Close();
    });

    [Fact]
    public Task A_screenshot_in_the_notes_shows_as_a_picture() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var rec = vm.Selected!;
        // a picture saved with the recording (a gradient, so a screenshot's size and colors show)
        var width = 640;
        var height = 360;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                pixels[i] = (byte)(40 + x * 120 / width);
                pixels[i + 1] = (byte)(90 + y * 100 / height);
                pixels[i + 2] = 200;
                pixels[i + 3] = 255;
            }
        Directory.CreateDirectory(Path.Combine(rec.Folder.Directory, "screenshots"));
        var file = Path.Combine(rec.Folder.Directory, "screenshots", "screenshot_20261211_101530.png");
        Screenshots.WritePng(new Native.ScreenCapture.Shot(width, height, pixels), file);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(file)[..4]); // a PNG

        rec.Notes = "Pauta\n\n── Screenshot · Witnix · 2026-12-11 10:15 ──\n![](screenshots/screenshot_20261211_101530.png)\n\n![fora](../outside.png)";
        Dispatcher.UIThread.RunJobs();
        var view = window.FindDescendant<MarkdownView>("NotesView")!;
        var images = view.GetVisualDescendants().OfType<Image>().ToList();
        Assert.Single(images); // the one in the recording's folder; a path out of it is only its text
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "fora");
        Screenshot(window, "notes-with-screenshot");
        window.Close();
    });

    [Fact]
    public Task Saving_a_screenshot_writes_a_PNG_in_the_recordings_folder() => Ui(() =>
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "recording_20261211_090000")).FullName;
        if (Native.ScreenCapture.CaptureRegion(0, 0, 400, 300) is not { } shot) return Task.CompletedTask; // no desktop to read (a build agent without a session)
        var name = Screenshots.Save(dir, shot);
        Assert.StartsWith("screenshots/screenshot_", name);
        var file = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, File.ReadAllBytes(file)[..4]);
        Assert.NotEqual(name, Screenshots.Save(dir, shot)); // two in the same second do not overwrite
        if (Environment.GetEnvironmentVariable("WITNIX_SCREENSHOTS") is { Length: > 0 } shots) File.Copy(file, Path.Combine(shots, "real-screen.png"), true);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_screenshot_button_shows_only_while_recording() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        await vm.LoadAsync();
        Dispatcher.UIThread.RunJobs();
        var camera = () => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => ReferenceEquals(b.Command, vm.ScreenshotCommand) && b.IsEffectivelyVisible);
        Assert.True(camera() is null);
        var dir = Path.Combine(root, "recording_20261211_101500");
        var rec = new RecordingFolder(Directory.CreateDirectory(dir).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 11, 10, 15, 0)));
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-20) });
        Dispatcher.UIThread.RunJobs();
        Assert.True(camera() is not null);
        await Task.Delay(800);
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "screenshot-button");
        vm.ScreenshotStatus = Tr.Get("screenshot.saved");
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(500);
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "screenshot-toast");
        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingDirectory = null, RecordingStartedUtc = null });
        Dispatcher.UIThread.RunJobs();
        Assert.True(camera() is null);
        window.Close();
    });

    [Fact]
    public Task Notes_show_as_Markdown_and_can_take_the_whole_view() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        var rec = vm.Selected!;
        rec.Notes = "# Kickoff\n- **Ana** liga para o cliente\n- [x] contrato\n\n── Summary · Claude Code · 2026-12-08 11:40 ──\nTudo `ok`, ver [site](https://example.com).";
        Dispatcher.UIThread.RunJobs();
        Assert.True(rec.ShowNotesView);
        var state = window.FindDescendant<StackPanel>("NotesState")!;
        Assert.False(rec.NotesSaved); // typed, not saved yet: "Not saved", before the toolbar
        Assert.True(state.IsEffectivelyVisible);
        Screenshot(window, "notes-unsaved");
        await rec.SaveNotesCommand.ExecuteAsync(null);
        Assert.True(rec.NotesSaved);
        Assert.False(rec.ShowNotesEditor);
        var view = window.FindDescendant<MarkdownView>("NotesView")!;
        Assert.Equal(3, view.Children.Count); // heading, list, what the agent added
        var texts = view.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Inlines?.Count > 0 ? t.Inlines.Text : t.Text).ToList();
        Assert.Contains("Summary · Claude Code · 2026-12-08 11:40", texts);
        Assert.Contains(texts, t => t?.StartsWith("Tudo ", StringComparison.Ordinal) == true); // the agent's text, under its title

        rec.ToggleNotesExpandedCommand.Execute(null);
        Assert.True(rec.ShowNotes && !rec.ShowConversation && !rec.ShowTabs);
        Assert.Equal((0, 2), (rec.NotesColumn, rec.NotesColumnSpan));
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "notes-expanded");
        // a wide window: the text a column in the middle, the scroll bar at the box's right edge
        var width = window.Width;
        window.Width = 1900;
        rec.Notes += "\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i => $"- line {i}"));
        Dispatcher.UIThread.RunJobs();
        var notesView = window.FindDescendant<MarkdownView>("NotesView")!;
        var panel = notesView.FindAncestorOfType<Border>(includeSelf: false)!;
        while (!panel.Classes.Contains("notes")) panel = panel.FindAncestorOfType<Border>()!;
        var scroller = notesView.FindAncestorOfType<ScrollViewer>()!;
        var right = scroller.TranslatePoint(new Point(scroller.Bounds.Width, 0), panel)!.Value.X;
        Assert.InRange(panel.Bounds.Width - right, 0, 6);                     // the scroll bar at the edge
        var left = notesView.TranslatePoint(new Point(0, 0), panel)!.Value.X;
        Assert.InRange(left, (panel.Bounds.Width - rec.NotesMaxWidth) / 2 - 20, (panel.Bounds.Width - rec.NotesMaxWidth) / 2 + 20); // in the middle
        Screenshot(window, "notes-expanded-wide");
        rec.EditingNotes = true;
        Dispatcher.UIThread.RunJobs();
        var editor = window.FindDescendant<NotesEditor>("NotesEditor")!.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.InRange(panel.Bounds.Width - editor.TranslatePoint(new Point(editor.Bounds.Width, 0), panel)!.Value.X, 0, 6); // editing too
        Screenshot(window, "notes-expanded-wide-edit");
        rec.EditingNotes = false;
        // beside the conversation, dragged wider than the column: the same, in the box's middle
        vm.Selected!.NotesExpanded = false;
        vm.Selected.NotesPanelWidth = 1100;
        Dispatcher.UIThread.RunJobs();
        right = scroller.TranslatePoint(new Point(scroller.Bounds.Width, 0), panel)!.Value.X;
        Assert.InRange(panel.Bounds.Width - right, 0, 6);
        left = notesView.TranslatePoint(new Point(0, 0), panel)!.Value.X;
        Assert.InRange(left, (panel.Bounds.Width - rec.NotesMaxWidth) / 2 - 20, (panel.Bounds.Width - rec.NotesMaxWidth) / 2 + 20);
        Screenshot(window, "notes-beside-wide");
        vm.Selected.NotesExpanded = true;
        window.Width = width;
        Dispatcher.UIThread.RunJobs();

        rec.EditingNotes = true;
        Assert.True(rec.ShowNotesEditor);
        rec.ToggleNotesExpandedCommand.Execute(null);
        Assert.True(rec.ShowConversation && rec.ShowNotes);
        Assert.Equal(1, rec.NotesColumn);

        rec.EditingNotes = false;
        // a click in the formatted notes types where it was: in bold, in a list, on a second line
        rec.Notes = "Intro\n\n- **Ana** liga para o cliente\n\nlinha um\nlinha dois e *mais*";
        Dispatcher.UIThread.RunJobs();
        var box = window.FindDescendant<NotesEditor>("NotesEditor")!;
        foreach (var (shown, word) in new[] { ("Ana liga para o cliente", "para"), ("Ana liga para o cliente", "Ana"), ("linha um", "dois"), ("linha um", "mais") })
        {
            rec.EditingNotes = false;
            Dispatcher.UIThread.RunJobs();
            var block = window.FindDescendant<MarkdownView>("NotesView")!.GetVisualDescendants().OfType<SelectableTextBlock>()
                .First(t => (t.Inlines?.Text ?? t.Text)?.StartsWith(shown, StringComparison.Ordinal) == true);
            var at = (block.Inlines?.Text ?? block.Text)!.IndexOf(word, StringComparison.Ordinal);
            var r = block.TextLayout.HitTestTextPosition(at);
            var point = block.TranslatePoint(new Point(r.X + 1, r.Y + r.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(rec.EditingNotes, word);
            Assert.Equal((rec.Notes.IndexOf(word, StringComparison.Ordinal), 0), (box.SelectionStart, box.SelectionEnd - box.SelectionStart));
        }

        // the formatted notes select as one text: a drag from beside the last line up to the
        // first selects all the paragraphs, Ctrl+A too; a click beside a short line types at its end
        rec.EditingNotes = false;
        Dispatcher.UIThread.RunJobs();
        var md = window.FindDescendant<MarkdownView>("NotesView")!;
        SelectableTextBlock Shown(string start) => md.GetVisualDescendants().OfType<SelectableTextBlock>()
            .First(t => (t.Inlines?.Text ?? t.Text)?.StartsWith(start, StringComparison.Ordinal) == true);
        var (first, lastBlock) = (Shown("Intro"), Shown("linha um"));
        var from = lastBlock.TranslatePoint(new Point(lastBlock.Bounds.Width - 2, lastBlock.Bounds.Height - 4), window)!.Value;
        var to = first.TranslatePoint(new Point(0, first.Bounds.Height / 2), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point(from.X, (from.Y + to.Y) / 2));
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(rec.EditingNotes); // a drag selects, it does not edit
        var nl = Environment.NewLine;
        var all = $"Intro{nl}Ana liga para o cliente{nl}linha um{nl}linha dois e mais";
        Assert.Equal(all, md.SelectedText());
        Assert.Equal((0, "linha um".Length + nl.Length + "linha dois e mais".Length), (lastBlock.SelectionStart, lastBlock.SelectionEnd));
        var beside = first.TranslatePoint(new Point(first.Bounds.Width - 2, first.Bounds.Height / 2), window)!.Value;
        window.MouseDown(beside, MouseButton.Left);
        window.MouseUp(beside, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(rec.EditingNotes);
        Assert.Equal("Intro".Length, box.SelectionStart); // the end of that line, not of the notes
        rec.EditingNotes = false;
        Dispatcher.UIThread.RunJobs();
        md = window.FindDescendant<MarkdownView>("NotesView")!;
        md.Focus();
        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        Assert.Equal(all, md.SelectedText());

        rec.Notes = " ";
        Assert.True(rec.ShowNotesEditor && !rec.HasNotes); // nothing to read: the editor, to write in
        Dispatcher.UIThread.RunJobs();
        box.FocusText();
        rec.Notes = "- a"; // writing there stays in the editor
        Assert.True(rec.ShowNotesEditor);
        window.Close();
    });

    [Fact]
    public Task Initials_take_the_first_and_last_names() => Session.Dispatch(() =>
    {
        Assert.Equal("AS", SpeakerViewModel.InitialsOf("Ana Beatriz Souza"));
        Assert.Equal("RA", SpeakerViewModel.InitialsOf("Raphael"));
        Assert.Equal("P4", SpeakerViewModel.InitialsOf("Pessoa 4"));
        Assert.Equal("ÉL", SpeakerViewModel.InitialsOf("élida  lima"));
        Assert.Equal("?", SpeakerViewModel.InitialsOf("  "));
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Recordings_are_grouped_by_day() => Session.Dispatch(() =>
    {
        Tr.Instance.Use("pt-BR");
        var pt = Tr.Culture;
        var today = new DateTime(2026, 10, 28); // a Wednesday
        Assert.Equal("Hoje", RecordingGroup.TitleFor(today.AddHours(9), today, pt));
        Assert.Equal("Ontem", RecordingGroup.TitleFor(today.AddDays(-1), today, pt));
        Assert.Equal("Segunda-feira", RecordingGroup.TitleFor(today.AddDays(-2), today, pt));
        Assert.Equal("Semana passada", RecordingGroup.TitleFor(today.AddDays(-5), today, pt));
        Assert.Equal("Setembro de 2026", RecordingGroup.TitleFor(new DateTime(2026, 9, 2), today, pt));
    }, TestContext.Current.CancellationToken);

    [Fact]
    public Task Recording_in_progress_is_titled_after_the_meeting_until_it_has_a_name() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        await vm.LoadAsync();
        var dir = Path.Combine(root, "recording_20261023_110000");
        var rec = new RecordingFolder(Directory.CreateDirectory(dir).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 11, 0, 0)));
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow, AutoStartedBy = "Microsoft Teams", MeetingName = "Weekly sync" });
        Dispatcher.UIThread.RunJobs();

        // the name read from the meeting's window, as the notice shows it, not the date
        Assert.Equal("Weekly sync", vm.SelectedItem!.Title);
        Assert.Equal("Weekly sync", vm.SelectedItem.FullTitle);
        Assert.Equal("Weekly sync", vm.Selected!.DefaultName);
        Assert.Equal("", vm.Selected.Name); // nothing saved: the Host names it at Stop

        host.Raise(host.State with { MeetingName = "Weekly sync | Planning" });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Weekly sync | Planning", vm.SelectedItem.Title);
        Assert.Equal("Weekly sync | Planning", vm.Selected.DefaultName);

        // a name of its own wins
        var meta = rec.ReadMetadata()!;
        meta.Name = "Mine";
        rec.WriteMetadata(meta);
        host.RaiseChanged(dir);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Mine", vm.SelectedItem.Title);
        Assert.Equal("Mine", vm.Selected.Name);
        window.Close();
    });

    [Fact]
    public Task A_recording_in_progress_can_be_discarded_after_asking() => Ui(async () =>
    {
        var other = Path.Combine(root, "recording_20261209_090000");
        var otherRec = new RecordingFolder(Directory.CreateDirectory(other).FullName);
        otherRec.WriteMetadata(RecordingMetadata.Start(otherRec, new DateTime(2026, 12, 9, 9, 0, 0)));
        var (window, vm, host) = await OpenAsync();
        await vm.LoadAsync();
        bool Discarding() => window.GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("discard") && b.IsEffectivelyVisible);
        // nothing recording: no way to discard
        await vm.DiscardRecordingAsync();
        Assert.DoesNotContain("discard", host.Calls);

        var dir = Path.Combine(root, "recording_20261210_100125");
        var rec = new RecordingFolder(Directory.CreateDirectory(dir).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 10, 10, 1, 25)));
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-450) });
        Dispatcher.UIThread.RunJobs();
        Assert.True(Discarding());
        Screenshot(window, "discard-button");

        // the question: the safe answer is the main, focused one; the red one is the only yes
        var ask = new DiscardWindow(Tr.Format("discard.message", "07:30"));
        ask.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("07:30", ask.MessageText);
        Assert.True(ask.FindControl<Button>("KeepButton")!.IsDefault && ask.FindControl<Button>("KeepButton")!.IsCancel);
        Assert.Contains("danger", ask.FindControl<Button>("DiscardButton")!.Classes);
        Screenshot(ask, "discard-confirm");
        ask.Close();

        // another recording, open while this one records: no discard there (the button is the live one's)
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-450) });
        vm.SelectedItem = vm.Recordings.First(r => r.Directory == other);
        Dispatcher.UIThread.RunJobs();
        Assert.False(Discarding());
        vm.SelectedItem = vm.Recordings.First(r => r.Directory == dir);
        Dispatcher.UIThread.RunJobs();

        await vm.DiscardRecordingAsync();
        Assert.Contains("discard", host.Calls);
        Assert.DoesNotContain("stop", host.Calls); // not a stop that keeps it
        window.Close();
    });

    [Fact]
    public Task A_discarded_recording_leaves_the_list_and_the_screen() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        await vm.LoadAsync();
        var dir = Path.Combine(root, "recording_20261210_135900");
        var rec = new RecordingFolder(Directory.CreateDirectory(dir).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 12, 10, 13, 59, 0)));
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-30) });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(dir, vm.Selected?.Folder.Directory);

        // what the Host does: the state goes idle, the folder goes, then the change is announced
        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingDirectory = null, RecordingStartedUtc = null });
        Directory.Delete(dir, true);
        host.RaiseChanged(dir);
        Dispatcher.UIThread.RunJobs();

        Assert.DoesNotContain(vm.Recordings, r => r.Directory == dir);
        Assert.NotEqual(dir, vm.Selected?.Folder.Directory);
        Assert.Null(vm.Live);
        window.Close();
    });

    [Fact]
    public Task Recording_shows_the_live_text_then_the_transcript_replaces_it() => Ui(async () =>
    {
        var player = new FakePlayer();
        var (window, vm, host) = await OpenAsync(player: player);
        await vm.LoadAsync();
        var dir = Path.Combine(root, "recording_20261023_110000");
        var rec = new RecordingFolder(Directory.CreateDirectory(dir).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 11, 0, 0)));
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-95) });
        Dispatcher.UIThread.RunJobs();

        // a recording starts without live transcription: its button asks the Host for it
        Assert.False(vm.Live!.Transcribing);
        Assert.False(vm.Live.ShowText);
        vm.Live.ToggleTranscribingCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("live on", host.Calls);
        host.Raise(host.State with { LiveTranscribing = true });
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Live.Transcribing);
        Assert.True(vm.Live.WaitingForText);

        Assert.Equal(rec.Directory, vm.SelectedItem!.Directory);
        Assert.Equal("Gravando", vm.SelectedItem.Status);
        Assert.True(vm.Selected!.ShowLive);
        host.RaiseLive(new LiveUpdate(dir, 0, [new TranscriptSegment(1.2, 5.0, " Bom dia, vamos começar?"), new TranscriptSegment(5.5, 9, "Pode ser.")]));
        host.RaiseLive(new LiveUpdate(dir, 1, [new TranscriptSegment(5.5, 9, "Pode ser.")])); // a repeat is skipped
        for (var i = 0; i < 30; i++) host.RaiseLevels(new LevelUpdate(0.05f * (i % 10), 0.3f));
        Dispatcher.UIThread.RunJobs();
        vm.Tick();
        Assert.Equal(["Bom dia, vamos começar?", "Pode ser."], vm.Live!.Lines.Select(l => l.Text));
        Assert.Equal("01:35", vm.Live.Elapsed);
        Assert.Equal(30, vm.Live.Levels.Count);
        Screenshot(window, "recording-live");

        host.Raise(host.State with { Recording = RecordingStatus.Idle, RecordingDirectory = null, RecordingStartedUtc = null });
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.Live!.IsRecording); // kept until the transcript arrives
        var meta = rec.ReadMetadata()!;
        meta.Stop(new DateTime(2026, 10, 23, 11, 1, 35), 95, new Dictionary<string, string>());
        rec.WriteMetadata(meta);
        WriteSpeech(rec.PathOf("combined_audio.wav"), 10);
        var t = Transcript.Create("pt", 95);
        t.Add(1.2, 5.0, "Bom dia, vamos começar?", "SPEAKER_00");
        rec.SaveTranscript(t);
        host.RaiseChanged(rec.Directory);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(vm.Live);
        Assert.False(vm.Selected!.ShowLive);
        Assert.True(vm.Selected.HasTranscript);

        // opened while recording, it had nothing to play: now the turn's button plays the audio
        vm.Selected.FilterSpeaker = vm.Selected.Speakers[0];
        vm.Selected.Turns[0].PlayCommand.Execute(null);
        Assert.Equal(["play combined_audio.wav 1.2 1x"], player.Calls);
        window.Close();
    });

    [Fact]
    public Task Recording_without_live_text_shows_time_and_sound() => Ui(async () =>
    {
        var (window, vm, host) = await OpenAsync();
        var dir = Path.Combine(root, "recording_20261023_120000");
        var rec = new RecordingFolder(Directory.CreateDirectory(dir).FullName);
        rec.WriteMetadata(RecordingMetadata.Start(rec, new DateTime(2026, 10, 23, 12, 0, 0)));
        host.Raise(host.State with { Recording = RecordingStatus.Recording, RecordingDirectory = dir, RecordingStartedUtc = DateTime.UtcNow.AddSeconds(-1301) });
        for (var i = 0; i < 200; i++) host.RaiseLevels(new LevelUpdate((float)Math.Abs(Math.Sin(i / 7.0)) * 0.6f, (float)Math.Abs(Math.Cos(i / 11.0)) * 0.4f));
        Dispatcher.UIThread.RunJobs();
        vm.Tick();
        Assert.False(vm.Live!.Transcribing);
        Assert.True(vm.Selected!.ShowLive);
        Screenshot(window, "recording-quiet");
        window.Close();
    });

    [Fact]
    public Task The_language_switches_without_restarting() => Ui(async () =>
    {
        var (window, vm, _) = await OpenAsync();
        try
        {
            Tr.Instance.Use("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Record", vm.RecordButtonText);
            Assert.Equal("Person 3", vm.Selected!.Segments[3].SpeakerName);
            Assert.Equal("Person 3", vm.Selected.Speakers[2].DisplayName);
            Assert.Equal("Recording at 9:00 AM", vm.Recordings[1].Title.Replace('\u202f', ' ')); // macOS' ICU puts a narrow space there
            Assert.Equal("No text", vm.Recordings[1].Status);
            Assert.Contains(Tr.Instance.Available, l => l.Code == "pt-BR");
            Screenshot(window, "english");
        }
        finally
        {
            Tr.Instance.Use("pt-BR");
        }
        window.Close();
    });

    [Fact]
    public void Every_language_has_every_key()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Witnix.App", "Assets", "i18n");
        var files = Directory.GetFiles(dir, "*.json").ToDictionary(f => Path.GetFileNameWithoutExtension(f), f =>
            System.Text.Json.JsonDocument.Parse(File.ReadAllText(f)).RootElement.EnumerateObject().Select(p => p.Name).ToHashSet());
        var english = files["en"];
        Assert.True(files.Count >= 2);
        foreach (var (lang, keys) in files)
        {
            Assert.Empty(english.Except(keys).Select(k => lang + ": missing " + k));
            Assert.Empty(keys.Except(english).Select(k => lang + ": extra " + k));
        }
    }

    /// The settings pages as shown: the tags of the visible ones.
    static List<string> VisiblePages(SettingsWindow window) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<StackPanel>()
            .Where(p => p.Classes.Contains("page") && p.IsVisible).Select(p => (string)p.Tag!).ToList();

    [Fact]
    public Task Settings_save_as_they_change_and_search_finds_them() => Ui(async () =>
    {
        Tr.Instance.Use("pt-BR");
        Themes.Apply(ThemeChoice.Dracula);
        var store = new FakeSettingsStore { Current = new AppSettings { Ui = { Theme = ThemeChoice.Dracula } } };
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, NoAiTools(), store, "0.6.0");
        var window = new SettingsWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([OperatingSystem.IsMacOS() ? "Igual ao macOS" : "Igual ao Windows", "Dracula", "Hero"], vm.Themes.Select(t => t.Label));
        Assert.Equal(["Aparência", "Gravações", "Armazenamento", "Transcrição", "Falantes", "Perfis de voz", "IA", "Integrações (MCP)", "Sistema"], vm.Categories.Select(c => c.Label));
        Assert.Equal(["appearance"], VisiblePages(window));
        Assert.Equal("Witnix 0.6.0", vm.VersionText);
        Screenshot(window, "settings-appearance");

        vm.Theme = vm.Themes.Single(t => t.Value == ThemeChoice.Hero); // shown at once, saved a moment later
        Assert.Equal(Themes.Hero, Avalonia.Application.Current!.RequestedThemeVariant);
        Assert.Empty(store.Calls);
        store.Current.Audio.LastMic = "USB"; // saved meanwhile by the main window
        vm.CloseToTray = false;
        await vm.FlushAsync();
        Assert.Equal(["save"], store.Calls);
        Assert.Equal(ThemeChoice.Hero, store.Current.Ui.Theme);
        Assert.False(store.Current.General.CloseToTray);
        Assert.Equal("USB", store.Current.Audio.LastMic);
        Screenshot(window, "settings-hero");
        vm.Theme = vm.Themes.Single(t => t.Value == ThemeChoice.Dracula);

        vm.RecordingsFolder = @"D:\Reunioes"; // the folder waits for its box to be left
        await vm.FlushAsync();
        Assert.Equal(2, store.Calls.Count);
        await vm.CommitFolderCommand.ExecuteAsync(null);
        Assert.Equal(@"D:\Reunioes", store.Current.Output.Directory);

        vm.Category = vm.Categories.Single(c => c.Key == "transcription");
        Assert.Equal(["transcription"], VisiblePages(window));

        vm.Search = "idioma";
        Assert.Equal(["appearance", "transcription"], VisiblePages(window));
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "settings-search");
        vm.Search = "huggingface";
        Assert.Equal(["speakers"], VisiblePages(window)); // found by its extra words
        vm.Search = "nada parecido";
        Assert.Empty(VisiblePages(window));
        Assert.True(window.FindControl<TextBlock>("NothingFound")!.IsVisible);
        vm.Search = "";
        Assert.Equal(["transcription"], VisiblePages(window));
        window.Close();
    });

    static SettingsWindow OpenSettings(SettingsViewModel vm, string category)
    {
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == category);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    static void ClickAt(Window window, Control control, double x, double y)
    {
        var at = Avalonia.VisualExtensions.TranslatePoint(control, new Point(x, y), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task A_setting_is_turned_on_by_its_whole_row() => Ui(() =>
    {
        Tr.Instance.Use("pt-BR");
        var vm = new SettingsViewModel(new AppSettings(), hasToken: true, NoAiTools());
        var window = OpenSettings(vm, "recordings");
        var box = window.FindControl<CheckBox>("FloatingBarBox")!;
        Assert.True(vm.FloatingBar);
        box.BringIntoView();
        Dispatcher.UIThread.RunJobs();

        ClickAt(window, box, 40, box.Bounds.Height / 2); // on the text, far from the switch
        Assert.False(vm.FloatingBar);
        ClickAt(window, box, box.Bounds.Width - 30, box.Bounds.Height / 2);
        Assert.True(vm.FloatingBar);

        box.Focus();
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.FloatingBar);

        // a switch has no text of its own as content: each says its name
        Assert.All(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<CheckBox>().Where(c => c.Classes.Contains("switch")),
            c => Assert.False(string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(c))));
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_theme_is_picked_by_its_miniature_with_the_pointer_or_the_arrows() => Ui(() =>
    {
        Tr.Instance.Use("pt-BR");
        var vm = new SettingsViewModel(new AppSettings { Ui = { Theme = ThemeChoice.Dracula } }, hasToken: true, NoAiTools());
        var window = OpenSettings(vm, "appearance");
        var list = window.FindControl<ListBox>("ThemeList")!;
        var cards = Enumerable.Range(0, 3).Select(i => list.ContainerFromIndex(i)!).ToList();
        Assert.Equal("Hero, Claro", Avalonia.Automation.AutomationProperties.GetName(cards[2]));
        Assert.Single(cards.Select(c => c.Bounds.Width).Distinct());
        Assert.True(cards[2].Bounds.Right <= list.Bounds.Width);

        ClickAt(window, cards[2], 40, 40);
        Assert.Equal(ThemeChoice.Hero, vm.Theme.Value);
        Assert.Equal(Themes.Hero, Avalonia.Application.Current!.RequestedThemeVariant);

        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeChoice.Dracula, vm.Theme.Value);
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_search_leaves_no_empty_group_and_no_rule_over_the_first_line() => Ui(() =>
    {
        Tr.Instance.Use("pt-BR");
        var vm = new SettingsViewModel(new AppSettings(), hasToken: true, NoAiTools());
        var window = OpenSettings(vm, "recordings");
        List<StackPanel> Groups() => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<StackPanel>().Where(p => p.Classes.Contains("group") && p.IsEffectivelyVisible).ToList();
        List<Border> Lines(StackPanel group) => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(group).OfType<Border>().Where(b => b.Classes.Contains("line") && b.IsVisible).ToList();
        Assert.Equal(4, Groups().Count);

        foreach (var query in new[] { "", "aviso", "teams" })
        {
            vm.Search = query;
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(Groups());
            Assert.All(Groups(), g => Assert.Equal([0, .. Lines(g).Skip(1).Select(_ => 1)], Lines(g).Select(l => (int)l.BorderThickness.Top)));
        }

        vm.Search = "tempo do aviso";
        Dispatcher.UIThread.RunJobs();
        Assert.Single(Lines(Assert.Single(Groups())));
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task Voice_recognition_says_why_it_cannot_be_turned_on() => Ui(() =>
    {
        Tr.Instance.Use("pt-BR");
        var vm = new SettingsViewModel(new AppSettings { Diarization = { Enabled = false } }, hasToken: true, NoAiTools());
        var window = OpenSettings(vm, "voices");
        var why = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>().Single(t => t.Text == "Ligue antes a identificação de falantes.");
        Assert.True(why.IsVisible);
        vm.DiarizationEnabled = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(why.IsVisible);
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_token_step_by_step_shows_until_a_working_token_is_saved() => Ui(async () =>
    {
        Tr.Instance.Use("pt-BR");
        var store = new FakeSettingsStore { Check = TokenCheck.Invalid };
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: false, NoAiTools(), store);
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == "speakers");
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(store.Calls); // no token: nothing to ask
        Assert.True(vm.ShowSteps && vm.ShowTokenBox);
        Screenshot(window, "settings-token-steps");

        vm.Token = "hf_errado";
        await vm.SaveTokenCommand.ExecuteAsync(null);
        Assert.Equal(["check hf_errado"], store.Calls); // not saved
        Assert.False(vm.HasToken);
        Assert.Contains("não reconheceu", vm.TokenMessage);

        store.Check = TokenCheck.TermsNotAccepted;
        vm.Token = "hf_bom";
        await vm.SaveTokenCommand.ExecuteAsync(null);
        Assert.Equal("token hf_bom", store.Calls[^1]);
        Assert.True(vm.HasToken);
        Assert.Equal("", vm.Token);
        Assert.True(vm.ShowSteps && vm.TokenProblem && !vm.ShowTokenBox); // the terms are still missing
        Assert.Contains("passo 2", vm.TokenMessage);

        store.Check = TokenCheck.Ok;
        await vm.CheckTokenCommand.ExecuteAsync(null);
        Assert.Equal("check saved", store.Calls[^1]);
        Assert.True(vm.TokenOk);
        Assert.False(vm.ShowSteps);
        Dispatcher.UIThread.RunJobs();
        Screenshot(window, "settings-token-ok");

        await vm.RemoveTokenCommand.ExecuteAsync(null);
        Assert.Equal("token removed", store.Calls[^1]);
        Assert.True(vm.ShowSteps && vm.ShowTokenBox);
        window.Close();
    });

    [Fact]
    public Task Voice_profiles_and_the_system_status_are_pages_of_the_settings() => Ui(async () =>
    {
        Tr.Instance.Use("pt-BR");
        var store = new FakeSettingsStore();
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, NoAiTools(), store);
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == "voices");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Ana Souza", "Bruno"], vm.Profiles.Select(p => p.Name));
        Assert.Equal("3 gravações", vm.Profiles[0].RecordingsText);
        await vm.Profiles[1].DeleteCommand.ExecuteAsync(null);
        Assert.Equal("delete Bruno", store.Calls[^1]);
        Assert.Equal(["Ana Souza"], vm.Profiles.Select(p => p.Name));

        vm.Category = vm.Categories.Single(c => c.Key == "system");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Microfone", "Aceleração"], vm.Checks.Select(c => c.Title));
        Assert.Equal("Microfone USB", vm.Checks[0].Detail);
        Screenshot(window, "settings-system");
        window.Close();
    });

    [Fact]
    public Task An_English_only_model_and_another_language_never_go_together() => Ui(() =>
    {
        var store = new FakeSettingsStore();
        var settings = store.Current.Clone();
        settings.Transcription.Language = "pt";
        settings.Transcription.Model = "small.en"; // as an older build could save
        var vm = new SettingsViewModel(settings, hasToken: true, NoAiTools(), store);
        Assert.Equal("en", vm.Language.Value);
        vm.Language = vm.Languages.Single(l => l.Value == "pt");
        Assert.Equal("small", vm.WhisperModel.Value);
        vm.WhisperModel = vm.WhisperModelChoices.Single(m => m.Value == "base.en");
        Assert.Equal("en", vm.Language.Value);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_notice_corner_and_screen_are_chosen_in_the_settings_and_saved() => Ui(() =>
    {
        var store = new FakeSettingsStore();
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, NoAiTools(), store, screens: ["Screen 1 (main)", "Screen 2"]);
        Assert.Equal(UiSettings.OtherScreen, vm.NoticeScreen.Value); // by default: not where the meeting is (it may be shared)
        Assert.Equal(NoticeCorner.BottomRight, vm.NoticeCorner.Value);
        Assert.Equal(4, vm.NoticeScreens.Count);
        Assert.True(vm.HasSeveralScreens);
        // one screen: there is nothing to choose, so the box is not shown
        Assert.False(new SettingsViewModel(store.Current.Clone(), hasToken: true, NoAiTools(), store, screens: ["Screen 1 (main)"]).HasSeveralScreens);
        Assert.False(new SettingsViewModel(store.Current.Clone(), hasToken: true, NoAiTools(), store).HasSeveralScreens);

        vm.NoticeScreen = vm.NoticeScreens[3];
        vm.NoticeCorner = vm.NoticeCorners.Single(c => c.Value == NoticeCorner.TopLeft);
        var saved = vm.Apply(new AppSettings());
        Assert.Equal(1, saved.Ui.NoticeScreen);
        Assert.Equal(NoticeCorner.TopLeft, saved.Ui.NoticeCorner);

        Assert.Equal(15, vm.NoticeSeconds);
        vm.NoticeSeconds = 40;
        Assert.Equal(40, vm.Apply(new AppSettings()).Ui.NoticeSeconds);
        vm.NoticeSeconds = 1; // below the least
        Assert.Equal(UiSettings.MinNoticeSeconds, vm.Apply(new AppSettings()).Ui.NoticeSeconds);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_notice_stays_off_the_screen_that_has_the_meeting()
    {
        PixelRect[] two = [new(0, 0, 2560, 1440), new(2560, 0, 1920, 1080)];
        (int, int)? onFirst = (1000, 700), onSecond = (3000, 500);
        // by default: the other screen, whichever has the meeting
        Assert.Equal(1, NoticePlacement.ScreenIndex(two, 0, UiSettings.OtherScreen, onFirst));
        Assert.Equal(0, NoticePlacement.ScreenIndex(two, 0, UiSettings.OtherScreen, onSecond));
        // one screen only, or the meeting not found: the main one
        Assert.Equal(0, NoticePlacement.ScreenIndex(two[..1], 0, UiSettings.OtherScreen, (100, 100)));
        Assert.Equal(0, NoticePlacement.ScreenIndex(two, 0, UiSettings.OtherScreen, null));
        // the meeting's screen, or one picked by hand
        Assert.Equal(1, NoticePlacement.ScreenIndex(two, 0, UiSettings.MeetingScreen, onSecond));
        Assert.Equal(1, NoticePlacement.ScreenIndex(two, 0, 1, onFirst));
        Assert.Equal(0, NoticePlacement.ScreenIndex(two, 0, 5, onFirst)); // a screen that is gone: as if none was picked, here the meeting's
    }

    [Fact]
    public void A_notice_goes_to_the_chosen_corner_of_the_work_area()
    {
        var area = new PixelRect(100, 50, 1920, 1000);
        var size = new PixelSize(360, 160);
        Assert.Equal(new PixelPoint(100 + 1920 - 360 - 12, 50 + 1000 - 160 - 12), NoticePlacement.Corner(area, size, 12, NoticeCorner.BottomRight));
        Assert.Equal(new PixelPoint(112, 50 + 1000 - 160 - 12), NoticePlacement.Corner(area, size, 12, NoticeCorner.BottomLeft));
        Assert.Equal(new PixelPoint(100 + 1920 - 360 - 12, 62), NoticePlacement.Corner(area, size, 12, NoticeCorner.TopRight));
        Assert.Equal(new PixelPoint(112, 62), NoticePlacement.Corner(area, size, 12, NoticeCorner.TopLeft));
    }

    /// MCP clients in an empty temporary profile: tests never touch the real tools' files.
    static McpIntegrationViewModel NoAiTools(string? home = null)
    {
        home ??= Directory.CreateTempSubdirectory("home_").FullName;
        return new McpIntegrationViewModel(Witnix.Core.Integrations.McpClient.All(home, Path.Combine(home, "AppData")), typeof(MainWindowTests).Assembly.Location);
    }

    [Fact]
    public Task Ai_tools_found_are_installed_and_removed_from_settings() => Ui(async () =>
    {
        Tr.Instance.Use("pt-BR");
        var home = Directory.CreateTempSubdirectory("home_").FullName;
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        File.WriteAllText(Path.Combine(home, ".claude.json"), "{}");
        var mcp = NoAiTools(home);
        var settings = new SettingsViewModel(new AppSettings(), hasToken: false, mcp);
        var window = new SettingsWindow(settings);
        window.Show();
        settings.Category = settings.Categories.Single(c => c.Key == "mcp");

        var cursor = mcp.Clients.Single(c => c.Name == "Cursor");
        Assert.Equal("Não instalado", cursor.StatusText);
        Assert.False(mcp.Clients.Single(c => c.Name == "Windsurf").CanAct);

        cursor.ActCommand.Execute(null);
        Assert.Equal("Instalado", cursor.StatusText);
        Assert.Equal("Remover", cursor.ActionText);
        Assert.Contains(mcp.ServerExe.Replace("\\", "\\\\"), File.ReadAllText(Path.Combine(home, ".cursor", "mcp.json")));
        Assert.StartsWith("Cursor: pronto", mcp.Message);
        mcp.Clients.Single(c => c.Name == "Claude Code").ActCommand.Execute(null);

        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<ScrollViewer>().First().ScrollToEnd();
        Screenshot(window, "settings-mcp");

        cursor.ActCommand.Execute(null);
        Assert.Equal("Não instalado", cursor.StatusText);
        window.Close();
        Directory.Delete(home, recursive: true);
        await Task.CompletedTask;
    });
}
