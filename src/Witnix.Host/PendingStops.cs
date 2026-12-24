using System.Collections.Concurrent;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The recordings whose Stop failed, tried again while the Host runs.
/// Lock: pendingStops is changed under recordingGate (the recording's); Enqueue only asks. What is
/// taken under recordingGate here: live's, deletingAudio, the queue's and the state's.
sealed class PendingStops(CancellationTokenSource exit, SemaphoreSlim recordingGate, Func<AppSettings> settings,
    Func<RecordingSession?> session, Action<Func<HostState, HostState>> update, MeetingDetection meetings,
    RecordingRecovery recovery, Func<RecordingFolder, bool, string?> concluded, Action<string> changed)
{
    /// What a Stop that failed knew, to finish as it would have: the stretches and the time of the
    /// stop are the session's.
    sealed record PendingStop(RecordingSession Session, double? KeepSeconds, string? MeetingName, string Message);

    // changed under recordingGate; Enqueue only asks
    readonly ConcurrentDictionary<string, PendingStop> pendingStops = new(StringComparer.OrdinalIgnoreCase);

    internal TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    /// A recording whose Stop failed (a file in use, a full disk) keeps its tracks and looks open:
    /// it is tried again while the Host runs, so that it does not wait for a restart.
    internal async Task RetryPendingStopAsync(string dir)
    {
        foreach (var delay in RetryDelays)
        {
            try { await Task.Delay(delay, exit.Token); } catch (OperationCanceledException) { return; }
            if (await TryFinishPendingAsync(dir)) return;
        }
        HostLog.Write($"{Path.GetFileName(dir)} is still not saved: left for the next start");
    }

    /// True when there is nothing left to try: finished now or already, or deleted.
    internal async Task<bool> TryFinishPendingAsync(string dir)
    {
        await recordingGate.WaitAsync();
        try
        {
            var rec = new RecordingFolder(dir);
            if (session()?.Folder.Directory == rec.Directory) return false;
            try
            {
                if (rec.LoadMetadata() is not { IsOpen: true } meta)
                {
                    pendingStops.TryRemove(dir, out _);
                    return true;
                }
                if (pendingStops.TryGetValue(dir, out var pending))
                {
                    var kept = await Task.Run(() => pending.Session.StopAsync(settings().General.MinRecordingLength, pending.KeepSeconds));
                    pendingStops.TryRemove(dir, out _);
                    if (kept) meetings.NameAfterMeeting(rec, pending.MeetingName);
                    update(s => s.LastError == pending.Message ? s with { LastError = null } : s);
                    concluded(rec, kept);
                    return true;
                }
                // a part with no Stop to run again (a discarded one)
                if (!meta.IsContinuing) return true;
                await Task.Run(() => recovery.RecoverPart(rec, meta));
            }
            catch (Exception e)
            {
                HostLog.Write($"{rec.Name} could not be saved yet: {e.GetType().Name}: {e.Message}");
                return false;
            }
            changed(rec.Directory);
            return true;
        }
        finally
        {
            recordingGate.Release();
        }
    }

    public bool Contains(string dir) => pendingStops.ContainsKey(dir);

    /// A Stop that failed: kept with what it knew, and tried again from now on.
    public void Add(RecordingSession current, double? keepSeconds, string? meetingName, string message)
    {
        pendingStops[current.Folder.Directory] = new(current, keepSeconds, meetingName, message);
    }
}
