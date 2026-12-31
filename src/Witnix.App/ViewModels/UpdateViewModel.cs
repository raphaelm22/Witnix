using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;

namespace Witnix.App.ViewModels;

/// What a check for a new version found.
public enum UpdateCheck { NotInstalled, UpToDate, Ready, Failed, Store }

/// Looks for and downloads new versions (Velopack in the app, a fake in tests).
public interface IUpdater
{
    /// The version installed (null: a development build).
    string? CurrentVersion { get; }

    /// The version downloaded and waiting to be installed, if any.
    string? ReadyVersion { get; }

    Task<UpdateCheck> CheckAsync(Action<int>? progress = null, CancellationToken ct = default);
}

/// "Check for updates" in Settings > System: checks on demand, shows the result and, when a new
/// version is downloaded, offers to restart now instead of waiting for the app to quit. The
/// settings button in the title bar shows a dot while a version is waiting.
public sealed partial class UpdateViewModel(IUpdater updater, Action restart, Action<Action> post) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadyText))]
    public partial string Status { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadyText))]
    public partial bool IsReady { get; set; }

    /// What the dot on the settings button says, for a screen reader.
    public string ReadyText => IsReady ? Status : "";
    [ObservableProperty] public partial bool HasChecked { get; set; }

    public string CurrentVersionText => updater.CurrentVersion is { } v ? Tr.Format("settings.version", v) : Tr.Get("settings.version.dev");

    /// Checks unless a check is running already. The first one runs by itself at startup.
    [RelayCommand(AllowConcurrentExecutions = false)]
    Task Check() => RunCheckAsync();

    async Task<UpdateCheck> RunCheckAsync()
    {
        Status = Tr.Get("update.checking");
        var result = await updater.CheckAsync(p => post(() => Status = Tr.Format("update.downloading", p)));
        HasChecked = true;
        IsReady = result == UpdateCheck.Ready;
        Status = result switch
        {
            UpdateCheck.Ready => Tr.Format("update.ready_short", updater.ReadyVersion),
            UpdateCheck.UpToDate => Tr.Get("update.up_to_date"),
            UpdateCheck.NotInstalled => Tr.Get("update.not_installed"),
            UpdateCheck.Store => Tr.Get("update.store"),
            _ => Tr.Get("update.failed"),
        };
        return result;
    }

    /// Opening the settings checks again, unless a version is already waiting or a check is running.
    public void OnOpened()
    {
        if (!IsReady && !CheckCommand.IsRunning) _ = CheckCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    void Restart() => restart();
}
