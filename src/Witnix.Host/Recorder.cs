using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The recording in progress: start, pause, mute, stop, discard and the Host's shutdown.
/// Locks: recordingGate (shared with the recovery, the pending stops, live transcription and the
/// audio's deletion) covers the session and every start and stop; closingGate protects the token
/// that gives up on a disk, and quitting. Order: recordingGate first, then closingGate, live's,
/// deletingAudio, the queue's, the state's (under which the queue's is taken too).
sealed class Recorder(CancellationTokenSource exit, SemaphoreSlim recordingGate, Func<AppSettings> settings, Func<HostState> state,
    Action<Func<HostState, HostState>> update, Action<LevelUpdate> levels, Action<string> changed, Action<string> enqueue,
    RecordingDeletion deletion, RecordingRecovery recovery, MeetingMicrophoneLink microphone, MeetingDetection meetings,
    LiveRuns live, PendingStops pendingStops)
{
    AppSettings Settings => settings();
    MeetingMicrophone? MeetingMic => microphone.MeetingMic;

    RecordingSession? session;
    public RecordingSession? Session => session;

    /// What a recording captures from, when not the devices asked for; tests replace it.
    public Func<(ICaptureSource? System, List<ICaptureSource> Mics)>? CaptureSources { get; set; }

    /// Null: the machine's clocks. Tests move their own.
    internal Clocks? Clocks { get; set; }

    public async Task StartRecordingAsync(StartRecording request) => await StartRecordingAsync(request, meetingApp: null);

    /// meetingApp: see RecordingSession.Start; set when its meeting started the recording.
    /// meetingName: reads the meeting's name, for the first state to have it.
    public async Task StartRecordingAsync(StartRecording request, string? meetingApp, Func<string?>? meetingName = null)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is not null) throw new InvalidOperationException("Already recording.");
            if (request.ContinueDirectory is { } continued && deletion.IsProcessing(continued))
                throw new InvalidOperationException("The recording is being transcribed: it can be continued when that ends.");
            if (request.ContinueDirectory is { } marked) deletion.RefuseWhileAudioGoes(marked);
            Directory.CreateDirectory(Settings.Output.Directory);
            var meetingMic = microphone.MicrophoneFor(meetingApp);
            try
            {
                session = RecordingSession.Start(Settings.Output.Directory, request, levels, meetingApp, CaptureSources, Clocks, meetingMic);
            }
            catch (Exception e)
            {
                HostLog.Write($"recording failed to start, 0x{e.GetBaseException().HResult:X8}: {e.Message}");
                throw;
            }
            recovery.Forget(session.CaptureDirectory); // a new part, in the folder of one discarded before
            session.SetMicGain((float)Settings.Audio.MicGain);
            live.Remove(session.Folder.Directory); // what was live in an earlier part is not this one's
            // live transcription waits to be asked for (a button, or the MCP server for the user):
            // it keeps the Worker and its models in memory for the whole meeting
            microphone.FollowMeetingMicrophone(session, meetingMic, Settings.Audio.MicMuteOnStart);
            if (session.IsContinuation) changed(session.Folder.Directory);
            meetings.Started();
            var name = meetingName?.Invoke();
            update(s => s with { Recording = RecordingStatus.Recording, RecordingDirectory = session.Folder.Directory, RecordingStartedUtc = session.StartedUtc, SystemAudioSilent = false, SystemStalled = false, DiskWrite = DiskWrite.Ok, LiveTranscribing = false, LiveDraft = false, LiveDownload = null, LiveProblem = null, AutoStartedBy = meetingApp, MeetingName = name, RecordingMic = session.Mic, RecordingOutput = session.Output, PausedAtUtc = null, PausedSeconds = 0, MicMuted = Settings.Audio.MicMuteOnStart, VoiceOff = MeetingMic!.Voice });
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// Stops the recording and deletes it, asked for by the user: nothing is kept or queued.
    public async Task DiscardRecordingAsync() => await StopRecordingAsync(discard: true);

    // an automatic recording stopped by hand after its call is over ends where the call did
    public Task<string?> StopRecordingAsync() => StopRecordingAsync(discard: false, cutAfterMeeting: meetings.AutoStarted);

    public async Task<string?> StopRecordingAsync(bool discard, bool cutAfterMeeting = false)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is null) return null;
            update(s => s with { Recording = RecordingStatus.Stopping });
            var current = session;
            session = null;
            current.AskStop(); // the stop's time is now, however long the microphone takes to be let go
            await microphone.LeaveMeetingMicrophoneAsync();
            var liveRun = live.Find(current.Folder.Directory);
            liveRun?.Stop();
            var kept = false;
            double? keep = null;
            using var giveUp = new CancellationTokenSource();
            lock (closingGate)
            {
                closingTracks = giveUp;
                giveUp.CancelAfter(quitting ? ShutdownCloseLimit : CloseLimit);
            }
            current.GiveUp = giveUp.Token;
            // before anything is deleted: a part that cannot be dropped now is never joined
            if (discard && current.IsContinuation) recovery.MarkDiscarded(current.CaptureDirectory);
            try
            {
                keep = cutAfterMeeting && !discard ? meetings.GoneAt : null;
                if (keep is { } seconds) liveRun?.CutAt(seconds);
                kept = await current.StopAsync(discard ? int.MaxValue : Settings.General.MinRecordingLength, keep);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                HostLog.Write($"stop failed, {current.Folder.Name} {(discard ? "is discarded all the same" : "is left open")}: {e.GetType().Name}: {e.Message}");
                if (discard) DiscardAfterFailedStop(current);
                else
                {
                    var message = current.IsContinuation
                        ? "The new part could not be added to the recording because its audio file is in use. The part is kept and is added shortly, or at the latest the next time Witnix starts."
                        : "The recording could not be saved: a file is in use or the disk is full. The audio is kept and the recording is saved shortly, or at the latest the next time Witnix starts.";
                    // what the meeting said is kept for later: the next recording replaces it here
                    pendingStops.Add(current, keep, meetings.Title, message);
                    changed(current.Folder.Directory);
                    _ = pendingStops.RetryPendingStopAsync(current.Folder.Directory);
                    throw new IOException(message, e);
                }
            }
            finally
            {
                lock (closingGate) closingTracks = null;
                // named before the app hears of the stop: its title does not go back to the date
                // for a moment (the app shows the meeting's name until then)
                if (kept) meetings.NameAfterMeeting(current.Folder, meetings.Title);
                update(s => s with { Recording = RecordingStatus.Idle, RecordingDirectory = null, RecordingStartedUtc = null, MeetingEnd = null, MicStalled = false, SystemStalled = false, LiveTranscribing = false, LiveDraft = false, LiveDownload = null, LiveProblem = null, AutoStartedBy = null, MeetingName = null, RecordingMic = null, RecordingOutput = null, PausedAtUtc = null, PausedSeconds = 0, MicMuted = false, VoiceOff = VoiceOff.None,
                    DiskWrite = !discard && current.DiskWrite == DiskWrite.Lost ? DiskWrite.Lost : DiskWrite.Ok });
                meetings.Ended();
            }
            if (discard)
            {
                // a new recording's folder goes (a continued one stays as it was)
                live.Remove(current.Folder.Directory);
                if (!current.IsContinuation) FolderRemoval.DiscardFolder(current.Folder.Directory);
                HostLog.Write($"recording discarded by the user: {current.Folder.Name}");
                changed(current.Folder.Directory);
                return null;
            }
            return Concluded(current.Folder, kept);
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// What follows a recording's Stop. Not kept (too short): a new recording's folder went (the
    /// list drops it), a continued one is as it was before the part.
    public string? Concluded(RecordingFolder folder, bool kept)
    {
        var dir = folder.Directory;
        if (!kept)
        {
            live.Remove(dir);
            changed(dir);
            return null;
        }
        var duration = folder.ReadMetadata(retry: true)?.Duration ?? 0;
        var job = Settings.General.AutoTranscribe && duration >= Settings.Transcription.MinDuration;
        // saved before the app hears of it, so that it reads the text there is
        if (!job) live.KeepDraft(dir);
        changed(dir);
        if (job) enqueue(dir);
        return dir;
    }

    /// Discarding does not depend on the recording having been mixed or saved. The tracks are
    /// closed by now.
    void DiscardAfterFailedStop(RecordingSession current)
    {
        if (!current.IsContinuation) return; // the whole folder goes, as in any discard
        FolderRemoval.DiscardFolder(current.CaptureDirectory);
        try
        {
            RecordingStore.Update(current.Folder, m => { if (m.IsContinuing) m.DropPart(); });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"the discarded part of {current.Folder.Name} is still listed: {e.Message}");
            _ = pendingStops.RetryPendingStopAsync(current.Folder.Directory);
        }
    }

    public void SetMicMuted(bool muted)
    {
        if (session is not { } s) return;
        if (MeetingMic is { } mic) mic.SetUserMuted(muted);
        else s.SetMicMuted(muted);
        update(st => st with { MicMuted = muted, VoiceOff = MeetingMic?.Voice ?? VoiceOff.None });
    }

    /// Pauses or resumes the recording. A meeting that ends while paused stops it as usual.
    public async Task SetPausedAsync(bool paused)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is not { } s) throw new InvalidOperationException("Nothing is being recorded.");
            if (s.SetPaused(paused)) update(st => st with { PausedAtUtc = s.PausedAtUtc, PausedSeconds = s.PausedSeconds });
        }
        finally
        {
            recordingGate.Release();
        }
    }

    public void SetMicGain(float gain) => session?.SetMicGain(gain);

    /// Polled while recording: per-app capture of Teams or Zoom records silence (they opt out).
    public void RefreshSilentWarning()
    {
        if (session is not { } s) return;
        s.CheckSuspension();
        if (s.PausedSeconds != state().PausedSeconds)
            update(st => st.RecordingDirectory == s.Folder.Directory ? st with { PausedSeconds = s.PausedSeconds } : st);
        if (s.DiskWrite != state().DiskWrite) update(st => st.RecordingDirectory == s.Folder.Directory ? st with { DiskWrite = s.DiskWrite } : st);
        if (s.SystemStalled != state().SystemStalled)
        {
            HostLog.Write(s.SystemStalled ? "warning: the system audio stopped" : "the system audio is back");
            update(st => st with { SystemStalled = s.SystemStalled });
        }
        if (DateTime.UtcNow - s.StartedUtc > TimeSpan.FromSeconds(15) && s.SystemSilent != state().SystemAudioSilent)
            update(st => st with { SystemAudioSilent = s.SystemSilent });
        if (s.Mic != state().RecordingMic || s.Output != state().RecordingOutput)
            update(st => st with { RecordingMic = s.Mic, RecordingOutput = s.Output }); // followed the meeting app
        if (s.MicStalled != state().MicStalled)
        {
            HostLog.Write(s.MicStalled ? "warning: the microphone stopped delivering audio" : "the microphone is delivering audio again");
            update(st => st with { MicStalled = s.MicStalled });
        }
    }

    /// How long a Stop goes on trying to write what a failing disk has not taken, for all tracks.
    internal TimeSpan CloseLimit { get; set; } = ChunkWriter.DefaultCloseLimit;
    internal TimeSpan ShutdownCloseLimit { get; set; } = TimeSpan.FromSeconds(2);

    // under closingGate
    readonly Lock closingGate = new();
    CancellationTokenSource? closingTracks;
    bool quitting;

    /// Ends the Host whatever Stop does: what it could not save is on disk, and the next start
    /// finishes it. Retries still waiting are not waited for.
    public async Task ShutdownAsync()
    {
        // an OS shutdown gives little time, to a stop already waiting for the disk too
        lock (closingGate)
        {
            quitting = true;
            closingTracks?.CancelAfter(ShutdownCloseLimit);
        }
        try
        {
            await StopRecordingAsync();
        }
        catch (Exception e)
        {
            HostLog.Write($"stop failed while quitting, the recording is finished at the next start: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            exit.Cancel();
        }
    }
}
