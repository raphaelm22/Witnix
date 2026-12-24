using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;

namespace Witnix.App.ViewModels;

public sealed partial class MainViewModel
{
    /// The Host's connection, while there is something to say about it.
    [ObservableProperty] public partial string? HostNotice { get; set; }
    [ObservableProperty] public partial bool CanRetryHost { get; set; }

    /// Set by the window, which owns the connection.
    public Action? RetryHost { get; set; }

    /// The connection dropped: open dialogs about the recording are to close.
    public event Action? HostDropped;

    bool interrupted;

    /// Called as the connection drops, before the state is cleared.
    internal void OnHostLost()
    {
        interrupted |= lastState is { Recording: not Contracts.RecordingStatus.Idle };
        CanRetryHost = false;
        HostNotice = LostText();
        HostDropped?.Invoke();
    }

    string LostText() => Tr.Get(interrupted ? "host.lost.recording" : "host.lost");

    internal async Task OnHostRestoredAsync()
    {
        CanRetryHost = false;
        HostNotice = interrupted ? Tr.Get("host.recovering") : null;
        interrupted = false;
        try
        {
            await SaveKeptAsync(); // first: what was typed
            Apply(await host.GetStateAsync());
            await RefreshAppsAsync(); // their process ids may be others
            await ReloadRecordingsAsync();
            Selected?.Reload();
            if (Live is { } live && await host.GetLiveTranscriptAsync() is { } sofar) live.Add(sofar);
        }
        catch (HostUnavailableException)
        {
            // dropped again: the next reconnection does this over
        }
    }

    internal void OnHostFailed(HostFailure failure)
    {
        CanRetryHost = failure == HostFailure.GaveUp;
        HostNotice = Tr.Get(failure == HostFailure.GaveUp ? "host.gave_up" : "host.version");
    }

    [RelayCommand]
    void RetryHostConnection()
    {
        CanRetryHost = false;
        HostNotice = LostText();
        RetryHost?.Invoke();
    }

    [RelayCommand]
    void DismissHostNotice() => HostNotice = null;

    // recordings left with something not saved: their views are kept until it is
    readonly Dictionary<string, RecordingViewModel> kept = new(StringComparer.OrdinalIgnoreCase);

    void KeepUnsaved(RecordingViewModel? open)
    {
        if (open is { HasUnsaved: true }) kept[open.Folder.Directory] = open;
    }

    /// The kept view of this recording, as the file does not have what was typed in it.
    RecordingViewModel? Reopen(RecordingItem item)
    {
        if (!kept.Remove(item.Directory, out var view) || !view.HasUnsaved) return null;
        view.Item = item;
        view.Wide = Wide;
        view.NotesPanelWidth = NotesWidth;
        view.MeetingName = MeetingNameOf(item.Directory);
        view.Reload();
        view.Player.Attach();
        return view;
    }

    async Task SaveKeptAsync()
    {
        foreach (var view in kept.Values.Append(Selected).OfType<RecordingViewModel>().Distinct().ToList())
        {
            try
            {
                if (Directory.Exists(view.Folder.Directory)) await view.SaveUnsavedAsync();
            }
            catch (Exception e) when (e is not (HostUnavailableException or OperationCanceledException))
            {
                Error = e.Message; // kept, and the others are still saved
                continue;
            }
            kept.Remove(view.Folder.Directory);
        }
    }
}
