using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;

namespace Witnix.App.ViewModels;

/// One transcript segment: a sentence in its speaker's turn. Corrections are saved when their
/// box is left.
public sealed partial class SegmentViewModel(RecordingViewModel owner, int index) : ObservableObject
{
    string savedText = "";

    public int Index { get; } = index;
    public double Start { get; private set; }
    public double End { get; private set; }
    public string Speaker { get; private set; } = "";

    /// Written by the light engine while the meeting went on: a final text replaces it, so it
    /// takes no correction.
    public bool IsDraft => owner.DraftFrom is { } from && Start >= from;

    [ObservableProperty] public partial string Time { get; set; } = "";
    [ObservableProperty] public partial string SpeakerName { get; set; } = "";
    [ObservableProperty] public partial string Initials { get; set; } = "";
    [ObservableProperty] public partial IBrush SpeakerColor { get; set; } = Brushes.Gray;
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial bool Edited { get; set; }

    /// Under the playhead (playing or paused there).
    [ObservableProperty] public partial bool IsCurrent { get; set; }

    /// Under the playhead and playing: clicking it pauses.
    [ObservableProperty] public partial bool IsPlaying { get; set; }

    /// The find bar's current hit.
    [ObservableProperty] public partial bool IsFound { get; set; }

    /// Gone to from the notes, until the audio moves on: the eye finds it.
    [ObservableProperty] public partial bool IsHinted { get; set; }

    /// A time in the notes points here.
    [ObservableProperty] public partial bool IsNoted { get; set; }

    /// The turn this sentence is shown in.
    internal TurnViewModel? Turn { get; set; }

    partial void OnIsCurrentChanged(bool value) => Turn?.Refresh();
    partial void OnIsPlayingChanged(bool value) => Turn?.Refresh();
    partial void OnIsFoundChanged(bool value) => Turn?.Refresh();
    partial void OnIsHintedChanged(bool value) => Turn?.Refresh();
    partial void OnIsNotedChanged(bool value) => Turn?.Refresh();
    partial void OnEditedChanged(bool value) => Turn?.Refresh();

    /// The person recording: "you" next to the name.
    [ObservableProperty] public partial bool IsMe { get; set; }

    /// The first sentence of a run by the same speaker starts a turn; the last one ends it.
    [ObservableProperty] public partial bool StartsTurn { get; set; } = true;
    [ObservableProperty] public partial bool EndsTurn { get; set; } = true;

    /// The text folded for the filter (no case, no accents).
    public string Folded { get; private set; } = "";

    partial void OnTextChanged(string value)
    {
        Folded = Core.Search.TranscriptSearch.Fold(value);
        Turn?.Refresh();
    }

    internal void SetFromDisk(double start, double end, SpeakerViewModel? speaker, string text, bool edited)
    {
        Start = start;
        End = end;
        Speaker = speaker?.Label ?? "";
        Time = Format(start);
        SpeakerName = speaker?.DisplayName ?? "";
        Initials = speaker?.Initials ?? "";
        SpeakerColor = speaker?.Color ?? Brushes.Gray;
        IsMe = speaker?.IsMe == true;
        Edited = edited;
        // a box with unsaved typing keeps it, and so does one gone back while a send is pending
        if (Text == savedText && sending is null) Text = text;
        savedText = text;
    }

    /// Saves the text when it changed (bound to the box losing focus).
    [RelayCommand]
    async Task CommitAsync()
    {
        var text = Text.Trim();
        if (text == savedText && sending is null) SaveFailed = false;
        // compared with what the file is going to have: a send on its way counts
        if (text.Length == 0 || text == (sending ?? savedText)) return;
        sending = text;
        Edited = true;
        try
        {
            await owner.SaveSegmentAsync(Index, () => savedText, text);
            savedText = text;
            if (sending == text) SaveFailed = false;
        }
        catch
        {
            if (sending == text) SaveFailed = true; // a later send speaks for itself
            throw;
        }
        finally
        {
            if (sending == text) sending = null;
        }
    }

    // the newest text on its way to the Host
    string? sending;

    /// The last correction did not reach the Host: it stays on screen and is sent again.
    internal bool SaveFailed { get; private set; }

    /// Typed and not sent yet.
    internal bool Typed => Text.Trim() is { Length: > 0 } typed && typed != savedText;

    /// A correction given up: back to the saved text.
    internal void Revert() => Text = savedText;

    /// Text changed from outside the box (undo, replace) and taken by the Host: shown, unless
    /// something else was typed since `shown`.
    internal void SetTextSaved(string text, string shown)
    {
        savedText = text;
        if (Text == shown) Text = text;
        Edited = true;
        SaveFailed = false;
    }

