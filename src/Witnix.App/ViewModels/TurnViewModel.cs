using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Witnix.App.ViewModels;

/// One person's turn: what they said until someone else spoke, as one paragraph with one play
/// button. Each segment is a sentence in it: clicking one plays from there, double-clicking
/// corrects it.
public sealed partial class TurnViewModel : ObservableObject
{
    readonly RecordingViewModel owner;

    public TurnViewModel(RecordingViewModel owner, IReadOnlyList<SegmentViewModel> segments)
    {
        this.owner = owner;
        Segments = segments;
        foreach (var s in segments) s.Turn = this;
        Refresh();
    }

    public IReadOnlyList<SegmentViewModel> Segments { get; }

    /// Set on the first turn of a part after the first: the divider shown above it.
    public string? PartBreak { get; init; }

    public bool HasPartBreak => PartBreak is not null;

    /// The words the conversation is filtered by, marked where they are said.
    internal string Marked => owner.Filter.Trim();

    /// Avatar, name and time come from the first sentence.
    public SegmentViewModel First => Segments[0];

    /// The playhead is in this turn, playing: the button pauses.
    [ObservableProperty] public partial bool IsPlaying { get; set; }

    /// The playhead is in this turn.
    [ObservableProperty] public partial bool IsCurrent { get; set; }

    [ObservableProperty] public partial bool Edited { get; set; }

    /// The sentence being corrected, in the box under the paragraph.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    public partial SegmentViewModel? Editing { get; set; }

    public bool IsEditing => Editing is not null;

    /// What a screen reader says of the row: who, when and the words.
    public override string ToString() => $"{First.SpeakerName}, {First.Time}: {string.Join(' ', Segments.Select(s => s.Text))}";

    /// The paragraph has to be drawn again: a text, the playhead or a find hit changed.
    public event Action? Changed;

    internal void Refresh()
    {
        IsPlaying = Segments.Any(s => s.IsPlaying);
        IsCurrent = Segments.Any(s => s.IsCurrent);
        Edited = Segments.Any(s => s.Edited);
        Changed?.Invoke();
    }

    /// The turn's button: pauses it when playing, goes on when paused in it, else plays it from
    /// where its first words begin (past any silence its first segment was stretched over).
    [RelayCommand]
    void Play()
    {
        if (IsPlaying) owner.Player.Pause();
        else if (IsCurrent) owner.Player.PlayPauseCommand.Execute(null);
        else owner.Player.PlayFrom(RecordingViewModel.SpeechStart(First.Start, First.End, First.Text));
    }

    /// A sentence was clicked: plays from it (or pauses it, when it is the one playing).
    public void PlaySentence(SegmentViewModel segment) => owner.TogglePlay(segment);

    /// The mark beside a sentence the notes point to: there, in the notes.
    public void ShowInNotes(SegmentViewModel segment) => owner.ShowInNotes(segment);

    public void Edit(SegmentViewModel segment)
    {
        if (!segment.IsDraft) Editing = segment;
    }

    /// The box was left or Enter pressed: the correction is saved.
    public async Task CommitEditAsync()
    {
        if (Editing is not { } s) return;
        Editing = null;
        await s.CommitCommand.ExecuteAsync(null);
    }

    /// Esc: the correction is dropped.
    public void CancelEdit()
    {
        Editing?.Revert();
        Editing = null;
    }
}
