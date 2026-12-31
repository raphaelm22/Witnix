using System.Runtime.ExceptionServices;
using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.App.Theming;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.App.ViewModels;

/// The recording shown on the right: header, tags, the conversation with who spoke in it, the
/// notes, and the audio they both lead to. Reads the folder; every change goes through the Host, the only writer.
public sealed partial class RecordingViewModel : ObservableObject
{
    readonly IHostApi host;
    readonly Func<IReadOnlyList<string>> knownNames;
    readonly Func<IReadOnlyList<string>> knownTags;
    readonly IAudioPlayer? audioPlayer;

    public RecordingFolder Folder { get; }

    /// Running a prompt on this recording.
    public RecordingPromptViewModel? Prompt { get; set; }

    /// Every segment, in order.
    public ObservableCollection<SegmentViewModel> Segments { get; } = [];

    /// The segments the conversation shows: all of them, or those the filter keeps.
    public ObservableCollection<SegmentViewModel> Shown { get; } = [];

    /// Shown, grouped by who spoke: what the conversation lists.
    public ObservableCollection<TurnViewModel> Turns { get; } = [];
    public ObservableCollection<SpeakerViewModel> Speakers { get; } = [];
    public ObservableCollection<TagChip> Tags { get; } = [];

    /// The list row of this recording (status for the header's badge).
    [ObservableProperty] public partial RecordingItem? Item { get; set; }

    /// The stretches recorded (more than one: the meeting was paused and continued).
    public IReadOnlyList<RecordingPart> Parts { get; private set; } = [];

    /// "2 partes" in the header, empty for one part.
    [ObservableProperty] public partial string PartsText { get; set; } = "";

    /// Stopped with WAV audio: another part can be recorded after it. The button also needs
    /// nothing else being recorded or transcribed (MainViewModel sets CanContinue).
    [ObservableProperty] public partial bool CanBeContinued { get; set; }

    [ObservableProperty] public partial bool CanContinue { get; set; }

    /// While recording there is no audio to play yet: a new player comes when it stops.
    [ObservableProperty] public partial PlayerViewModel Player { get; private set; }

    [ObservableProperty] public partial string DateText { get; set; } = "";
    [ObservableProperty] public partial string TimeText { get; set; } = "";
    /// Both, as the line under the title: "Quarta-feira, 23 de dezembro de 2026 · 16:00 · 3 min".
    [ObservableProperty] public partial string WhenText { get; set; } = "";
    [ObservableProperty] public partial string NewTag { get; set; } = "";

    /// Words typed in "filter this conversation"; FilterSpeaker keeps one person's turns.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilter))]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilter), nameof(FilterLabel))]
    public partial SpeakerViewModel? FilterSpeaker { get; set; }

    public bool HasFilter => Filter.Trim().Length > 0 || FilterSpeaker is not null;

    /// Whose stretches the timeline keeps lit.
    public string? FilterLabel => FilterSpeaker?.Label;

    /// "4 de 17": the turns the filter keeps, of all of them.
    [ObservableProperty] public partial string FilterCount { get; set; } = "";
    [ObservableProperty] public partial bool NothingMatches { get; set; }

