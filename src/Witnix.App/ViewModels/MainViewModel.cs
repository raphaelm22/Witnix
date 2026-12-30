using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using StreamJsonRpc;

namespace Witnix.App.ViewModels;

/// The main window: the record button and its devices, the recordings list, the job status and
/// the recording shown on the right. Host events arrive on RPC threads; `post` puts them on
/// the UI thread.
public sealed partial class MainViewModel : ObservableObject, ISettingsStore
{
    readonly IHostApi host;
    readonly Action<Action> post;
    readonly IAudioPlayer? player;
    AppSettings settings = new();

    public ObservableCollection<RecordingItem> Recordings { get; } = [];

    /// The list as shown: date headings and recordings, newest first.
    public ObservableCollection<ListEntry> Entries { get; } = [];

    public ObservableCollection<AudioEndpoint> Microphones { get; } = [];
    public ObservableCollection<AudioEndpoint> Outputs { get; } = [];
    public ObservableCollection<AudioEndpoint> SecondMicrophones { get; } = [];
    static AudioEndpoint NoSecondMic => new("", Tr.Get("devices.no_second_mic"), false);

    /// Every tag in the library with how many recordings have it; one can filter the list.
    public ObservableCollection<TagFilter> TagFilters { get; } = [];

    public bool ShowingAll => !Filtering;
    public bool HasTags => TagFilters.Count > 0;
    public string ListTitle => Filtering ? Tr.Format("list_filter.summary", matches, Tr.Plural("count.recordings", Recordings.Count)) : Tr.Get("nav.all");
    public string AllCount => Recordings.Count.ToString(Tr.Culture);

    /// The window is wide enough for the notes beside the conversation.
    [ObservableProperty] public partial bool Wide { get; set; } = true;