    [RelayCommand]
    void Play() => owner.TogglePlay(this);

    internal static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }
}

/// One diarized speaker and the name the user gives it. Names save shortly after typing stops.
public sealed partial class SpeakerViewModel : ObservableObject
{
    readonly RecordingViewModel owner;
    CancellationTokenSource? pending;
    bool loading;
    bool unsaved; // typed here and not sent to the Host yet

    public SpeakerViewModel(RecordingViewModel owner, string label, string name, IBrush color)
    {
        this.owner = owner;
        Label = label;
        loading = true;
        Name = name;
        loading = false;
        Color = color;
    }

    public string Label { get; }

    [ObservableProperty] public partial IBrush Color { get; set; }

    /// Segments no diarization turn covered are labelled "Unknown": not a person to name.
    public bool CanBeNamed => Label != "Unknown";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName), nameof(FirstName), nameof(Initials), nameof(FilterTip))]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName), nameof(FirstName), nameof(Initials), nameof(FilterTip))]
    public partial bool IsMe { get; set; }

    [ObservableProperty] public partial bool RecognisedByVoice { get; set; }

    /// The conversation shows only this person's turns.
    [ObservableProperty] public partial bool IsFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatsText))]
    public partial int Turns { get; set; }

    /// "42 falas · 34% do tempo".
    public string StatsText => Tr.Format("speaker.stats", Tr.Plural("speaker.turns", Turns), Percent);

    /// How long they talked, and that as a share of everyone's talk.
    internal double Seconds { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText), nameof(StatsText))]
    public partial int Percent { get; set; }

    public string PercentText => Percent + "%";

    public string FilterTip => Tr.Format("speaker.filter.tip", DisplayName);

    /// The name, or what stands for it: "Person 3" for SPEAKER_02, "Me", "Remote", "No speaker".
    public string DisplayName => Name.Trim() is { Length: > 0 } n ? n : Placeholder(Label, IsMe);

    /// What the chip has room for: "Ana" for "Ana Souza", as long as nobody else here is "Ana".
    public string FirstName => Name.Trim().Length > 0 ? owner.ShortNameOf(this) : DisplayName;

    public string Initials => Label == "Unknown" ? "?" : InitialsOf(DisplayName);

    internal static string Placeholder(string label, bool isMe) => label switch
    {
        _ when isMe => Tr.Get("speaker.me"),
        "Unknown" => Tr.Get("speaker.unknown"),
        "You" => Tr.Get("speaker.you"),
        "Remote" => Tr.Get("speaker.remote"),
        _ when label.StartsWith("SPEAKER_", StringComparison.Ordinal) && int.TryParse(label[8..], out var n) => Tr.Format("speaker.person", n + 1),
        _ => label,
    };

    /// Two letters for the avatar: "Ana Beatriz Souza" → "AS", "Raphael" → "RA", "Person 3" → "P3".
    public static string InitialsOf(string name)
    {
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        if (words.Count == 0) return "?";
        if (words.Count == 1)
        {
            var w = words[0].Where(char.IsLetterOrDigit).ToArray();
            return new string(w.Take(2).ToArray()).ToUpperInvariant();
        }
        return string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[^1][0]));
    }

    /// After a language change: "Person 3", "1 turn".
    internal void RefreshTexts()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(FirstName));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(FilterTip));
    }

    internal void SetFromDisk(string name)
    {
        if (pending is not null || unsaved) return; // the user is typing, or it was not saved yet
        loading = true;
        Name = name;
        loading = false;
    }

    /// The Host took `sent`: what was typed after it is still to be saved.
    internal void Saved(string sent)
    {
        if (Name == sent) unsaved = false;
    }

    /// Typed here and not taken by the Host yet.
    internal bool Unsaved => unsaved;

    partial void OnNameChanged(string value)
    {
        if (loading) return;
        unsaved = true;
        RecognisedByVoice = false; // edited: it is the user's name now, and it trains the profile
        pending?.Cancel();
        var cts = pending = new CancellationTokenSource();
        _ = SaveSoonAsync(cts);
    }

    async Task SaveSoonAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(600, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        if (pending == cts) pending = null;
        await owner.SaveSpeakerNamesAsync();
        owner.RefreshSpeakerNames();
    }

    /// Names already used: voice profiles and other recordings, so the same person keeps the
    /// same spelling.
    public IReadOnlyList<string> KnownNames => owner.KnownNames;

    [RelayCommand]
    void NextTurn() => owner.GoToNextTurn(this);

    [RelayCommand]
    void Only() => owner.ToggleOnly(this);
}