    /// A wide window shows the notes beside the conversation; a narrow one, as a tab.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConversation), nameof(ShowNotes), nameof(NotesColumn), nameof(ShowTabs), nameof(NotesWidth), nameof(NotesMaxWidth), nameof(ShowNotesEdge), nameof(NotesStateInWords), nameof(ShowNotesExpand))]
    public partial bool Wide { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConversation), nameof(ShowNotes))]
    public partial bool NotesTab { get; set; }

    /// The notes take the whole view, for reading or writing at length.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConversation), nameof(ShowNotes), nameof(NotesColumn), nameof(ShowTabs), nameof(NotesWidth), nameof(NotesMaxWidth), nameof(NotesColumnSpan), nameof(NotesExpandTip), nameof(ShowNotesEdge), nameof(NotesStateInWords), nameof(ShowNotesExpand))]
    public partial bool NotesExpanded { get; set; }

    public bool ShowTabs => !Wide && !NotesExpanded;
    public bool ShowConversation => !NotesExpanded && (Wide || !NotesTab);
    public bool ShowNotes => NotesExpanded || Wide || NotesTab;
    bool Beside => Wide && !NotesExpanded;
    public bool ShowNotesEdge => Beside;
    public int NotesColumn => Beside ? 1 : 0;
    public double NotesWidth => Beside ? NotesPanelWidth : double.NaN;

    /// The notes column's width when beside the conversation (dragged by its left edge).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotesWidth), nameof(NotesStateInWords))]
    public partial double NotesPanelWidth { get; set; } = Witnix.Core.Settings.UiSettings.DefaultNotesWidth;
    /// Narrower, the title and the buttons need the room: a sign says it, with the words in its tooltip.
    public bool NotesStateInWords => !Beside || NotesPanelWidth >= 300;
    /// In a tab the notes have the whole width already.
    public bool ShowNotesExpand => Wide || NotesExpanded;
    /// The notes' text is a column of a readable width, in the middle of a wider box; in a tab, in
    /// line with the tabs over it.
    public double NotesMaxWidth => Wide || NotesExpanded ? 680 : double.PositiveInfinity;
    public int NotesColumnSpan => NotesExpanded ? 2 : 1;
    public string NotesExpandTip => Tr.Get(NotesExpanded ? "notes.collapse.tip" : "notes.expand.tip");

    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    partial void OnNotesChanged(string value)
    {
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(NotesSaved));
        OnPropertyChanged(nameof(ShowNotesState));
        SetPins();
    }

    /// The notes as shown are the ones in the file ("Saved"), or changes not saved yet: they
    /// are when the box is left.
    public bool NotesSaved => Notes == savedNotes;
    /// Nothing to say before anything is written.
    public bool ShowNotesState => HasNotes || !NotesSaved;

    void SetSavedNotes(string notes)
    {
        savedNotes = notes;
        OnPropertyChanged(nameof(NotesSaved));
        OnPropertyChanged(nameof(ShowNotesState));
    }

    [RelayCommand]
    void ToggleNotesExpanded() => NotesExpanded = !NotesExpanded;

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string DefaultName { get; set; } = "";

    /// The meeting's name read so far, while this is the recording in progress: the title shown
    /// while it has no name of its own (RecordingItem.MeetingName).
    [ObservableProperty] public partial string? MeetingName { get; set; }

    partial void OnMeetingNameChanged(string? value) => DefaultName = value ?? RecordingItem.DefaultTitle(started);

    DateTime started;

    [ObservableProperty] public partial string Details { get; set; } = "";
    [ObservableProperty] public partial bool HasTranscript { get; set; }

    /// The text was made by the light mode: Whisper can make it again.
    [ObservableProperty] public partial bool CanRedoBest { get; set; }
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial string AudioDeletedText { get; set; } = "";
    [ObservableProperty] public partial string EmptyMessage { get; set; } = "";
    [ObservableProperty] public partial SegmentViewModel? Playing { get; set; }
    [ObservableProperty] public partial string Notes { get; set; } = "";

    /// Finds the times in a piece of the notes that play from there; null without audio.
    [ObservableProperty] public partial Func<string, IReadOnlyList<NoteTime>>? NoteTimesIn { get; private set; }

    // what NoteTimesIn was made from
    (double Duration, IReadOnlyList<(DateTime From, DateTime To)> Spans) timesFrom;

    [RelayCommand]
    void PlayNoteTime(double seconds) => Player.PlayFrom(seconds);

    // ---- the notes on the audio ----

    /// The times written in the notes, in the order of the audio.
    [ObservableProperty] public partial IReadOnlyList<NotePin> Pins { get; private set; } = [];

    /// Asks the view to show where a time is written in the notes.
    public event Action<double>? NoteTimeRequested;

    partial void OnNoteTimesInChanged(Func<string, IReadOnlyList<NoteTime>>? value) => SetPins();

    void SetPins()
    {
        var pins = new List<NotePin>();
        if (NoteTimesIn is { } find)
            foreach (var line in Notes.Split('\n'))
                foreach (var time in find(line))
                    if (pins.TrueForAll(p => p.Seconds != time.Seconds))
                        pins.Add(new NotePin(time.Seconds, time.Text, LineWithout(line, time), HeardAt(time.Seconds)));
        pins.Sort((a, b) => a.Seconds.CompareTo(b.Seconds));
        // typed text comes here at each letter: only what differs is drawn again
        if (!pins.SequenceEqual(Pins)) Pins = pins;
        var noted = pins.Select(p => p.Segment).ToHashSet();
        foreach (var s in Segments) s.IsNoted = noted.Contains(s);
    }

    /// The line a time is written in, as words, without the time itself.
    static string LineWithout(string line, NoteTime time) =>
        NotesExport.Create(line.Remove(time.Index, time.Text.Length).Replace("[]", "")).Text.Trim(' ', '-', '–', '—', ':', '·', '•', '☐', '☑', '\n', '\r');

    /// The sentence said at a time of the audio; in a silence, the next one.
    SegmentViewModel? HeardAt(double seconds) => SaidAt(seconds) ?? Segments.FirstOrDefault(s => s.Start > seconds);

    SegmentViewModel? SaidAt(double seconds) => Segments.LastOrDefault(s => s.Start <= seconds + 0.05 && seconds < s.End + 1.5);

    /// The sentence gone to from the notes or from the timeline's marks.
    [ObservableProperty] public partial SegmentViewModel? Hinted { get; private set; }

    partial void OnHintedChanged(SegmentViewModel? oldValue, SegmentViewModel? newValue)
    {
        oldValue?.IsHinted = false;
        newValue?.IsHinted = true;
    }

    /// A mark on the timeline: the audio, the sentence and the note that says it, together.
    [RelayCommand]
    void GoToPin(NotePin pin)
    {
        if (pin.Segment is { } said) EnsureShown(said);
        Player.GoTo(pin.Seconds);
        Hinted = pin.Segment;
        if (ShowNotes) NoteTimeRequested?.Invoke(pin.Seconds);
    }

    /// The mark beside a sentence: the same, and the notes come into sight.
    internal void ShowInNotes(SegmentViewModel segment)
    {
        if (Pins.FirstOrDefault(p => p.Segment == segment) is not { } pin) return;
        NotesTab = true; // in a narrow window
        GoToPin(pin);
    }

    /// What is heard at a time, for the timeline: "Ana: Bom dia, pessoal…", or a silence.
    public Func<double, string> Describe => seconds =>
        SaidAt(seconds) is { } s ? s.SpeakerName.Length > 0 ? $"{s.SpeakerName}: {s.Text.Trim()}" : s.Text.Trim() : Tr.Get("timeline.silence");

    partial void OnPlayerChanged(PlayerViewModel value)
    {
        value.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.Duration) && value == Player) SetNoteTimes();
        };
        SetNoteTimes();
    }

    void SetNoteTimes()
    {
        if (!Player.HasAudio)
        {
            NoteTimesIn = null;
            return;
        }
        var (duration, spans) = (Player.Duration, NoteTimes.Spans(meta));
        // a new one draws the notes again, which drops what is selected in them: only when it differs
        if (NoteTimesIn is not null && duration == timesFrom.Duration && spans.SequenceEqual(timesFrom.Spans)) return;
        timesFrom = (duration, spans);
        NoteTimesIn = text => NoteTimes.Find(text, duration, spans);
    }

    /// A position of this recording's audio as "Insert time" writes it. A recording in progress
    /// has no end yet: the clock times of the next hours count as its own.
    public string TimeStamp(double position) => NoteTimes.Stamp(position, NoteTimes.Spans(meta, DateTime.Now.AddHours(12)));

    /// Where the part being recorded starts in the joined audio; 0 when it is the first.
    public double PartStart => Parts is [_, _, ..] && Parts[^1].StoppedAt is null ? Parts[^1].Offset : 0;
    [ObservableProperty] public partial bool FindVisible { get; set; }
    [ObservableProperty] public partial string FindText { get; set; } = "";
    [ObservableProperty] public partial string ReplaceText { get; set; } = "";
    [ObservableProperty] public partial string FindStatus { get; set; } = "";
    [ObservableProperty] public partial SegmentViewModel? Found { get; set; }

    /// The recording in progress (or just stopped, until its transcript is saved): the
    /// conversation shows the live text, levels and time.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLive), nameof(ShowEmpty), nameof(ShowTranscript), nameof(ShowVoices), nameof(ShowNobody))]
    [NotifyPropertyChangedFor(nameof(ShowLiveDock))]
    public partial LiveSession? Live { get; set; }

    /// A part is being recorded after the transcript, or waits for its own: the live text is
    /// what is new, until the job adds it to the transcript.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLive), nameof(ShowTranscript), nameof(ShowVoices), nameof(ShowNobody), nameof(ShowLiveDock))]
    public partial bool PartPending { get; set; }

    public bool ShowLive => Live is not null && (!HasTranscript || PartPending);
    public bool ShowEmpty => !HasTranscript && Live is null;
    public bool ShowTranscript => HasTranscript && !ShowLive;
    public bool HasPeople => Speakers.Count > 0;
    public bool ShowVoices => HasPeople && ShowTranscript;

    /// A transcript without anyone found in it, or none yet.
    public bool ShowNobody => !HasPeople && !ShowLive;

    // ---- the live draft ----

    /// The recording's time and sound at the bottom, in the player's place: not for a draft met
    /// again after the meeting.
    public bool ShowLiveDock => ShowLive && Live is { Restored: false };

    /// Seconds from which the saved text is a draft (0: all of it); null when it is final.
    public double? DraftFrom { get; private set; }

    /// Whether the final text would be the light engine's, which names the button that asks for
    /// it; null while not known.
    [ObservableProperty] public partial bool? FinalIsLight { get; set; }

    partial void OnFinalIsLightChanged(bool? value) => ShowDraftState();

    /// The draft on screen is being waited on: after Stop, and the final text is on its way.
    bool AwaitingFinal => ShowLive && Live is { IsRecording: false, Draft: true, HasLines: true };

    /// The text of the recording, and not the live lines, holds a draft.
    bool SavedDraft => !ShowLive && HasTranscript && DraftFrom is not null;

    /// "Draft" beside the title: all of the text on screen is one.
    public bool ShowDraftMark => ShowLive ? Live is { Draft: true, ShowText: true } : SavedDraft && DraftFrom <= 0;

    /// What is said of a draft over the conversation; null without one, or while recording.
    public string? DraftNotice => AwaitingFinal || SavedDraft && Item?.IsWorking == true ? Tr.Get("draft.waiting")
        : SavedDraft ? Tr.Get(DraftFrom <= 0 ? "draft.saved" : "draft.saved.part") : null;

    /// The button that replaces a saved draft; null when nothing is to be asked for.
    public string? DraftAction => SavedDraft && Item?.IsWorking != true && CanTranscribe
        ? Tr.Get(FinalIsLight == false ? "draft.redo" : "draft.finish") : null;

    /// The notice takes the row of the people where nothing else is said in it.
    public int DraftRow => ShowVoices || (!ShowLive && Item?.IsWorking == true) ? 1 : 0;

    public bool HasDraftNotice => DraftNotice is not null;
    public bool HasDraftAction => DraftAction is not null;

    /// Prompts read final text only.
    public bool PromptWaits => HasTranscript && DraftFrom is not null;
    public string? PromptTip => Tr.Get(PromptWaits ? "draft.prompt_waits" : "ai.run.tip");

    /// Who spoke, or that nobody was found: not said of a text no one looked at yet.
    public bool ShowNobodyFound => !(SavedDraft && DraftFrom <= 0);

    [RelayCommand]
    Task RefineDraftAsync() => host.EnqueueAsync(Folder.Directory);

    bool madeByLight;

    void ShowDraftState()
    {
        // not beside a button that does the same
        CanRedoBest = madeByLight && !(DraftFrom is not null && FinalIsLight == false);
        foreach (var name in new[]
        {
            nameof(ShowDraftMark), nameof(DraftNotice), nameof(HasDraftNotice), nameof(DraftAction), nameof(HasDraftAction),
            nameof(PromptWaits), nameof(PromptTip), nameof(ShowNobodyFound), nameof(ShowSpeakersLater), nameof(DraftRow),
        }) OnPropertyChanged(name);
    }

    public bool ShowSpeakersLater => ShowLive && !AwaitingFinal;

    partial void OnLiveChanged(LiveSession? oldValue, LiveSession? newValue)
    {
        oldValue?.PropertyChanged -= OnLiveProperty;
        newValue?.PropertyChanged += OnLiveProperty;
        ShowDraftState();
    }

    void OnLiveProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => ShowDraftState();

    /// Who speaks when, in the order of the audio.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTalk))]
    public partial IReadOnlyList<VoiceSpan> Talk { get; private set; } = [];

    public bool HasTalk => Talk.Count > 0;

    /// Whole percentages that add up to 100: what rounding down leaves over goes to the
    /// largest remainders.
    internal static int[] Percentages(IReadOnlyList<double> seconds)
    {
        var result = new int[seconds.Count];
        var total = seconds.Sum();
        if (total <= 0) return result;
        var exact = seconds.Select(s => s * 100 / total).ToArray();
        for (var i = 0; i < result.Length; i++) result[i] = (int)exact[i];
        foreach (var i in Enumerable.Range(0, result.Length).OrderByDescending(i => exact[i] - result[i]).Take(100 - result.Sum()))
            result[i]++;
        return result;
    }

    void SetTalk()
    {
        var percents = Percentages(Speakers.Select(s => s.Seconds).ToList());
        for (var i = 0; i < percents.Length; i++) Speakers[i].Percent = percents[i];
    }

    /// One stretch for each run of a person's sentences: a breath between two is still theirs.
    void SetTimeline()
    {
        const double breath = 2;
        var spans = new List<VoiceSpan>();
        foreach (var s in Segments)
        {
            var start = SpeechStart(s.Start, s.End, s.Text);
            if (s.End <= start) continue;
            if (spans is [.., var last] && last.Speaker == s.Speaker && start - last.End <= breath) spans[^1] = last with { End = Math.Max(last.End, s.End) };
            else spans.Add(new VoiceSpan(start, s.End, s.Speaker, s.SpeakerColor));
        }
        if (!spans.SequenceEqual(Talk)) Talk = spans;
        SetPins();
    }

    /// "Ana" for "Ana Souza", unless someone else here starts the same.
    internal string ShortNameOf(SpeakerViewModel speaker)
    {
        static string First(string name) => name.Trim().Split(' ', 2)[0];
        var first = First(speaker.Name);
        return Speakers.Any(s => s != speaker && string.Equals(First(s.Name), first, StringComparison.CurrentCultureIgnoreCase)) ? speaker.DisplayName : first;
    }

    void OnSpeakersChanged()
    {
        SetTalk();
        OnPropertyChanged(nameof(HasPeople));
        OnPropertyChanged(nameof(ShowVoices));
        OnPropertyChanged(nameof(ShowNobody));
        OnPropertyChanged(nameof(DraftRow));
    }

    /// Asks the view to bring a segment into view (next turn of a speaker, search hit).
    public event Action<SegmentViewModel>? ScrollRequested;

    /// Asks the view to keep the sentence being heard in sight.
    public event Action<SegmentViewModel>? FollowRequested;

    // the conversation goes along with the audio: from any play or jump, until the user looks
    // at another place in it
    bool following;

    string savedNotes = "";
    // what is on disk, as last read. A file another program holds is not read, which is not the
    // same as missing: what is shown stays, and nothing built without it is sent to the Host
    RecordingMetadata? meta;
    string savedName = "";
    Dictionary<string, string> diskNames = new(StringComparer.Ordinal);
    bool metaRead, namesRead, notesRead, notesEverRead, transcriptRead;

    /// Some file was held at the last read.
    internal bool Incomplete => !(metaRead && namesRead && notesRead && transcriptRead);
    string? self;
    bool selfAsked;

    // edits made here, for undo and redo: (segment, text before, text after)
    readonly Stack<(int Index, string Before, string After)> undo = new();
    readonly Stack<(int Index, string Before, string After)> redo = new();

    public RecordingViewModel(IHostApi host, string directory, IAudioPlayer? player, Func<IReadOnlyList<string>>? knownNames = null,
        Func<IReadOnlyList<string>>? knownTags = null)
    {
        this.host = host;
        this.knownNames = knownNames ?? (() => []);
        this.knownTags = knownTags ?? (() => []);
        audioPlayer = player;
        // back from the notes: to where the audio is by now
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShowConversation) && following && Playing is { } at) RequestFollow(at);
        };
        Folder = new RecordingFolder(directory);
        Player = NewPlayer(Folder.ReadMetadata());
        Reload();
    }

    public IReadOnlyList<string> KnownNames => knownNames();

    /// Tags used on any recording, for the "+ tag" box to suggest.
    public IReadOnlyList<string> KnownTags => knownTags();

    // with only some tracks of deleted audio left, they are not played as the meeting
    string? AudioOf(RecordingMetadata? meta) =>
        meta?.IsOpen == true || (meta?.AudioDeletedAt is not null && Folder.AudioDeleted()) ? null : Folder.AudioPath("combined") ?? Folder.AudioPath("mic") ?? Folder.AudioPath("system");

    PlayerViewModel NewPlayer(RecordingMetadata? meta)
    {
        var p = new PlayerViewModel(this, audioPlayer, AudioOf(meta), meta?.Duration ?? 0);
        if (meta?.Duration is > 0 && meta.Parts.Count > 1) p.PartMarks = meta.Parts.Skip(1).Select(x => x.Offset / meta.Duration.Value).ToArray();
        _ = p.LoadAsync();
        return p;
    }

    /// Another recording is shown: playback stops.
    public void Detach() => Player.Detach();

    partial void OnHasTranscriptChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowLive));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowTranscript));
        OnPropertyChanged(nameof(ShowVoices));
        OnPropertyChanged(nameof(ShowNobody));
        OnPropertyChanged(nameof(ShowLiveDock));
        ShowDraftState();
    }

    /// One try, as this runs on the UI thread: false when the file is held.
    static bool TryLoad<T>(Func<T> load, out T? value)
    {
        try
        {
            value = load();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            value = default;
            return false;
        }
    }

    /// Re-reads the folder (the Host saved something). Text being edited is not overwritten.
    public void Reload()
    {
        metaRead = TryLoad(() => Folder.LoadMetadata(retry: false), out var read);
        if (metaRead)
        {
            meta = read;
            if (Name == savedName) Name = meta?.Name ?? ""; // a name being typed stays
            savedName = meta?.Name ?? "";
            SetTags(meta?.Tags ?? []);
        }
        started = meta?.StartedAt ?? Directory.GetCreationTime(Folder.Directory);
        DefaultName = MeetingName ?? RecordingItem.DefaultTitle(started);
        IsOpen = meta?.IsOpen == true;
        // being recorded when opened, or continued since: now there is (more) audio to play
        // or it was deleted, and the player goes
        var audio = AudioOf(meta);
        if (audio is not null ? audio != Player.AudioPath || File.GetLastWriteTimeUtc(audio) != Player.AudioWritten
            : Player.AudioPath is { } gone && (meta?.AudioDeletedAt is not null || !File.Exists(gone)))
        {
            Player.Detach();
            Player = NewPlayer(meta);
        }
        AudioDeletedText = audio is null && meta is { IsOpen: false, AudioDeletedAt: { } deleted }
            ? Tr.Format("player.audio_deleted", deleted.ToString("d", Tr.Culture)) : "";
        SetNoteTimes(); // the clock times may be others
        Parts = meta?.Parts ?? [];
        PartPending = meta is { IsContinuing: true } or { TranscribeFrom: not null };
        DraftFrom = meta?.DraftFrom;
        if (metaRead) CanBeContinued = Folder.CanBeContinued();
        PartsText = Parts.Count > 1 ? Tr.Plural("recording.parts", Parts.Count) : "";
        if (meta?.Duration is > 0 && Parts.Count > 1)
            Player.PartMarks = Parts.Skip(1).Select(p => p.Offset / meta.Duration.Value).ToArray();

        LoadNotes();
        LoadNames();
        var matches = RecordingVoices.LoadMatches(Folder);
        transcriptRead = TryLoad(() => Folder.LoadTranscript(retry: false), out var transcript);
        if (!transcriptRead)
        {
            SetDetails(started, meta?.Duration);
            return;
        }
        HasTranscript = transcript is not null;
        madeByLight = HasTranscript && meta is { IsOpen: false, TranscribedWith: Core.Settings.TranscriptionEngine.Light };
        SetEmptyMessage();
        if (transcript is null)
        {
            Segments.Clear();
            Speakers.Clear();
            RebuildShown();
            SetDetails(started, meta?.Duration);
            OnSpeakersChanged();
            SetTimeline();
            return;
        }

        var (computed, savedSelf) = SelfSpeaker.Read(Folder);
        self = savedSelf;
        if (!computed && !selfAsked)
        {
            selfAsked = true;
            _ = AskSelfAsync();
        }

        var labels = transcript.Segments.Select(s => s.Speaker).Where(s => s.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();

        // speakers: keep the rows (and what is being typed) when the set did not change
        if (!Speakers.Select(s => s.Label).SequenceEqual(labels))
        {
            Speakers.Clear();
            foreach (var l in labels) Speakers.Add(new SpeakerViewModel(this, l, diskNames.GetValueOrDefault(l, ""), ColorOf(l)));
        }
        foreach (var sp in Speakers)
        {
            sp.IsMe = sp.Label == self;
            sp.RecognisedByVoice = matches.TryGetValue(sp.Label, out var m) && m.Name == sp.Name;
            var said = transcript.Segments.Where(s => s.Speaker == sp.Label).ToList();
            sp.Turns = said.Count;
            sp.Seconds = said.Sum(s => Math.Max(0, s.End - SpeechStart(s.Start, s.End, s.Text)));
        }
        OnSpeakersChanged();

        var segs = transcript.Segments;
        if (Segments.Count != segs.Count)
        {
            Segments.Clear();
            for (var i = 0; i < segs.Count; i++) Segments.Add(new SegmentViewModel(this, i));
        }
        for (var i = 0; i < segs.Count; i++)
        {
            var s = segs[i];
            Segments[i].SetFromDisk(s.Start, s.End, Speakers.FirstOrDefault(sp => sp.Label == s.Speaker), s.Text, s.OriginalText is not null);
        }
        if (FilterSpeaker is { } only) FilterSpeaker = Speakers.FirstOrDefault(sp => sp.Label == only.Label);
        SetTimeline();
        RebuildShown();
        SetDetails(started, meta?.Duration);
    }

    partial void OnItemChanged(RecordingItem? value) => SetEmptyMessage();

    internal void SetEmptyMessage()
    {
        CanTranscribe = !IsOpen && Player.HasAudio;
        ShowDraftState();
        EmptyMessage = Tr.Get(CanTranscribe ? "conversation.empty" : !IsOpen ? "conversation.no_audio"
            : Item is { Interrupted: true } ? "conversation.interrupted" : "conversation.recording");
    }

    /// There is audio, all of it, to make the text from.
    [ObservableProperty] public partial bool CanTranscribe { get; private set; }

    void LoadNotes()
    {
        var path = Folder.PathOf(RecordingFolder.NotesFile);
        notesRead = TryLoad(() => File.Exists(path) ? File.ReadAllText(path) : "", out var notes);
        if (!notesRead || notes is null) return;
        // our own save, read before the Host answered (or after its answer was lost): the new base
        // Of several the longest that fits: a shorter one may be only its start
        if (notes != savedNotes && sentNotes.Where(s => s.TrimEnd().Length == 0 ? notes.Length == 0 : notes.StartsWith(s.TrimEnd(), StringComparison.Ordinal))
                .MaxBy(s => s.Length) is { } sent)
        {
            savedNotes = sent;
            sentNotes.RemoveRange(0, sentNotes.LastIndexOf(sent) + 1); // it and those before it are settled
        }
        if (Notes == savedNotes) Notes = notes;
        // typed before the file could be read: it goes after what the file has
        else if (!notesEverRead && notes.Length > 0) Notes = notes.TrimEnd() + "\n\n" + Notes;
        // unsaved typing is kept; what an agent added at the end meanwhile comes after it
        else if (notes != savedNotes && notes.StartsWith(savedNotes, StringComparison.Ordinal)) Notes += notes[savedNotes.Length..];
        notesEverRead = true;
        SetSavedNotes(notes);
    }

    void LoadNames()
    {
        namesRead = TryLoad(() => Folder.LoadSpeakerNames(retry: false), out var names);
        if (!namesRead || names is null) return;
        diskNames = names;
        foreach (var sp in Speakers) sp.SetFromDisk(names.GetValueOrDefault(sp.Label, ""));
    }

    void SetDetails(DateTime started, double? duration)
    {
        var people = Speakers.Count(s => s.CanBeNamed);
        var length = !IsOpen && duration is { } d ? RecordingItem.FormatDuration(d) : null;
        var parts = new List<string> { started.ToString(Tr.Get("recording.date_format"), Tr.Culture) };
        if (length is not null) parts.Add(length);
        if (people > 0) parts.Add(Tr.Plural("recording.people", people));
        Details = string.Join(" · ", parts);
        DateText = started.ToString(Tr.Get("recording.day_format"), Tr.Culture);
        TimeText = started.ToString("t", Tr.Culture) + (length is null ? "" : " · " + length) + (PartsText.Length > 0 ? " · " + PartsText : "");
        WhenText = DateText.Length > 0 ? char.ToUpper(DateText[0], Tr.Culture) + DateText[1..] + " · " + TimeText : TimeText;
    }

    static IBrush ColorOf(string label) => Themes.SpeakerBrush(Voice.ColorIndex(label));

    /// A turn is one card: it starts (avatar and name) when the speaker changes, after a pause
    /// of a minute, or when one person has talked long enough for a new paragraph (LongTurn). A
    /// filter leaves out what it hides of each one: two stay two, each with its time. Turns that
    /// stay the same are kept, so a correction being typed is not interrupted.
    void MarkTurns()
    {
        var all = InTurns(Segments);
        var shown = Shown.ToHashSet();
        var groups = all.Select(g => g.Where(shown.Contains).ToList()).Where(g => g.Count > 0).ToList();
        foreach (var group in groups)
            foreach (var s in group) (s.StartsTurn, s.EndsTurn) = (s == group[0], s == group[^1]);
        FilterCount = HasFilter ? Tr.Format("find.position", groups.Count, all.Count) : "";
        var breaks = groups.Select((g, i) => i == 0 && PartOf(g[0].Start) == 0 ? null
            : i > 0 && PartOf(groups[i - 1][0].Start) == PartOf(g[0].Start) ? null
            : PartBreak(PartOf(g[0].Start))).ToList();
        // where a draft follows final text
        var first = DraftFrom > 0 ? groups.FindIndex(g => g[0].IsDraft) : -1;
        if (first >= 0) breaks[first] = breaks[first] is { } part ? part + " · " + Tr.Get("draft.mark") : Tr.Get("draft.break");
        if (groups.Count == Turns.Count && groups.Zip(Turns).All(p => p.First.SequenceEqual(p.Second.Segments))
            && breaks.SequenceEqual(Turns.Select(t => t.PartBreak))) return;
        Turns.Clear();
        for (var i = 0; i < groups.Count; i++) Turns.Add(new TurnViewModel(this, groups[i]) { PartBreak = breaks[i] });
    }

    List<List<SegmentViewModel>> InTurns(IReadOnlyList<SegmentViewModel> said)
    {
        var groups = new List<List<SegmentViewModel>>();
        for (var i = 0; i < said.Count; i++)
        {
            if (i == 0 || said[i - 1].Speaker != said[i].Speaker || said[i].Start - said[i - 1].End > 60
                || PartOf(said[i - 1].Start) != PartOf(said[i].Start) || said[i - 1].IsDraft != said[i].IsDraft
                || LongTurn(groups[^1][0].Start, said[i - 1].Text, said[i].Start, said[i].End, said[i].Text)) groups.Add([]);
            groups[^1].Add(said[i]);
        }
        return groups;
    }

    /// One person talking for minutes (a presentation, everyone else listening, or every voice on
    /// "Remote" without speaker identification) reads as paragraphs, each with its time. A
    /// paragraph only starts where a sentence does: after ParagraphAfter seconds at the next
    /// sentence whose timing holds just its words (one stretched over a pause would start the
    /// paragraph with silence), after LongestTurn at the next sentence whatever its timing, and
    /// only speech that never ends a sentence (no punctuation) breaks anywhere, after NoSentenceEnd.
    internal const double ParagraphAfter = 60, LongestTurn = 120, NoSentenceEnd = 240;

    internal static bool LongTurn(double turnStart, string previousText, double start, double end, string text)
    {
        var length = start - turnStart;
        if (length >= NoSentenceEnd) return true;
        if (!EndsSentence(previousText)) return false;
        return length >= LongestTurn || (length >= ParagraphAfter && !Stretched(start, end, text));
    }

    internal static bool EndsSentence(string text)
    {
        var t = text.TrimEnd().TrimEnd('"', '\'', '”', '’', ')', ']', '»');
        return t.Length > 0 && ".?!…。？！".Contains(t[^1]);
    }

    /// A segment timed well past what its words take at an ordinary pace (TypicalSpeech
    /// characters a second): Whisper stretched it back over the silence before it.
    internal const double TypicalSpeech = 14, StretchedBy = 1.5;

    internal static bool Stretched(double start, double end, string text) =>
        end - start - text.Trim().Length / TypicalSpeech > StretchedBy;

    /// Whisper often stretches a segment back over the silence before it: 28 characters timed
    /// over 27 s. Its speech starts no earlier than its end minus the time those words take at
    /// a slow pace (SlowSpeech characters a second, plus a margin), which is where a pause
    /// before it really ends and where playing it should begin.
    internal const double SlowSpeech = 6, SpeechMargin = 1.5;

    internal static double SpeechStart(double start, double end, string text) =>
        Math.Max(start, end - (text.Trim().Length / SlowSpeech + SpeechMargin));

    /// Which part (0 for the first) a time of the audio is in.
    int PartOf(double seconds)
    {
        var part = 0;
        for (var i = 1; i < Parts.Count; i++)
            if (seconds >= Parts[i].Offset - 0.05) part = i;
        return part;
    }

    /// The divider above a part's first turn: "Parte 2 · 14:32 · pausa de 12 min".
    string? PartBreak(int part)
    {
        if (part == 0 || part >= Parts.Count) return null;
        var p = Parts[part];
        var text = Tr.Format("recording.part", part + 1, p.StartedAt.ToString("t", Tr.Culture));
        if (Parts[part - 1].StoppedAt is { } stopped && p.StartedAt - stopped is { TotalSeconds: >= 30 } pause)
            text += " · " + Tr.Format("recording.pause", RecordingItem.FormatDuration(pause.TotalSeconds));
        return text;
    }

    partial void OnFilterChanged(string value)
    {
        RebuildShown();
        foreach (var turn in Turns) turn.Refresh(); // the words are marked where they are said
    }

    partial void OnFilterSpeakerChanged(SpeakerViewModel? oldValue, SpeakerViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsFilter = false;
        if (newValue is not null) newValue.IsFilter = true;
        RebuildShown();
    }

    /// The conversation with the filter applied (words ignoring case and accents, and/or one
    /// speaker). Rows that stay keep their place, so editing is not interrupted.
    void RebuildShown()
    {
        var words = Core.Search.TranscriptSearch.Fold(Filter.Trim());
        var wanted = Segments.Where(s => (FilterSpeaker is null || s.Speaker == FilterSpeaker.Label)
                                         && (words.Length == 0 || s.Folded.Contains(words, StringComparison.Ordinal))).ToList();
        if (!wanted.SequenceEqual(Shown))
        {
            Shown.Clear();
            foreach (var s in wanted) Shown.Add(s);
        }
        NothingMatches = HasFilter && Shown.Count == 0 && Segments.Count > 0;
        MarkTurns();
    }

    [RelayCommand]
    void ClearFilter()
    {
        Filter = "";
        FilterSpeaker = null;
    }

    internal void ToggleOnly(SpeakerViewModel speaker) => FilterSpeaker = FilterSpeaker == speaker ? null : speaker;

    /// A segment the filter hides is about to be shown (find, search, next turn): the filter goes.
    void EnsureShown(SegmentViewModel segment)
    {
        if (!Shown.Contains(segment)) ClearFilter();
    }

    [RelayCommand]
    void ShowConversationTab() => NotesTab = false;

    [RelayCommand]
    void ShowNotesTab() => NotesTab = true;

    void SetTags(IReadOnlyList<string> tags)
    {
        if (tags.SequenceEqual(Tags.Select(t => t.Name))) return;
        // only what differs: a chip that stays is the same one, and moves to its place
        for (var i = Tags.Count - 1; i >= 0; i--)
            if (!tags.Contains(Tags[i].Name)) Tags.RemoveAt(i);
        for (var i = 0; i < tags.Count; i++)
        {
            var at = i;
            while (at < Tags.Count && Tags[at].Name != tags[i]) at++;
            if (at == Tags.Count) Tags.Insert(i, new TagChip(tags[i], RemoveTagAsync));
            else if (at != i) Tags.Move(at, i);
        }
    }

    /// The "+ tag" box: Enter adds what was typed.
    [RelayCommand]
    async Task AddTagAsync()
    {
        if (!TagsKnown()) return; // the whole list is saved: what was typed stays to be added
        var tags = RecordingMetadata.CleanTags(Tags.Select(t => t.Name).Append(NewTag));
        NewTag = "";
        await SaveTagsAsync(tags);
    }

    Task RemoveTagAsync(string tag) =>
        TagsKnown() ? SaveTagsAsync(Tags.Select(t => t.Name).Where(t => t != tag).ToList()) : Task.CompletedTask;

    bool TagsKnown()
    {
        if (!metaRead) Reload();
        return metaRead;
    }

    async Task SaveTagsAsync(List<string> tags)
    {
        if (tags.SequenceEqual(Tags.Select(t => t.Name))) return;
        SetTags(tags);
        await host.SetTagsAsync(Folder.Directory, tags);
    }

    /// "Me" for recordings processed before this app knew it: the Host works it out once.
    async Task AskSelfAsync()
    {
        try
        {
            var found = await host.GetSelfSpeakerAsync(Folder.Directory);
            if (found == self) return;
            self = found;
            foreach (var sp in Speakers) sp.IsMe = sp.Label == self;
            RefreshSpeakerNames();
        }
        catch (Exception)
        {
            // the balloons just stay on the left
        }
    }

    /// Names and avatars on the balloons, from the speakers as they are now (after typing).
    internal void RefreshSpeakerNames()
    {
        foreach (var sp in Speakers) sp.RefreshTexts();
        foreach (var s in Segments)
            if (Speakers.FirstOrDefault(sp => sp.Label == s.Speaker) is { } sp)
            {
                s.SpeakerName = sp.DisplayName;
                s.Initials = sp.Initials;
                s.SpeakerColor = sp.Color;
                s.IsMe = sp.IsMe;
            }
    }

    /// The theme changed: avatar colors come from it.
    public void RefreshColors()
    {
        foreach (var sp in Speakers)
        {
            sp.Color = ColorOf(sp.Label);
        }
        RefreshSpeakerNames();
        SetTimeline();
    }

    partial void OnFoundChanged(SegmentViewModel? oldValue, SegmentViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsFound = false;
        if (newValue is not null) newValue.IsFound = true;
    }

    partial void OnPlayingChanged(SegmentViewModel? oldValue, SegmentViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsPlaying = oldValue.IsCurrent = false;
        Hinted = null; // the audio is elsewhere
        if (following && newValue is not null) RequestFollow(newValue);
    }

    /// The user played from, or jumped to, a place in the audio: the conversation goes there and
    /// along with it. In a silence, to what is said next.
    internal void Follow(double seconds)
    {
        following = true;
        if ((Playing ?? Segments.FirstOrDefault(s => s.Start > seconds)) is { } at) RequestFollow(at);
    }

    /// The user looks at another place in the conversation: it stays there.
    public void StopFollowing() => following = false;

    void RequestFollow(SegmentViewModel segment)
    {
        // not away from a correction being typed, nor to what the filter hides
        if (ShowConversation && !Turns.Any(t => t.IsEditing) && Shown.Contains(segment)) FollowRequested?.Invoke(segment);
    }

    void ScrollToSegment(SegmentViewModel segment)
    {
        StopFollowing();
        ScrollRequested?.Invoke(segment);
    }

    /// The player moved: the segment under the playhead is highlighted (-1: none).
    internal void ShowPlaying(double seconds, bool playing)
    {
        var at = seconds < 0 ? null : SaidAt(seconds);
        Playing = at;
        if (at is null) return;
        at.IsCurrent = true;
        at.IsPlaying = playing;
    }

    bool renameFailed;

    [RelayCommand]
    async Task RenameAsync()
    {
        // only what the user changed: the box losing focus must not send back what it was shown
        // (empty, or old, when the file could not be read)
        var name = Name;
        if (name == savedName)
        {
            renameFailed = false;
            return;
        }
        try
        {
            await host.RenameRecordingAsync(Folder.Directory, name);
        }
        catch
        {
            renameFailed = true;
            throw;
        }
        renameFailed = false;
        savedName = name;
    }

    internal async Task SaveSpeakerNamesAsync()
    {
        if (!namesRead) LoadNames(); // the rows the user did not type get their names from it
        if (!namesRead) return; // all names are saved at once: without the others, they would be lost
        var sent = Speakers.Select(s => (Speaker: s, s.Name)).ToList();
        var names = sent.Where(s => s.Name.Trim().Length > 0).ToDictionary(s => s.Speaker.Label, s => s.Name.Trim(), StringComparer.Ordinal);
        await host.SaveSpeakerNamesAsync(Folder.Directory, names);
        foreach (var (speaker, name) in sent) speaker.Saved(name);
    }

    // corrections reach the Host one at a time, in the order they were made
    readonly SemaphoreSlim savingSegments = new(1, 1);

    async Task InTurn(Func<Task> send)
    {
        await savingSegments.WaitAsync();
        try { await send(); }
        finally { savingSegments.Release(); }
    }

    /// A typed edit: saved, and undoable.
    internal Task SaveSegmentAsync(int index, Func<string> before, string text) => InTurn(async () =>
    {
        var had = before(); // what the sends ahead of this one left
        await host.EditSegmentAsync(Folder.Directory, index, text);
        undo.Push((index, had, text));
        redo.Clear();
    });

    /// Screen and stacks change once the Host has the text: a failure leaves both as they were.
    async Task ApplyAsync(int index, string text)
    {
        var segment = Segments[index];
        var shown = segment.Text;
        await host.EditSegmentAsync(Folder.Directory, index, text);
        segment.SetTextSaved(text, shown);
    }

    [RelayCommand]
    Task UndoAsync() => InTurn(async () =>
    {
        if (!undo.TryPeek(out var e)) return;
        await ApplyAsync(e.Index, e.Before);
        redo.Push(undo.Pop());
    });

    [RelayCommand]
    Task RedoAsync() => InTurn(async () =>
    {
        if (!redo.TryPeek(out var e)) return;
        await ApplyAsync(e.Index, e.After);
        undo.Push(redo.Pop());
    });

    // handed to the Host and not confirmed yet, oldest first: each may or may not be in the file
    readonly List<string> sentNotes = [];
    // one save at a time, each made from what the one before left
    readonly SemaphoreSlim savingNotes = new(1, 1);

    [RelayCommand]
    async Task SaveNotesAsync()
    {
        await savingNotes.WaitAsync();
        try
        {
            if (Notes == savedNotes) return;
            if (!notesEverRead) LoadNotes();
            if (!notesEverRead) return; // the file is replaced whole: not without what it has
            var notes = Notes;
            sentNotes.Add(notes);
            // savedNotes: what these notes were made from; an agent's block not in it is kept
            await host.SaveNotesAsync(Folder.Directory, notes, savedNotes);
            if (!sentNotes.Contains(notes)) return; // already read back from the file
            sentNotes.Clear();
            SetSavedNotes(notes);
        }
        finally
        {
            savingNotes.Release();
        }
    }

    /// Something typed here that the Host has not taken.
    internal bool HasUnsaved => !NotesSaved || renameFailed || Segments.Any(s => s.SaveFailed) || Speakers.Any(s => s.Unsaved);

    /// The same, counting what was typed in a box not left yet.
    internal bool HasUnsavedText => HasUnsaved || Name != savedName || Segments.Any(s => s.Typed);

    /// Sends again what did not reach the Host; typed: also what is in a box not left yet. Each
    /// is tried, whatever happens to the others, and the first failure is thrown at the end.
    internal async Task SaveUnsavedAsync(bool typed = false)
    {
        ExceptionDispatchInfo? failed = null;
        async Task Try(Func<Task> save)
        {
            try { await save(); }
            catch (Exception e) { failed ??= ExceptionDispatchInfo.Capture(e); }
        }

        if (!NotesSaved) await Try(() => SaveNotesCommand.ExecuteAsync(null));
        foreach (var s in Segments.Where(s => s.SaveFailed || typed && s.Typed).ToList()) await Try(() => s.CommitCommand.ExecuteAsync(null));
        if (Speakers.Any(s => s.Unsaved)) await Try(SaveSpeakerNamesAsync);
        if (renameFailed || typed) await Try(RenameAsync); // nothing is sent when the name is as saved
        failed?.Throw();
    }

    [RelayCommand]
    void ToggleFind()
    {
        FindVisible = !FindVisible;
        if (!FindVisible)
        {
            FindStatus = "";
            Found = null;
        }
    }

    /// Ctrl+F: the next segment containing FindText (ignoring case and accents), wrapping around.
    [RelayCommand]
    void FindNext()
    {
        var q = Core.Search.TranscriptSearch.Fold(FindText);
        if (q.Length == 0) return;
        var matches = Segments.Where(s => Core.Search.TranscriptSearch.Fold(s.Text).Contains(q, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
        {
            FindStatus = Tr.Get("find.none");
            Found = null;
            return;
        }
        Found = matches.FirstOrDefault(m => m.Index > (Found?.Index ?? -1)) ?? matches[0];
        EnsureShown(Found);
        FindStatus = Tr.Format("find.position", matches.IndexOf(Found) + 1, matches.Count);
        ScrollToSegment(Found);
    }

    [RelayCommand]
    async Task ReplaceAsync()
    {
        if (Found is null || Found.IsDraft || FindText.Length == 0)
        {
            FindNext();
            return;
        }
        var replaced = ReplaceIn(Found.Text);
        if (replaced != Found.Text)
        {
            var (segment, before) = (Found, Found.Text);
            await SaveSegmentAsync(segment.Index, () => before, replaced);
            segment.SetTextSaved(replaced, before);
        }
        FindNext();
    }

    [RelayCommand]
    async Task ReplaceAllAsync()
    {
        if (FindText.Length == 0) return;
        var edits = new List<Contracts.SegmentEdit>();
        var undoing = new List<(SegmentViewModel Segment, string Before, string After)>();
        foreach (var s in Segments.Where(s => !s.IsDraft).ToList())
        {
            var replaced = ReplaceIn(s.Text);
            if (replaced == s.Text) continue;
            undoing.Add((s, s.Text, replaced));
            edits.Add(new(s.Index, replaced));
        }
        if (edits.Count > 0)
        {
            await InTurn(async () =>
            {
                await host.EditSegmentsAsync(Folder.Directory, edits);
                // undone one segment at a time, as typed corrections are, and only what was saved
                foreach (var (segment, before, after) in undoing)
                {
                    segment.SetTextSaved(after, before);
                    undo.Push((segment.Index, before, after));
                }
                redo.Clear();
            });
        }
        FindStatus = Tr.Plural("find.replaced", edits.Count);
    }

    string ReplaceIn(string text) => text.Replace(FindText, ReplaceText, StringComparison.CurrentCultureIgnoreCase);

    /// The notes as "Copy notes" puts them elsewhere: under the meeting's title, when it started,
    /// how long its audio is and who spoke; or a piece of them, alone.
    public NotesCopy CopyNotes(string? piece = null)
    {
        if (piece is not null) return NotesExport.Create(piece);
        var when = started.ToString(Tr.Get("recording.date_format"), Tr.Culture);
        if (!IsOpen && meta?.Duration is { } seconds) when += " · " + RecordingItem.FormatDuration(seconds);
        List<string> header = [when];
        var (names, unnamed) = NotesExport.Participants(Speakers.Where(s => s.CanBeNamed).Select(s => s.Name));
        if (names.Count > 0)
            header.Add(Tr.Format("notes.participants", string.Join(", ", names))
                       + (unnamed > 0 ? " " + Tr.Plural("notes.unidentified", unnamed) : ""));
        return NotesExport.Create(Name.Trim().Length > 0 ? Name.Trim() : DefaultName, header, Notes);
    }

    /// The transcript as the Python app exports TXT: "[start -> end] [speaker] text".
    public string ExportText() => Folder.ReadTranscript() is { } t ? t.ToText(Folder.ReadSpeakerNames()) : "";

    /// A sentence clicked: plays from there on, or pauses when it is the one playing.
    internal void TogglePlay(SegmentViewModel segment)
    {
        if (Playing == segment && Player.IsPlaying) Player.Pause();
        else Player.PlayFrom(SpeechStart(segment.Start, segment.End, segment.Text));
    }

    /// The next turn of a speaker after the given segment, for "go to their next turn".
    public SegmentViewModel? NextTurn(string label, int after) =>
        Segments.Skip(after + 1).FirstOrDefault(s => s.Speaker == label) ?? Segments.FirstOrDefault(s => s.Speaker == label);

    internal void GoToNextTurn(SpeakerViewModel speaker)
    {
        if (NextTurn(speaker.Label, Found?.Index ?? -1) is not { } next) return;
        EnsureShown(next);
        Found = next;
        ScrollToSegment(next);
    }

    /// Shows a segment (a search hit) as found.
    public void Reveal(SegmentViewModel segment)
    {
        NotesTab = NotesExpanded = false; // the conversation comes into sight
        EnsureShown(segment);
        Found = segment;
        ScrollToSegment(segment);
    }
}

/// A stretch of the audio one person speaks in, in seconds.
public sealed record VoiceSpan(double Start, double End, string Speaker, IBrush Color);

/// A time written in the notes: where it is in the audio, how it is written, the words of its
/// line, and the sentence said then.
public sealed record NotePin(double Seconds, string Time, string Line, SegmentViewModel? Segment);

/// A tag in the recording's header, with its remove button.
public sealed partial class TagChip(string name, Func<string, Task> remove) : ObservableObject
{
    public string Name { get; } = name;
    public string Label => "#" + Name;
    public string RemoveText => Tr.Format("tag.remove.named", Name);

    [RelayCommand]
    Task Remove() => remove(Name);
}

/// The app's audio output (one for all recordings).
public interface IAudioPlayer
{
    /// Playback reached the end of the audio.
    event Action? Ended;

    /// Seconds into the file being played.
    double Position { get; }

    double Speed { get; set; }

    void Play(string path, double fromSeconds);
    void Pause();

    /// Stops and lets go of the audio file, so it can be deleted or replaced.
    void Release();
}