    [ObservableProperty] public partial RecordingItem? SelectedItem { get; set; }
    [ObservableProperty] public partial RecordingViewModel? Selected { get; set; }
    [ObservableProperty] public partial AudioEndpoint? Microphone { get; set; }
    [ObservableProperty] public partial AudioEndpoint? Output { get; set; }
    [ObservableProperty] public partial AudioEndpoint? Microphone2 { get; set; }
    [ObservableProperty] public partial double MicGain { get; set; } = 1;
    [ObservableProperty] public partial string MicGainText { get; set; } = "1,0x";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOutput), nameof(SourceSummary))]
    public partial bool CaptureSystem { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOutput), nameof(SourceSummary))]
    public partial bool PerApp { get; set; }

    /// The output device matters only when capturing the whole system.
    public bool ShowOutput => CaptureSystem && !PerApp;
    [ObservableProperty] public partial string? AppWarning { get; set; }
    public ObservableCollection<AppChoice> Apps { get; } = [];

    /// What will be recorded, under the record button: "Headset + system audio".
    public string SourceSummary =>
        (Microphone?.Name ?? Tr.Get("devices.no_mic")) + (CaptureSystem ? " + " + Tr.Get(PerApp ? "devices.apps" : "devices.system") : "");

    partial void OnMicrophoneChanged(AudioEndpoint? value) => OnPropertyChanged(nameof(SourceSummary));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsRecording { get; set; }

    public bool IsIdle => !IsRecording;

    /// The recording is paused: the time is cut out of it until Resume.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCapturing))]
    public partial bool IsPaused { get; set; }

    /// Recording and not paused (the pulsing dot).
    public bool IsCapturing => IsRecording && !IsPaused;

    partial void OnIsRecordingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsCapturing));
        if (value) HostNotice = null; // an "interrupted" notice is old news once recording again
    }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string RecordButtonText { get; set; } = "";
    [ObservableProperty] public partial string Elapsed { get; set; } = "00:00";

    /// The meeting being recorded, as the Host read it from its window (NameFromMeeting).
    [ObservableProperty] public partial string? MeetingName { get; set; }

    /// A meeting started a recording by itself: the app whose meeting it is, and its name if known.
    public event Action<string, string?>? AutoRecordingStarted;
    [ObservableProperty] public partial bool MicMuted { get; set; }

    /// The recording in progress, or the one just stopped until its transcript arrives.
    [ObservableProperty] public partial LiveSession? Live { get; set; }

    /// The job in full, for the tips: "Transcribing 3/7 · GPU".
    [ObservableProperty] public partial string JobText { get; set; } = "";
    [ObservableProperty] public partial double JobProgress { get; set; }

    /// What is being done, and how much of it ("42%"), for the recording it is done to.
    [ObservableProperty] public partial string JobStage { get; set; } = "";
    [ObservableProperty] public partial string JobPercent { get; set; } = "";
    [ObservableProperty] public partial bool JobIndeterminate { get; set; }
    [ObservableProperty] public partial bool HasJob { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? Warning { get; set; }
    /// The updates button; set by the window once the app is installed and connected.
    [ObservableProperty] public partial UpdateViewModel? Updates { get; set; }
    [ObservableProperty] public partial MeetingEndPrompt? MeetingEnd { get; set; }
    [ObservableProperty] public partial string MeetingEndText { get; set; } = "";

    public bool HasRecordings => Recordings.Count > 0;

    DateTime? recordingStartedUtc;
    HostState? lastState;

    /// The one being recorded now: the Host leaves it out of a delete.
    public bool IsBeingRecorded(RecordingItem item) =>
        string.Equals(item.Directory, lastState?.RecordingDirectory, StringComparison.OrdinalIgnoreCase);
    List<string> knownNames = [];

    public MainViewModel(IHostApi host, Action<Action> post, IAudioPlayer? player)
    {
        this.host = host;
        this.post = post;
        this.player = player;
        RecordButtonText = Tr.Get("record.start");
        host.StateChanged += (_, s) => post(() => Apply(s));
        host.Levels += (_, l) => post(() => OnLevels(l));
        host.RecordingChanged += (_, dir) => post(() => OnRecordingChanged(dir));
        host.LiveTranscript += (_, u) => post(() =>
        {
            if (Live is { } live && string.Equals(live.Directory, u.RecordingDirectory, StringComparison.OrdinalIgnoreCase)) live.Add(u);
            // the last steps of a run may end after the meeting
            if (Selected is { Live: { Restored: true } restored } && string.Equals(restored.Directory, u.RecordingDirectory, StringComparison.OrdinalIgnoreCase)) restored.Add(u);
        });
        FollowLook(new(this));
    }

    /// The theme and the language outlive every view model: they hold it weakly, or none of those
    /// the tests make would ever go, and each change of language would redo them all.
    static void FollowLook(WeakReference<MainViewModel> weak)
    {
        Themes.Changed += OnTheme;
        Tr.Instance.Changed += OnLanguage;

        void OnTheme()
        {
            if (weak.TryGetTarget(out var vm)) vm.post(vm.OnThemeChanged);
            else Themes.Changed -= OnTheme;
        }

        void OnLanguage()
        {
            if (weak.TryGetTarget(out var vm)) vm.post(vm.OnLanguageChanged);
            else Tr.Instance.Changed -= OnLanguage;
        }
    }

    void OnThemeChanged()
    {
        Selected?.RefreshColors();
        ShowPeople(); // their avatars
    }

    /// Test seam: runs on the thread that read the library, before the list gets it.
    internal Action? AfterLibraryRead;

    public async Task LoadAsync()
    {
        settings = await host.GetSettingsAsync();
        ReadView();
        var devices = await host.ListDevicesAsync();
        Microphones.Clear();
        foreach (var m in Shown(devices.Microphones)) Microphones.Add(m);
        Outputs.Clear();
        foreach (var o in Shown(devices.Outputs)) Outputs.Add(o);
        Microphone = Microphones.FirstOrDefault(m => m.Name == settings.Audio.LastMic) ?? StandIn(Microphones);
        missedMic = settings.Audio.LastMic is { Length: > 0 } last && Microphone?.Name != last ? (last, Microphone?.Id) : null;
        Output = StandIn(Outputs);
        FillSecondMicrophones();
        Microphone2 = (settings.Audio.MicCount == 2 ? SecondMicrophones.FirstOrDefault(m => m.Name == settings.Audio.LastMic2) : null) ?? SecondMicrophones[0];
        MicGain = settings.Audio.MicGain;
        PerApp = settings.Audio.CaptureMode == CaptureMode.PerApp;
        await RefreshAppsAsync();
        await ReloadRecordingsAsync();
        Apply(await host.GetStateAsync());
        await LoadKnownNamesAsync();
        if (Live is { } live && await host.GetLiveTranscriptAsync() is { } sofar) live.Add(sofar);
    }

    IEnumerable<AudioEndpoint> Shown(IEnumerable<AudioEndpoint> devices) => devices.Where(d => !settings.Audio.HiddenDevices.Contains(d.Name));

    static AudioEndpoint? StandIn(IReadOnlyCollection<AudioEndpoint> devices) => devices.FirstOrDefault(d => d.IsDefault) ?? devices.FirstOrDefault();

    /// The microphone the user has used and that is not connected, and the id of the one selected
    /// in its place: it is selected again when it comes back, unless another was chosen meanwhile.
    (string Name, string? InItsPlace)? missedMic;

    /// The devices as they are now: what was connected after the app opened shows up, and what was
    /// unplugged goes. The choices stay, but for one that is gone; a selected output that is the
    /// system's default follows it to another device, as the sound does.
    /// Not while recording: then the panel shows what is being recorded.
    internal async Task RefreshDevicesAsync()
    {
        AudioDevices found;
        try
        {
            found = await host.ListDevicesAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            return; // the next look finds them
        }
        if (IsRecording || chosen is not null) return;
        var (mics, outputs) = (Shown(found.Microphones).ToList(), Shown(found.Outputs).ToList());
        if (!Microphones.SequenceEqual(mics))
        {
            var had = Microphone;
            var second = Microphone2?.Id;
            if (missedMic is { } gone && gone.InItsPlace != had?.Id) missedMic = null; // the user chose another
            var back = mics.FirstOrDefault(m => m.Name == missedMic?.Name);
            var next = back ?? mics.FirstOrDefault(m => m.Id == had?.Id);
            if (next is null)
            {
                next = StandIn(mics);
                if ((missedMic?.Name ?? had?.Name) is { } name) missedMic = (name, next?.Id);
            }
            else if (back is not null) missedMic = null;
            Replace(Microphones, mics);
            Microphone = next;
            FillSecondMicrophones(second);
        }
        if (!Outputs.SequenceEqual(outputs))
        {
            var had = Output;
            Replace(Outputs, outputs);
            Output = (had is { IsDefault: false } ? outputs.FirstOrDefault(o => o.Id == had.Id) : null) ?? StandIn(outputs);
        }

        static void Replace(ObservableCollection<AudioEndpoint> list, List<AudioEndpoint> now)
        {
            list.Clear();
            foreach (var d in now) list.Add(d);
        }
    }

    void FillSecondMicrophones() => FillSecondMicrophones(Microphone2?.Id);

    void FillSecondMicrophones(string? keep)
    {
        SecondMicrophones.Clear();
        SecondMicrophones.Add(NoSecondMic);
        foreach (var m in Microphones) SecondMicrophones.Add(m);
        Microphone2 = SecondMicrophones.FirstOrDefault(m => m.Id == keep) ?? SecondMicrophones[0];
    }

    /// Names for the speaker box to suggest: voice profiles and names given in any recording.
    async Task LoadKnownNamesAsync()
    {
        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            foreach (var p in await host.ListVoiceProfilesAsync()) names.Add(p.Name);
        }
        catch (Exception) { /* suggestions only */ }
        foreach (var n in Recordings.SelectMany(r => r.Participants)) names.Add(n);
        knownNames = names.Order(StringComparer.CurrentCulture).ToList();
    }

    Task loading = Task.CompletedTask;
    int loads;

    /// While the library is being read: the folders that changed, to read again once it is in.
    HashSet<string>? changedWhileLoading;

    /// The recording in progress, when it started before the list had it.
    string? selectWhenLoaded;

    public Task ReloadRecordingsAsync() => loading = LoadLibraryAsync(++loads);

    /// Reads every recording off the UI thread and puts them in the list. A later call wins.
    async Task LoadLibraryAsync(int load)
    {
        changedWhileLoading ??= new(StringComparer.OrdinalIgnoreCase);
        var root = settings.Output.Directory;
        var items = Recordings.ToDictionary(r => r.Directory, StringComparer.OrdinalIgnoreCase);
        var had = items.ToDictionary(p => p.Key, p => p.Value.Data, StringComparer.OrdinalIgnoreCase);
        var hook = AfterLibraryRead;
        try
        {
            var read = await Task.Run(() =>
            {
                // full paths, as the Host names the folders that change
                var found = !Directory.Exists(root) ? [] : Directory.GetDirectories(Path.GetFullPath(root), RecordingFolder.Prefix + "*")
                    .Select(d => (Directory: d, Data: RecordingData.Read(d, had.GetValueOrDefault(d), retry: true)))
                    .Where(r => r.Data is not null).OrderByDescending(r => r.Data!.StartedAt).ToList();
                hook?.Invoke();
                return found;
            });
            if (load != loads)
            {
                await loading;
                return;
            }
            var keep = SelectedItem?.Directory;
            var first = Recordings.Count == 0;
            Recordings.Clear();
            foreach (var (directory, data) in read)
            {
                // the same recording keeps its row's object: the selection and the open view hold it
                var item = items.GetValueOrDefault(directory) ?? new RecordingItem(directory);
                // a held file read in the background says less than what a change brought meanwhile
                if (item.Data is null || !data!.Unread || !changedWhileLoading!.Contains(directory)) item.Data = data;
                item.Show();
                Recordings.Add(item);
            }
            ShowLibrary();
            SelectedItem = Find(keep) ?? Recordings.FirstOrDefault(Visible);

            var changed = changedWhileLoading;
            changedWhileLoading = null;
            foreach (var dir in changed) OnRecordingChanged(dir);
            if (Find(selectWhenLoaded) is { } live)
            {
                SelectedItem = live;
                Reveal();
            }
            selectWhenLoaded = null;
            // not on a reload: that would open again what the user closed
            if (first && FoldersView) ShowOpenFolder();
            if (lastState is { } state) ShowJob(state);
            UpdateCanContinue();
        }
        finally
        {
            if (load == loads) changedWhileLoading = null;
        }
    }

    RecordingItem? Find(string? dir) => Recordings.FirstOrDefault(r => string.Equals(r.Directory, dir, StringComparison.OrdinalIgnoreCase));

    /// What follows from the recordings in the list: their status, tags, headings and count.
    void ShowLibrary()
    {
        UpdateQueueStatus();
        RebuildTags();
        RebuildPeople();
        RebuildEntries();
        OnPropertyChanged(nameof(HasRecordings));
        OnPropertyChanged(nameof(AllCount));
    }

    /// A recording the list does not have yet: only it is read, and takes its place by date.
    void Add(string dir)
    {
        var root = settings.Output.Directory;
        if (!Directory.Exists(root) || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(dir)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase)) return;
        if (!Path.GetFileName(dir).StartsWith(RecordingFolder.Prefix, StringComparison.OrdinalIgnoreCase)) return;
        if (!Directory.Exists(dir) || RecordingItem.Read(dir) is not { } added) return;
        var at = 0;
        while (at < Recordings.Count && Recordings[at].StartedAt >= added.StartedAt) at++;
        Recordings.Insert(at, added);
        ShowLibrary();
        SelectedItem ??= Recordings.FirstOrDefault(Visible);
    }

    /// The tags of every recording, most used first; the first spelling seen wins.
    void RebuildTags()
    {
        var counts = Recordings.SelectMany(r => r.Tags).GroupBy(t => t, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Name: g.First(), Count: g.Count()))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (!counts.SequenceEqual(TagFilters.Select(t => (t.Name, t.Count))))
        {
            TagFilters.Clear();
            foreach (var (name, count) in counts) TagFilters.Add(new TagFilter(name, count, FilterByTag, PickTag));
            OnPropertyChanged(nameof(HasTags));
            OnPropertyChanged(nameof(ShowingTagsSplit));
            OnPropertyChanged(nameof(TagCount));
            OnPropertyChanged(nameof(TagCountTip));
        }
        if (chosenTags.RemoveWhere(n => !TagFilters.Any(t => SameTag(t.Name, n))) > 0) filter = new(FilterText, chosenPeople, chosenTags);
        foreach (var t in TagFilters) t.IsActive = chosenTags.Contains(t.Name);
    }

    static bool SameTag(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

    /// A tag in the sidebar: shows only its recordings, or all again when it was the one.
    void FilterByTag(TagFilter tag) => ActiveTag = ActiveTag is { } a && SameTag(a, tag.Name) ? null : tag.Name;

    [RelayCommand]
    void ShowAll()
    {
        ClearSearch();
        ClearListFilter();
    }

    /// "Recording now" in the sidebar: the recording in progress.
    [RelayCommand]
    void ShowLive() => GoTo(Recordings.FirstOrDefault(r => r.IsRecording));

    /// The folded sidebar's mark of a job: the recording it is about, which says how far it is.
    [RelayCommand]
    void ShowRunning() => GoTo(Recordings.FirstOrDefault(r => r.IsRunning));

    void GoTo(RecordingItem? item)
    {
        if (item is null) return;
        ClearSearch();
        if (!Visible(item)) ClearListFilter();
        SelectedItem = item;
        Reveal();
    }

    partial void OnWideChanged(bool value)
    {
        if (Selected is { } s) s.Wide = value;
    }

    bool rebuilding;

    // by key, so that a heading is the same row from one rebuild to the next
    readonly Dictionary<string, RecordingGroup> groups = [];

    /// The headings collapsed, while the app is open.
    readonly HashSet<string> collapsed = [];

    [RelayCommand]
    void ToggleGroup(RecordingGroup group)
    {
        if (!collapsed.Remove(group.Key)) collapsed.Add(group.Key);
        RebuildEntries();
    }

    /// The rows of the view in use: headings between recordings of different days (Today,
    /// Yesterday, the weekday, Last week, the month), or the folders and their recordings.
    void RebuildEntries()
    {
        // the list may drop the selection while its rows change: it is put back after
        var keep = SelectedItem;
        ShowRows();
        // one the filter hides stays open
        SelectedItem = keep is not null && Recordings.Contains(keep) && (!Visible(keep) || FoldersView || Entries.Contains(keep)) ? keep : null;
    }

    void ShowRows()
    {
        List<ListEntry> tree = [], loose = [];
        if (FoldersView)
        {
            Sync(Entries, []);
            BuildFolderRows(out tree, out loose);
        }
        Sync(TreeRows, tree);
        Sync(LooseRows, loose);
        if (!FoldersView) SyncEntries(SelectedItem);
        Mark();
        ShowFilterState();
    }

    /// A collapsed heading hides its recordings, all but the selected one: that stays in sight.
    void SyncEntries(RecordingItem? selected)
    {
        var wanted = new List<ListEntry>();
        RecordingGroup? group = null;
        foreach (var r in Recordings.Where(Visible))
        {
            var (key, title, when) = RecordingGroup.For(r.StartedAt, DateTime.Now, Tr.Culture);
            if (key != group?.Key)
            {
                if (!groups.TryGetValue(key, out group)) groups[key] = group = new RecordingGroup(key);
                group.Title = title;
                group.Count = 0;
                group.IsCollapsed = collapsed.Contains(key);
                wanted.Add(group);
            }
            group.Count++;
            r.SetWhen(when);
            if (!group.IsCollapsed || r == selected) wanted.Add(r);
        }
        Sync(Entries, wanted);
    }

    // only what differs: the rows that stay keep their containers and the list its place
    void Sync(ObservableCollection<ListEntry> rows, List<ListEntry> wanted)
    {
        rebuilding = true;
        try
        {
            var stay = wanted.ToHashSet();
            for (var i = rows.Count - 1; i >= 0; i--)
                if (!stay.Contains(rows[i])) rows.RemoveAt(i);
            for (var i = 0; i < wanted.Count; i++)
            {
                if (i < rows.Count && rows[i] == wanted[i]) continue;
                var at = rows.IndexOf(wanted[i]);
                if (at < 0) rows.Insert(i, wanted[i]);
                else rows.Move(at, i);
            }
        }
        finally
        {
            rebuilding = false;
        }
    }

    // a row hidden by its collapsed heading joins the list before the list is told to select it
    partial void OnSelectedItemChanging(RecordingItem? value)
    {
        if (!rebuilding && !FoldersView && value is not null && collapsed.Count > 0 && !Entries.Contains(value)) SyncEntries(value);
    }

    partial void OnSelectedItemChanged(RecordingItem? value)
    {
        if (rebuilding) return;
        // chosen from outside the lists: it takes the place of what was selected in them
        if (value is null || !Marked.Contains(value))
        {
            picking = false;
            SetMarked(value is not null && Shown().Contains(value) ? [value] : []);
        }
        // the row left behind is hidden again, once the list is done with this selection
        if (value is not null && collapsed.Count > 0 && !FoldersView) post(RebuildEntries);
        // the same recording (the list was reloaded): the open view keeps what is being typed
        if (value is not null && Selected is { } open && string.Equals(open.Folder.Directory, value.Directory, StringComparison.OrdinalIgnoreCase)) return;
        // chosen without the focus leaving the notes (a key, a link to a recording): they are saved all the same
        Selected?.SaveNotesCommand.Execute(null);
        KeepUnsaved(Selected);
        Selected?.Detach();
        Selected = value is null ? null : Reopen(value) ?? new RecordingViewModel(host, value.Directory, player, () => knownNames, () => TagFilters.Select(t => t.Name).ToList())
        {
            Item = value,
            Wide = Wide,
            NotesPanelWidth = NotesWidth,
            MeetingName = MeetingNameOf(value.Directory),
            Prompt = PromptViewOf(value.Directory),
        };
        AttachLive();
        UpdateCanContinue();
        ShowFinalEngine();
        if (Selected is { } shown) _ = RestoreDraftAsync(shown);
    }

    /// The live view's button: live transcription on or off, with the Host's refusal shown.
    async Task SetLiveTranscriptionAsync(bool on)
    {
        try
        {
            await host.SetLiveTranscriptionAsync(on);
        }
        catch (Exception e)
        {
            Error = on ? Tr.Format("live.start_failed", e.Message) : e.Message;
        }
    }

    /// The live view goes to the recording it belongs to.
    void AttachLive()
    {
        if (Selected is { } rec)
            rec.Live = Live is { } live && string.Equals(live.Directory, rec.Folder.Directory, StringComparison.OrdinalIgnoreCase) ? live
                : rec.Live is { Restored: true } restored ? restored : null;
    }

    partial void OnLiveChanged(LiveSession? value) => AttachLive();

    void OnRecordingChanged(string dir)
    {
        changedWhileLoading?.Add(dir);
        var item = Find(dir);
        if (item is null)
        {
            if (changedWhileLoading is null) Add(dir); // a new recording
            return;
        }
        var tags = item.Tags;
        var folder = item.Folder;
        var (title, participants, filtered) = (item.Title, item.Participants, Filtering);
        var marked = Marked.Contains(item);
        if (!item.Refresh()) // deleted
        {
            var next = NextAfter(item);
            Recordings.Remove(item);
            RebuildTags();
            RebuildPeople();
            RebuildEntries();
            if (SelectedItem == item) SelectedItem = next;
            // the open view goes with it (the list may have dropped the selection already)
            if (Selected is { } open && string.Equals(open.Folder.Directory, item.Directory, StringComparison.OrdinalIgnoreCase))
            {
                open.Detach();
                Selected = null;
                SelectedItem = next;
            }
            OnPropertyChanged(nameof(HasRecordings));
            OnPropertyChanged(nameof(AllCount));
            return;
        }
        UpdateQueueStatus();
        if (BatchActive) ShowBatch(); // the bar names them
        var moved = !Equals(folder, item.Folder);
        // a selected recording that moved is followed to where it went
        if (moved && marked) Expand(item.Folder);
        if (!tags.SequenceEqual(item.Tags)) RebuildTags();
        var renamed = !participants.SequenceEqual(item.Participants);
        if (renamed) RebuildPeople();
        if (!tags.SequenceEqual(item.Tags) || (moved && FoldersView) || (filtered && (moved || renamed || title != item.Title)))
        {
            RebuildEntries();
            _ = SaveViewAsync(); // following it may have opened a pane
        }
        if (Selected?.Folder.Directory == item.Directory)
        {
            Selected.Reload();
            ShowFinalEngine(); // it may have come back as a draft
        }
        LetGoOfLive(dir);
        UpdateCanContinue();
    }

    /// The live view stays until the transcript replaces it.
    void LetGoOfLive(string dir)
    {
        if (Live is { IsRecording: false } live && string.Equals(live.Directory, dir, StringComparison.OrdinalIgnoreCase) && TextArrived(live))
            Live = null;
        if (Selected is { Live.Restored: true } restored && string.Equals(restored.Folder.Directory, dir, StringComparison.OrdinalIgnoreCase)
            && TextArrived(restored.Live))
            restored.Live = null;
    }

    /// The header's "Continue recording": the open recording is stopped with WAV audio, and
    /// nothing is being recorded nor is it being transcribed.
    void UpdateCanContinue()
    {
        if (Selected is not { } rec) return;
        var item = Recordings.FirstOrDefault(r => string.Equals(r.Directory, rec.Folder.Directory, StringComparison.OrdinalIgnoreCase));
        rec.CanContinue = rec.CanBeContinued && !IsRecording && item is { IsWorking: false };
    }

    RecordingItem? NextAfter(RecordingItem item)
    {
        var i = Recordings.IndexOf(item);
        return Recordings.ElementAtOrDefault(i + 1) ?? Recordings.ElementAtOrDefault(i - 1);
    }

    // the user's own choices, kept while the device panel shows a recording's devices
    (AudioEndpoint? Mic, AudioEndpoint? Output, bool System, bool PerApp)? chosen;

    /// While recording, the device panel shows the devices being recorded (an automatic
    /// recording picks the meeting app's own, and follows it to another one); after it, the
    /// user's own choices come back.
    void ShowRecordingDevices(HostState s)
    {
        if (s.Recording == RecordingStatus.Idle)
        {
            if (chosen is { } c) (Microphone, Output, CaptureSystem, PerApp) = c;
            chosen = null;
            return;
        }
        if (s.RecordingMic is null && s.RecordingOutput is null) return;
        chosen ??= (Microphone, Output, CaptureSystem, PerApp);
        if (s.RecordingMic is { } mic) Microphone = InList(Microphones, mic);
        if (s.RecordingOutput is { } output)
        {
            Output = InList(Outputs, output);
            CaptureSystem = true;
            PerApp = false;
        }
    }

    // a device connected after the list was read joins it
    static AudioEndpoint InList(ObservableCollection<AudioEndpoint> list, AudioEndpoint device)
    {
        if (list.FirstOrDefault(d => d.Id == device.Id) is { } known) return known;
        list.Add(device);
        return device;
    }

    void Apply(HostState s)
    {
        var wasRecordingDir = lastState?.RecordingDirectory;
        var wasAutoStartedBy = lastState?.AutoStartedBy;
        var wasWorkedOn = WorkedOn(lastState).ToList();
        lastState = s;
        applyingMute = true; // the Host's own word: not to be sent back to it
        MicMuted = s.MicMuted || s.VoiceOff != VoiceOff.None; // the button turns it on either way
        applyingMute = false;
        MeetingName = s.MeetingName;
        if (s.AutoStartedBy is { } app && app != wasAutoStartedBy) AutoRecordingStarted?.Invoke(app, s.MeetingName);
        IsRecording = s.Recording != RecordingStatus.Idle;
        ShowRecordingDevices(s);
        RecordButtonText = s.Recording switch
        {
            RecordingStatus.Recording => Tr.Get("record.stop"),
            RecordingStatus.Stopping => Tr.Get("record.stopping"),
            _ => Tr.Get("record.start"),
        };
        recordingStartedUtc = s.RecordingStartedUtc;
        IsPaused = s.Recording == RecordingStatus.Recording && s.PausedAtUtc is not null;
        if (!IsRecording) Elapsed = "00:00";
        else ShowElapsed();

        // a new recording: it appears in the list, selected, with the live view
        if (s.RecordingDirectory is { } dir && !string.Equals(dir, wasRecordingDir, StringComparison.OrdinalIgnoreCase))
        {
            Live = new LiveSession(dir, SetLiveTranscriptionAsync) { TextBefore = LastTextAt(dir) };
            if (Find(dir) is null) OnRecordingChanged(dir);
            if (Find(dir) is { } recording)
            {
                SelectedItem = recording;
                Reveal();
            }
            else if (changedWhileLoading is not null) selectWhenLoaded = dir;
        }
        if (s.RecordingDirectory is { } current && Live is { } open && string.Equals(open.Directory, current, StringComparison.OrdinalIgnoreCase))
        {
            open.Show(s);
            open.Stopping = s.Recording == RecordingStatus.Stopping;
        }
        if (s.RecordingDirectory is null && Live is { IsRecording: true } live)
        {
            live.IsRecording = false;
            live.MicLevel = live.SystemLevel = 0;
            // nothing to wait for without live text: the usual "processing" view takes over
            if (!live.HasLines) Live = null;
        }

        Warning = s.DiskWrite == DiskWrite.Retrying ? Tr.Get("warning.disk_retrying")
            : s.DiskWrite == DiskWrite.Lost ? Tr.Get(s.RecordingDirectory is null ? "warning.disk_lost_saved" : "warning.disk_lost")
            : s.MicStalled ? Tr.Get("warning.mic_stalled") : s.SystemStalled ? Tr.Get("warning.system_stalled")
            : s.SystemAudioSilent ? Tr.Get("warning.system_silent") : VoiceOffText(s.VoiceOff);
        ShowHostError(s);
        MeetingEnd = s.MeetingEnd;
        UpdateMeetingEndText();
        ShowJob(s);
        ApplyPrompts(s);
        UpdateQueueStatus();
        // its files changed as the recording stopped; and what was held is tried again
        if (s.RecordingDirectory is null && wasRecordingDir is not null) OnRecordingChanged(wasRecordingDir);
        // a job that ends short of its text says what it saved while it is still in the state
        foreach (var left in wasWorkedOn.Except(WorkedOn(s), StringComparer.OrdinalIgnoreCase)) LetGoOfLive(left);
        RetryUnread();
        UpdateCanContinue();
        ShowFinalEngine();
        NotifyAlerts();
        FloatingBarChanged?.Invoke();
    }

    (string? Error, JobProblem? Problem) hostErrors;
    string? hostErrorText;

    /// The Host's error, put on screen when it changes: one closed here does not come back with
    /// the next state, and one still showing follows the language and the recording's name.
    void ShowHostError(HostState s)
    {
        var now = (s.LastError, s.JobProblem);
        if (now == hostErrors && (Error is null || Error != hostErrorText)) return;
        hostErrors = now;
        Error = hostErrorText = s.LastError ?? (s.JobProblem is { } p ? JobProblemText(p) : null);
    }

    string JobProblemText(JobProblem p)
    {
        var name = Find(p.RecordingDirectory)?.FullTitle ?? Path.GetFileName(p.RecordingDirectory);
        var key = p.Code is JobErrors.NoAudio or JobErrors.Stuck or JobErrors.EngineStopped or JobErrors.Speakers or JobErrors.SpeakerModels or JobErrors.Voices
            or JobErrors.LightEngine
            ? p.Code : JobErrors.Failed;
        return Tr.Format("job.error." + key, name, p.Detail ?? "");
    }

    /// Something that decides whether the floating bar shows may have changed: the recording,
    /// or the settings.
    public event Action? FloatingBarChanged;

    /// The settings as last read or saved.
    public UiSettings Ui => settings.Ui;

    /// The bar was dragged: that is where it comes back.
    public async Task SaveFloatingBarPositionAsync(int x, int y)
    {
        if ((settings.Ui.FloatingBarX, settings.Ui.FloatingBarY) == (x, y)) return;
        (settings.Ui.FloatingBarX, settings.Ui.FloatingBarY) = (x, y);
        await TrySaveSettingsAsync(settings);
    }

    static string? VoiceOffText(VoiceOff why) => why switch
    {
        VoiceOff.MutedInMeeting => Tr.Get("warning.voice_muted_in_meeting"),
        VoiceOff.NoMeetingMicrophone => Tr.Get("warning.voice_no_meeting_mic"),
        _ => null,
    };

    /// Nothing is heard from the microphone: it stopped, or was muted here or in the meeting.
    public bool MicAlert => IsRecording && (MicMuted || lastState?.MicStalled == true);

    public string MicAlertText => VoiceOffText(lastState?.VoiceOff ?? VoiceOff.None) ?? Tr.Get(MicMuted ? "bar.mic.muted" : "warning.mic_stalled");

    /// Nothing has come from the system audio, or it stopped coming.
    public bool SystemAlert => IsRecording && (lastState?.SystemStalled == true || lastState?.SystemAudioSilent == true);

    public string SystemAlertText => Tr.Get(lastState?.SystemStalled == true ? "warning.system_stalled" : "warning.system_silent");

    void NotifyAlerts()
    {
        OnPropertyChanged(nameof(MicAlert));
        OnPropertyChanged(nameof(MicAlertText));
        OnPropertyChanged(nameof(SystemAlert));
        OnPropertyChanged(nameof(SystemAlertText));
    }

    /// Tries again what was held. With nothing new in it, only the row is updated; the open view
    /// is read again if it could not be read whole.
    void RetryUnread()
    {
        foreach (var r in Recordings.Where(r => r.Data is { Unread: true }).ToList())
        {
            var read = RecordingData.Read(r.Directory, r.Data, retry: false);
            if (read is null || !read.SameAs(r.Data!)) OnRecordingChanged(r.Directory);
            else if (!read.Unread)
            {
                r.Data = read;
                UpdateQueueStatus();
                if (Selected is { Incomplete: true } open && open.Folder.Directory == r.Directory) open.Reload();
            }
        }
    }

    void ShowJob(HostState s)
    {
        HasJob = s.CurrentJob is not null;
        if (s.CurrentJob is { } j)
        {
            // a download counts bytes
            var count = j.Total <= 0 ? "" : j.Stage == JobStages.Downloading ? $" {100 * j.Done / j.Total}%" : $" {j.Done}/{j.Total}";
            var device = j.Device is null ? "" : $" · {j.Device}";
            JobText = $"{Tr.Get("stage." + j.Stage)}{count}{device}";
            JobProgress = j.Total > 0 ? 100.0 * j.Done / j.Total : 0;
            JobStage = Tr.Get("stage." + j.Stage);
            JobPercent = j.Total > 0 ? $"{100 * j.Done / j.Total}%" : "";
            JobIndeterminate = j.Total <= 0;
        }
        else
        {
            JobText = s.QueuedJobs.Count > 0 ? Tr.Plural("job.queued", s.QueuedJobs.Count) : "";
        }
    }

    void UpdateQueueStatus()
    {
        if (lastState is null) return;
        foreach (var r in Recordings)
        {
            r.MeetingName = MeetingNameOf(r.Directory);
            r.Interrupted = !IsBeingRecorded(r);
            var running = string.Equals(lastState.CurrentJob?.RecordingDirectory, r.Directory, StringComparison.OrdinalIgnoreCase);
            var queued = lastState.QueuedJobs.Any(q => string.Equals(q, r.Directory, StringComparison.OrdinalIgnoreCase));
            if (running || queued) r.SetWorking(Tr.Get(running ? "status.processing" : "status.queued"), running);
            else r.Show();
        }
        if (Selected is { } open)
        {
            open.MeetingName = MeetingNameOf(open.Folder.Directory);
            open.SetEmptyMessage();
        }
    }

    /// The meeting's name read so far, for the recording in progress; null for any other.
    string? MeetingNameOf(string dir) =>
        string.Equals(lastState?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase) ? lastState?.MeetingName : null;

    void OnLanguageChanged()
    {
        if (lastState is { } s) Apply(s);
        foreach (var r in Recordings) r.Show();
        UpdateQueueStatus();
        RebuildEntries();
        ShowPeople();
        OnPropertyChanged(nameof(TagCountTip));
        OnPropertyChanged(nameof(SourceSummary));
        FillSecondMicrophones();
        foreach (var a in Apps) a.Refresh();
        UpdateAppWarning();
        Selected?.Reload();
        Selected?.RefreshSpeakerNames();
        ShowFinalEngine();
    }

    void OnLevels(LevelUpdate l)
    {
        if (Live is not { IsRecording: true } live) return;
        live.MicLevel = Meter(l.Mic);
        live.SystemLevel = Meter(l.System);
        // the waveform on a square-root scale: speech moves it, unlike the dB meters that sit near the top
        live.Levels.Add((float)Math.Min(1, Math.Sqrt(Math.Max(l.Mic, l.System))));
    }

    void UpdateMeetingEndText()
    {
        if (MeetingEnd is not { } m) return;
        var left = Math.Max(0, (int)Math.Ceiling((m.DeadlineUtc - DateTime.UtcNow).TotalSeconds));
        MeetingEndText = Tr.Format("meeting_end.text", string.Join(", ", m.Apps), left);
    }

    [RelayCommand]
    Task KeepRecordingAsync() => host.AnswerMeetingEndAsync(keepRecording: true);

    [RelayCommand]
    Task StopNowAsync() => host.AnswerMeetingEndAsync(keepRecording: false);

    int ticks;

    /// The apps that play audio, keeping what is checked (by name, as saved in the settings).
    public async Task RefreshAppsAsync()
    {
        IReadOnlyList<AudioAppInfo> found;
        try
        {
            found = await host.ListAppsAsync();
        }
        catch (Exception)
        {
            return;
        }
        var checkedNames = Apps.Count > 0
            ? Apps.Where(a => a.Selected).Select(a => a.Info.Name).ToHashSet()
            : settings.Audio.SelectedApps.ToHashSet();
        Apps.Clear();
        foreach (var info in found) Apps.Add(new AppChoice(info, checkedNames.Contains(info.Name), UpdateAppWarning));
        UpdateAppWarning();
    }

    void UpdateAppWarning() => AppWarning = PerApp && Apps.Any(a => a.Selected && a.Info.Conferencing)
        ? Tr.Get("warning.conferencing_per_app")
        : null;

    partial void OnPerAppChanged(bool value) => UpdateAppWarning();

    /// Called every second by the view.
    public void Tick()
    {
        UpdateMeetingEndText();
        if (++ticks % 3 == 0 && !IsRecording)
        {
            _ = RefreshDevicesAsync();
            if (PerApp && CaptureSystem) _ = RefreshAppsAsync();
        }
        ShowElapsed();
        Selected?.Prompt?.Tick();
    }

    TimeSpan recorded;

    /// What "Insert time" writes in the open recording's notes: its place in the audio (being
    /// recorded, or where the player is), else the time of day.
    public string NoteTime()
    {
        if (Selected is { Live.IsRecording: true } live) return live.TimeStamp(live.PartStart + recorded.TotalSeconds);
        if (Selected is { Player.HasAudio: true } played) return played.TimeStamp(played.Player.Position);
        return IsRecording ? Elapsed : DateTime.Now.ToString("HH:mm");
    }

    /// The time recorded: since the start, less the pauses (it stands still while paused).
    /// Tests stop the clock.
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    void ShowElapsed()
    {
        if (recordingStartedUtc is not { } t) return;
        var now = UtcNow();
        var e = now - t - TimeSpan.FromSeconds(lastState?.PausedSeconds ?? 0) - (lastState?.PausedAtUtc is { } p ? now - p : TimeSpan.Zero);
        if (e < TimeSpan.Zero) e = TimeSpan.Zero;
        recorded = e;
        Elapsed = e.TotalHours >= 1 ? e.ToString(@"h\:mm\:ss") : e.ToString(@"mm\:ss");
        if (Live is { IsRecording: true } live) live.Elapsed = Elapsed;
    }

    /// Pauses the recording, or resumes it.
    [RelayCommand]
    async Task TogglePauseAsync()
    {
        if (lastState?.Recording != RecordingStatus.Recording) return;
        try
        {
            await host.SetPausedAsync(!IsPaused);
        }
        catch (Exception e)
        {
            Warning = e.Message;
        }
    }

    [RelayCommand]
    async Task ToggleRecordAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (lastState?.Recording == RecordingStatus.Recording)
            {
                var dir = await host.StopRecordingAsync();
                if (dir is null) Warning = Tr.Format("warning.discarded", settings.General.MinRecordingLength);
            }
            else if (lastState?.Recording != RecordingStatus.Stopping)
            {
                // Record always starts a new recording; continuing one is "Continue recording" on it
                await StartAsync(null);
            }
        }
        catch (Exception e)
        {
            Error = RecordError(e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// Stops the recording in progress and deletes it (the window has asked first).
    public async Task DiscardRecordingAsync()
    {
        if (IsBusy || lastState?.Recording != RecordingStatus.Recording) return;
        IsBusy = true;
        try
        {
            await host.DiscardRecordingAsync();
        }
        catch (Exception e)
        {
            Error = RecordError(e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// A line under the recording's title for a moment: the screenshot was added (or failed).
    [ObservableProperty] public partial string? ScreenshotStatus { get; set; }

    CancellationTokenSource? screenshotStatusCts;

    /// ScreenshotStatus is of a picture that reached the notes.
    [ObservableProperty] public partial bool ScreenshotSaved { get; set; }

    /// Takes off the screen what is not to be in a picture of it, and answers how to put it
    /// back (set by the floating bar).
    public Func<Task<Action>>? ClearScreen { get; set; }


    sealed class NoMeetingWindowException : Exception;

    /// The pixels of the screen at this position in the system's list (set by the window).
    public Func<int, (int X, int Y, int Width, int Height)?>? ScreenBounds { get; set; }

    /// The pixels of a screen region, or else of a window; tests replace it.
    internal Func<(int X, int Y, int Width, int Height)?, nint, Native.ScreenCapture.Shot?> Capture { get; set; } = (region, window) =>
        window != 0 ? Native.ScreenCapture.CaptureWindow(window)
        : region is { } r ? Native.ScreenCapture.CaptureRegion(r.X, r.Y, r.Width, r.Height) : null;

    /// A picture of the screen the user is on, saved in the recording's folder and shown in its
    /// notes (an entry under "Screenshot"). Only while a recording is in progress.
    [RelayCommand]
    public async Task ScreenshotAsync()
    {
        if (Live is not { CanDiscard: true } live) return;
        var dir = live.Directory;
        try
        {
            var screen = settings.Ui.ScreenshotScreen;
            var region = screen >= 0 ? ScreenBounds?.Invoke(screen) : null;
            // the meeting's window is found by the Host (UI Automation does not work in this NativeAOT process)
            var window = screen >= 0 ? 0 : await host.GetMeetingWindowAsync();
            if (screen < 0 && window == 0) throw new NoMeetingWindowException();
            // a window's picture too: one that cannot draw itself is taken from what is on screen
            var restore = ClearScreen is { } clear ? await clear() : null;
            string name;
            try
            {
                name = await Task.Run(() =>
                {
                    var shot = Capture(region, (nint)window);
                    return Screenshots.Save(dir, shot ?? throw new InvalidOperationException("The picture could not be taken."));
                });
            }
            finally
            {
                restore?.Invoke();
            }
            await host.AddNotesAsync(dir, Tr.Get("screenshot.title"), "Witnix", $"![]({name})");
            SetScreenshotStatus(Tr.Get("screenshot.saved"), saved: true);
        }
        catch (NoMeetingWindowException)
        {
            SetScreenshotStatus(Tr.Get("screenshot.no_window"));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("screenshot: " + e); // whatever it was, the app stays up
            SetScreenshotStatus(Tr.Get("screenshot.failed"));
        }
    }

    void SetScreenshotStatus(string text, bool saved = false)
    {
        screenshotStatusCts?.Cancel();
        var cts = screenshotStatusCts = new CancellationTokenSource();
        ScreenshotSaved = saved;
        ScreenshotStatus = text;
        _ = Task.Delay(3000, cts.Token).ContinueWith(_ => post(() => (ScreenshotStatus, ScreenshotSaved) = (null, false)), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    /// The header's "Continue recording": another part of the open recording.
    [RelayCommand]
    async Task ContinueRecordingAsync()
    {
        if (IsBusy || Selected is not { CanContinue: true } rec) return;
        IsBusy = true;
        try
        {
            await StartAsync(rec.Folder.Directory);
        }
        catch (Exception e)
        {
            Error = RecordError(e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    static string RecordError(Exception e) => Tr.Format(
        e is RemoteInvocationException { ErrorCode: HostErrors.AudioRefused } ? "error.record_refused" : "error.record", e.Message);

    async Task StartAsync(string? continueDirectory)
    {
        await RefreshDevicesAsync(); // a headset connected this very moment
        var mic2 = Microphone2 is { Id.Length: > 0 } m2 && m2.Id != Microphone?.Id ? m2 : null;
        var chosen = Apps.Where(a => a.Selected).ToList();
        if (CaptureSystem && PerApp && chosen.Count == 0)
        {
            Error = Tr.Get("error.choose_app");
            return;
        }
        await host.StartRecordingAsync(new StartRecording(Microphone?.Id, mic2?.Id, Output?.Id, CaptureSystem,
            PerApp ? chosen.SelectMany(a => a.Info.ProcessIds).ToList() : null, PerApp ? string.Join(", ", chosen.Select(a => a.Info.Name)) : null,
            continueDirectory));
        var mode = PerApp ? CaptureMode.PerApp : CaptureMode.Device;
        var names = chosen.Select(a => a.Info.Name).ToList();
        if (settings.Audio.CaptureMode != mode || (PerApp && !settings.Audio.SelectedApps.SequenceEqual(names)))
        {
            settings.Audio.CaptureMode = mode;
            if (PerApp) settings.Audio.SelectedApps = names;
            await TrySaveSettingsAsync(settings);
        }
        // remember the choice, as the Python app does
        var count = mic2 is null ? 1 : 2;
        if (settings.Audio.LastMic != Microphone?.Name || settings.Audio.MicCount != count || (mic2 is not null && settings.Audio.LastMic2 != mic2.Name))
        {
            settings.Audio.LastMic = Microphone?.Name ?? "";
            settings.Audio.MicCount = count;
            if (mic2 is not null) settings.Audio.LastMic2 = mic2.Name;
            await TrySaveSettingsAsync(settings);
        }
    }

    bool applyingMute;

    partial void OnMicMutedChanged(bool value)
    {
        if (!applyingMute) _ = host.SetMicMutedAsync(value);
        NotifyAlerts();
    }

    CancellationTokenSource? gainSave;

    /// Applied at once to a recording in progress; saved half a second after the slider stops.
    partial void OnMicGainChanged(double value)
    {
        MicGainText = value.ToString("0.0", Tr.Culture) + "x";
        _ = host.SetMicGainAsync((float)value);
        gainSave?.Cancel();
        var cts = gainSave = new CancellationTokenSource();
        _ = Task.Delay(500, cts.Token).ContinueWith(async t =>
        {
            if (t.IsCanceled || Math.Abs(settings.Audio.MicGain - value) < 1e-6) return;
            settings.Audio.MicGain = value;
            await TrySaveSettingsAsync(settings);
        }, TaskScheduler.Default);
    }

    public bool CloseToTray => settings.General.CloseToTray;

    /// The sidebar's width as dragged, within its bounds (the window narrows it further).
    public double SidebarWidth => settings.Ui.SidebarWidth == UiSettings.OldDefaultSidebarWidth ? UiSettings.DefaultSidebarWidth
        : UiSettings.Fit(settings.Ui.SidebarWidth, UiSettings.DefaultSidebarWidth, UiSettings.MinSidebarWidth, UiSettings.MaxSidebarWidth);

    /// How wide the notes may be in the window as it is (the window sets it as it is resized).
    [ObservableProperty] public partial double NotesWidthLimit { get; set; } = double.PositiveInfinity; // until the window is measured

    /// The notes' width as dragged, as much of it as the window allows.
    double NotesWidth => UiSettings.Fit(settings.Ui.NotesWidth == UiSettings.OldDefaultNotesWidth ? UiSettings.DefaultNotesWidth : settings.Ui.NotesWidth, UiSettings.DefaultNotesWidth, UiSettings.MinNotesWidth, NotesWidthLimit);

    partial void OnNotesWidthLimitChanged(double value)
    {
        if (Selected is { } s) s.NotesPanelWidth = NotesWidth;
    }

    /// The notes' edge was let go: its width is kept for every recording and the next start.
    public async Task SaveNotesWidthAsync(double width)
    {
        width = Math.Round(width);
        // as with the sidebar's: the old default means "never chosen"
        if (width == UiSettings.OldDefaultNotesWidth) width++;
        if (Math.Abs(settings.Ui.NotesWidth - width) < 1) return;
        settings.Ui.NotesWidth = width;
        await TrySaveSettingsAsync(settings);
    }

    /// The sidebar's edge was let go: its width is kept for the next start.
    public async Task SaveSidebarWidthAsync(double width)
    {
        width = Math.Round(width);
        // saved, the old default means "never chosen": one pixel more says it was
        if (width == UiSettings.OldDefaultSidebarWidth) width++;
        if (Math.Abs(settings.Ui.SidebarWidth - width) < 1) return;
        settings.Ui.SidebarWidth = width;
        await TrySaveSettingsAsync(settings);
    }

    /// What was restored from the Recycle Bin (or removed there) shows up: the app does not
    /// watch the disk, so it looks again when its window comes to the front.
    public async Task ReloadIfFoldersChangedAsync()
    {
        await loading;
        if (settings.Output.Directory is not { Length: > 0 } root) return;
        var listed = Recordings.Select(r => r.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            var changed = await Task.Run(() =>
            {
                var found = !Directory.Exists(root) ? [] : Directory.GetDirectories(Path.GetFullPath(root), RecordingFolder.Prefix + "*")
                    .Where(d => File.Exists(Path.Combine(d, RecordingFolder.MetadataFile))).ToList();
                return found.Any(d => !listed.Contains(d)) || listed.Any(d => !Directory.Exists(d));
            });
            if (changed) await ReloadRecordingsAsync();
            // the folders are the same when only the audio came back
            if (Selected is { AudioDeletedText.Length: > 0 } open && !open.Folder.AudioDeleted())
            {
                open.Reload();
                UpdateCanContinue();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a drive that went away
    }

    /// Sends them to the Recycle Bin. Returns those that cannot go there, untouched: deleting
    /// them for good takes a confirmation of its own.
    public async Task<IReadOnlyList<RecordingItem>> DeleteAsync(IReadOnlyList<RecordingItem> items)
    {
        var result = await RunDeleteAsync(items, host.DeleteRecordingsAsync);
        return items.Where(i => result?.NeedsConfirmation.Contains(i.Directory, StringComparer.OrdinalIgnoreCase) == true).ToList();
    }

    public Task DeletePermanentlyAsync(IReadOnlyList<RecordingItem> items) => RunDeleteAsync(items, host.DeletePermanentlyAsync);

    /// The player keeps the audio file open; Windows will not delete a file in use. The open
    /// recording is left as it is when it is not one of these.
    void LetGoOf(IEnumerable<string> directories)
    {
        if (Selected is { } open && directories.Contains(open.Folder.Directory, StringComparer.OrdinalIgnoreCase))
        {
            open.Detach();
            player?.Release();
        }
    }

    async Task<DeleteResult?> RunDeleteAsync(IReadOnlyList<RecordingItem> items,
        Func<IReadOnlyList<string>, CancellationToken, Task<DeleteResult>> delete)
    {
        LetGoOf(items.Select(i => i.Directory));
        try
        {
            var result = await delete(items.Select(i => i.Directory).ToList(), default);
            if (result.Errors.Count > 0) Error = Tr.Format("error.delete", string.Join("; ", result.Errors));
            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = Tr.Format("error.delete", e.Message);
            return null;
        }
        finally
        {
            Selected?.Player.Attach(); // a recording that stayed plays as before
        }
    }

    /// folders.json as last read, and the recordings folder it was read from.
    (string Root, IReadOnlyList<FolderPath> Folders) listed = ("", []);

    /// Every folder: the listed ones and those recordings are in. A held list is not an empty
    /// one: what was read before stays.
    public IReadOnlyList<FolderPath> Folders()
    {
        var root = settings.Output.Directory;
        if (FolderList.TryRead(root) is { } read) listed = (root, read);
        else if (listed.Root != root) listed = (root, []);
        return FolderPath.Union(listed.Folders, Recordings.Select(r => r.Folder).OfType<FolderPath>());
    }

    /// What the last move did, said at the bottom of the window with a way back.
    [ObservableProperty] public partial string? MoveNotice { get; set; }

    // the way back and the way on of what the notice says
    Func<Task<int>>? undo;
    Func<Task>? retry;
    public bool CanUndoMove => undo is not null;
    public bool CanRetry => retry is not null;
    CancellationTokenSource? moveNoticeCts;

    /// How long the notice stays; tests shorten it.
    internal TimeSpan NoticeTime = TimeSpan.FromSeconds(8);

    /// False when nothing moved.
    public async Task<bool> MoveAsync(IReadOnlyList<RecordingItem> items, FolderPath? folder)
    {
        FolderChange change;
        try
        {
            change = await host.MoveToFolderAsync(items.Select(i => i.Directory).ToList(), folder?.ToString());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = Tr.Format("error.move", e.Message);
            return false;
        }
        if (change.Failed > 0) Error = Tr.Plural("error.move_some", change.Failed);
        if (change.Moved.Count == 0) return false;
        if (FoldersView) RebuildEntries(); // the list of folders may have a new one
        var name = FolderPath.Parse(change.Folder)?.Name ?? Tr.Get("folder.none");
        Notify(Tr.Format(change.Moved.Count == 1 ? "folder.moved.one" : "folder.moved.other", change.Moved.Count, name), undo: () => host.UndoMoveAsync(change));
        return true;
    }

    /// What was just done, at the bottom of the window for a while; with something left to try
    /// again, until it is closed.
    void Notify(string text, Func<Task<int>>? undo = null, Func<Task>? retry = null)
    {
        (this.undo, this.retry) = (undo, retry);
        MoveNotice = text;
        OnPropertyChanged(nameof(CanUndoMove));
        OnPropertyChanged(nameof(CanRetry));
        moveNoticeCts?.Cancel();
        var cts = moveNoticeCts = new CancellationTokenSource();
        if (retry is not null) return;
        _ = Task.Delay(NoticeTime, cts.Token).ContinueWith(_ => post(() =>
        {
            if (moveNoticeCts == cts) DismissMoveNotice(); // not a newer notice, shown while this waited
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    public void NotesCopied() => Notify(Tr.Get("notes.copied"));

    [RelayCommand]
    async Task UndoMoveAsync()
    {
        if (undo is not { } back) return;
        DismissMoveNotice();
        try
        {
            if (await back() is > 0 and var failed) Error = Tr.Plural("error.move_some", failed);
            if (FoldersView) RebuildEntries();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = Tr.Format("error.move", e.Message);
        }
    }

    [RelayCommand]
    async Task RetryAsync()
    {
        if (retry is not { } again) return;
        DismissMoveNotice();
        Error = null;
        await again();
    }

    [RelayCommand]
    void DismissMoveNotice()
    {
        moveNoticeCts?.Cancel();
        (undo, retry) = (null, null);
        MoveNotice = null;
    }

    public Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync() => host.ListVoiceProfilesAsync();
    public Task DeleteVoiceProfileAsync(string name) => host.DeleteVoiceProfileAsync(name);
    public Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync() => host.GetSystemStatusAsync();

    [RelayCommand]
    Task CancelJobAsync() => host.CancelJobAsync();

    [RelayCommand]
    Task ReprocessAsync() => EnqueueSelectedAsync(bestQuality: false);

    /// With Whisper, whatever the settings say: for a meeting that matters.
    [RelayCommand]
    Task ReprocessBestAsync() => EnqueueSelectedAsync(bestQuality: true);

    /// What the menu says of it, with the download when its model is not on disk yet.
    public async Task<string> RedoBestTextAsync()
    {
        try
        {
            var status = await host.GetModelsStatusAsync(bestQuality: true);
            var missing = status.Models.Where(m => ModelsStatus.IsForTranscription(m.Name) && !m.Present).Sum(m => m.Bytes);
            if (missing > 0) return Tr.Format("recording.reprocess_best.download", SetupViewModel.FormatSize(missing));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("best quality download not known: " + e.Message);
        }
        return Tr.Get("recording.reprocess_best");
    }

    async Task EnqueueSelectedAsync(bool bestQuality)
    {
        if (SelectedItem is not { } item) return;
        if (new RecordingFolder(item.Directory).AudioDeleted())
        {
            Error = Tr.Get("error.audio_deleted");
            return;
        }
        try
        {
            await host.EnqueueAsync(item.Directory, bestQuality);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = e.Message; // the Host refuses while the audio is being deleted
        }
    }

    /// The Host forgets its own too, or it would be back the next time the app opens.
    [RelayCommand]
    async Task DismissErrorAsync()
    {
        Error = null;
        if (hostErrors == default) return;
        try
        {
            await host.DismissErrorAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // without the Host there is nothing to forget: it starts afresh
        }
    }

    [RelayCommand]
    void DismissWarning() => Warning = null;

    public async Task<AppSettings> GetSettingsAsync() => settings = await host.GetSettingsAsync();

    AppSettings ISettingsStore.Current => settings;

    async Task<IReadOnlyList<StorageRecording>> ISettingsStore.ListStorageAsync()
    {
        var state = await host.GetStateAsync();
        var busy = state.QueuedJobs.Append(state.RecordingDirectory).Append(state.CurrentJob?.RecordingDirectory)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var root = settings.Output.Directory;
        var uses = await Task.Run(() => RecordingStorage.Scan(root));
        var titles = Recordings.ToDictionary(r => r.Directory, r => r.Title, StringComparer.OrdinalIgnoreCase);
        return uses.Select(u => new StorageRecording(u, titles.GetValueOrDefault(u.Directory) ?? RecordingItem.DefaultTitle(u.Started),
            busy.Contains(u.Directory))).ToList();
    }

    async Task<DeleteResult> ISettingsStore.DeleteStorageAsync(IReadOnlyList<string> directories, bool audioOnly, bool forGood)
    {
        LetGoOf(directories);
        try
        {
            return await ((audioOnly, forGood) switch
            {
                (true, false) => host.DeleteAudioAsync(directories),
                (true, true) => host.DeleteAudioPermanentlyAsync(directories),
                (false, false) => host.DeleteRecordingsAsync(directories),
                _ => host.DeletePermanentlyAsync(directories),
            });
        }
        finally
        {
            Selected?.Player.Attach(); // audio that stayed plays as before
        }
    }

    Task ISettingsStore.SaveAsync(AppSettings updated) => SaveSettingsAsync(updated);
    Task ISettingsStore.SaveTokenAsync(string? token) => host.SetHuggingFaceTokenAsync(token);
    Task<TokenCheck> ISettingsStore.CheckTokenAsync(string? token) => host.CheckHuggingFaceTokenAsync(token);
    Task<Gpus> ISettingsStore.GetUsableGpusAsync() => host.GetUsableGpusAsync();

    public async Task SaveSettingsAsync(AppSettings updated)
    {
        if (!await TrySaveSettingsAsync(updated)) return;
        var folderChanged = updated.Output.Directory != settings.Output.Directory;
        settings = updated;
        ShowFinalEngine();
        // not ApplyLook: captures follow the box as it is ticked, and this save may be older than it
        ApplyThemeAndLanguage(updated);
        FloatingBarChanged?.Invoke();
        if (folderChanged) await ReloadRecordingsAsync();
    }

    /// The Host refuses a save while another program holds the file: said, and the app stays up.
    async Task<bool> TrySaveSettingsAsync(AppSettings updated)
    {
        try
        {
            await host.SaveSettingsAsync(updated);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            post(() => Error = Tr.Format("error.save_settings", e.Message));
            return false;
        }
    }

    /// Theme, language and what captures see, from the settings as read.
    public static void ApplyLook(AppSettings s)
    {
        Program.CaptureExclusion?.Set(s.Ui.HideFromCapture);
        ApplyThemeAndLanguage(s);
    }

    static void ApplyThemeAndLanguage(AppSettings s)
    {
        Themes.Apply(s.Ui.Theme);
        if (!string.Equals(Tr.Instance.Language, ResolvedLanguage(s.Ui.Language), StringComparison.OrdinalIgnoreCase)) Tr.Instance.Use(s.Ui.Language);
    }

    static string ResolvedLanguage(string? code) => code ?? System.Globalization.CultureInfo.CurrentUICulture.Name;

    public Task<bool> HasTokenAsync() => host.HasHuggingFaceTokenAsync();

    // a meter on a dB scale: -60 dB at the bottom, 0 dB at the top
    static double Meter(float peak) => peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 60, 0, 1) * 100;
}

/// An app in the per-app list, checked or not.
public sealed partial class AppChoice(AudioAppInfo info, bool selected, Action changed) : ObservableObject
{
    public AudioAppInfo Info { get; } = info;
    public string Label => Info.Active ? Info.Name + " · " + Tr.Get("devices.playing") : Info.Name;

    [ObservableProperty] public partial bool Selected { get; set; } = selected;

    partial void OnSelectedChanged(bool value) => changed();

    internal void Refresh() => OnPropertyChanged(nameof(Label));
}

/// A tag of the library, with how many recordings have it: under the list a click filters by it
/// alone, in the filter's panel it joins or leaves those chosen.
public sealed partial class TagFilter(string name, int count, Action<TagFilter> toggle, Action<TagFilter> pick) : ObservableObject
{
    public string Name { get; } = name;
    public int Count { get; } = count;
    public string Label => "#" + Name;

    [ObservableProperty] public partial bool IsActive { get; set; }

    [RelayCommand]
    void Toggle() => toggle(this);

    [RelayCommand]
    void Pick() => pick(this);
}
