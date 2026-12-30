using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.Contracts;

namespace Witnix.App.ViewModels;

/// The recording in progress as the UI shows it: time, levels, a scrolling waveform and, once
/// live transcription is turned on, the text as it arrives (without speakers: they come after
/// Stop). Live transcription is off when a recording starts and turned on by its button, since
/// it keeps the Worker's models in memory for the whole meeting; it can be turned off again.
public sealed partial class LiveSession(string directory, Func<bool, Task>? setTranscribing = null) : ObservableObject
{
    public string Directory { get; } = directory;
    public ObservableCollection<LiveLine> Lines { get; } = [];
    public LevelHistory Levels { get; } = new(600);

    /// Live transcription is on for this recording (the Host's state).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForText), nameof(ShowText), nameof(Paused))]
    public partial bool Transcribing { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WaitingForText), nameof(Paused), nameof(CanToggleTranscribing), nameof(CanDiscard))]
    [NotifyCanExecuteChangedFor(nameof(ToggleTranscribingCommand))]
    public partial bool IsRecording { get; set; } = true;

    /// Stop was pressed and the recording is being closed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscard))]
    public partial bool Stopping { get; set; }

    /// The header's "Discard": only while the meeting is being recorded.
    public bool CanDiscard => IsRecording && !Stopping;

    /// The Host is being asked to turn live transcription on or off.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleTranscribing))]
    [NotifyCanExecuteChangedFor(nameof(ToggleTranscribingCommand))]
    public partial bool Toggling { get; set; }

    [ObservableProperty] public partial string Elapsed { get; set; } = "00:00";
    [ObservableProperty] public partial double MicLevel { get; set; }
    [ObservableProperty] public partial double SystemLevel { get; set; }

    public bool HasLines => Lines.Count > 0;

    /// The text view: live transcription is on, or was on and left lines behind.
    public bool ShowText => Transcribing || HasLines;
    public bool WaitingForText => Transcribing && Lines.Count == 0;

    /// Turned off in the middle of the meeting: the lines stay, nothing new comes.
    public bool Paused => !Transcribing && HasLines && IsRecording;

    public bool CanToggleTranscribing => IsRecording && !Toggling && setTranscribing is not null;

    /// The button: "Transcribe now" / "Stop live transcription" / "Resume transcription".
    [RelayCommand(CanExecute = nameof(CanToggleTranscribing))]
    async Task ToggleTranscribingAsync()
    {
        if (setTranscribing is null) return;
        Toggling = true;
        try
        {
            await setTranscribing(!Transcribing);
        }
        finally
        {
            Toggling = false;
        }
    }

    /// Segments from index From onwards; ones already shown are skipped.
    public void Add(LiveUpdate update)
    {
        if (update.StartsOver) Lines.Clear();
        for (var i = 0; i < update.Segments.Count; i++)
        {
            var index = update.From + i;
            if (index < Lines.Count) continue;
            var s = update.Segments[i];
            Lines.Add(new LiveLine(SegmentViewModel.Format(s.Start), s.Text.Trim()));
        }
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(ShowText));
        OnPropertyChanged(nameof(WaitingForText));
        OnPropertyChanged(nameof(Paused));
    }
}

public sealed record LiveLine(string Time, string Text);

/// The last levels (0–1), newest last, for the waveform. Fixed size: old values drop off.
public sealed class LevelHistory(int capacity)
{
    readonly float[] values = new float[capacity];
    int next, count;

    public int Capacity => capacity;
    public int Count => count;

    public event Action? Changed;

    public void Add(float level)
    {
        values[next] = level;
        next = (next + 1) % capacity;
        count = Math.Min(count + 1, capacity);
        Changed?.Invoke();
    }

    /// The i-th value, 0 being the oldest kept.
    public float this[int i] => values[(next - count + i + capacity) % capacity];
}
