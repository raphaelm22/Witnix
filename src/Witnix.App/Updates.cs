using Velopack;
using Velopack.Sources;
using Witnix.App.ViewModels;

namespace Witnix.App;

/// Updates from the GitHub releases. A new version is downloaded in the background and applied
/// when the app quits (or restarts from the updates button), never during a recording or a job:
/// quitting stops both first, and queued jobs resume after the restart. beta: the pre-releases
/// count too (the newest version wins, a stable one over the beta it follows).
sealed class Updates(bool beta) : IUpdater
{
    const string Repository = "https://github.com/raphaelm22/Witnix";

    readonly UpdateManager manager = new(new GithubSource(Repository, null, beta, null), null, null);
    UpdateInfo? ready;

    public string? CurrentVersion => Native.AppPackage.IsPackaged ? PackagedVersion
        : manager.IsInstalled ? manager.CurrentVersion?.ToString() : null;

    /// Installed by Velopack: not a development build, nor the Store's.
    public bool IsVelopackInstall => !Native.AppPackage.IsPackaged && manager.IsInstalled;

    // the Store build is not a Velopack install: its version is the app's own
    static string? PackagedVersion => typeof(Updates).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : null;

    public string? ReadyVersion => ready?.TargetFullRelease.Version.ToString();

    /// Checks and downloads. Does nothing when not installed (a development build).
    public async Task<UpdateCheck> CheckAsync(Action<int>? progress = null, CancellationToken ct = default)
    {
        if (Native.AppPackage.IsPackaged) return UpdateCheck.Store; // the Store updates it
        if (!manager.IsInstalled) return UpdateCheck.NotInstalled;
        try
        {
            var update = await manager.CheckForUpdatesAsync();
            if (update is null) return ready is null ? UpdateCheck.UpToDate : UpdateCheck.Ready;
            await manager.DownloadUpdatesAsync(update, progress, ct);
            ready = update;
            return UpdateCheck.Ready;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return UpdateCheck.Failed; // offline, GitHub down, a broken release: the next check tries again
        }
    }

    /// Called as the app quits: the update is applied after it exits, and the app opens again
    /// only when asked to.
    public void ApplyOnExit(bool restart = false)
    {
        if (ready is null) return;
        manager.WaitExitThenApplyUpdates(ready.TargetFullRelease, silent: true, restart: restart, []);
    }
}
