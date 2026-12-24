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

    /// The wait before what was kept is tried again (tests hold it).
    internal Func<TimeSpan, Task> SaveRetryDelay { get; set; } = Task.Delay;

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
        var turn = ++restores;
        try
        {
            var failed = await SaveKeptAsync(); // first: what was typed
            Apply(await host.GetStateAsync());
            if (failed is not null) Error = failed; // after Apply, which shows the Host's own
            await RefreshAppsAsync(); // their process ids may be others
            await ReloadRecordingsAsync();
            Selected?.Reload();
            if (Live is { } live && await host.GetLiveTranscriptAsync() is { } sofar) live.Add(sofar);
            _ = RetrySavingAsync(turn);
        }
        catch (HostUnavailableException)
        {
            // dropped again: the next reconnection does this over
        }
        catch (Exception e)
        {
            // called from an event: thrown from here it would close the app
            ShowRestoreFailure(e);
        }
    }

    void ShowRestoreFailure(Exception e)
    {
        AppLog.Write("after reconnecting to the host: " + e);
        Error = e.Message;
    }

    int restores;
    const int SaveRetries = 5;

    /// What could not be saved at once (a held file, a folder out of reach) is tried again, a
    /// few times, further apart.
    async Task RetrySavingAsync(int turn)
    {
        try
        {
            for (var attempt = 1; attempt <= SaveRetries && Unsaved().Any(); attempt++)
            {
                await SaveRetryDelay(TimeSpan.FromSeconds(2 * attempt));
                if (turn != restores) return; // a newer reconnection took over
                if (await SaveKeptAsync() is { } failed) Error = failed;
            }
        }
        catch (HostUnavailableException)
        {
        }
        catch (Exception e)
        {
            ShowRestoreFailure(e);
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
    void DismissHostNotice()
    {
        if (!CanRetryHost) HostNotice = null; // it holds the only "try again"
    }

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
        view.Prompt = PromptViewOf(item.Directory);
        view.Reload();
        view.Player.Attach();
        return view;
    }

    IEnumerable<RecordingViewModel> Unsaved() =>
        kept.Values.Append(Selected).OfType<RecordingViewModel>().Distinct().Where(v => v.HasUnsaved);

    /// Whether something typed here would be lost by quitting.
    internal bool HasUnsavedText => kept.Values.Append(Selected).OfType<RecordingViewModel>().Any(v => v.HasUnsavedText);

    /// Before quitting: everything typed is sent. What could not be is left for the question.
    internal async Task SaveBeforeQuitAsync()
    {
        try
        {
            if (await SaveKeptAsync(typed: true) is { } failed) Error = failed;
        }
        catch (Exception e) when (e is HostUnavailableException or OperationCanceledException)
        {
        }
    }

    /// The last error, if a save failed. A view is kept until nothing of it is left to save.
    async Task<string?> SaveKeptAsync(bool typed = false)
    {
        string? failed = null;
        foreach (var view in kept.Values.Append(Selected).OfType<RecordingViewModel>().Distinct().ToList())
        {
            try
            {
                if (Directory.Exists(view.Folder.Directory)) await view.SaveUnsavedAsync(typed);
            }
            catch (Exception e) when (e is not (HostUnavailableException or OperationCanceledException))
            {
                failed = e.Message; // kept, and the others are still saved
            }
            if (!view.HasUnsaved) kept.Remove(view.Folder.Directory);
        }
        return failed;
    }
}
