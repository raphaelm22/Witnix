using StreamJsonRpc;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host;

/// Runs one job at a time: transcribe → diarize → save, against the Worker. The job is bound to
/// its recording folder, never to whatever the UI shows. A Worker that dies or stops reporting
/// progress is killed and restarted, and the job is tried once more on the CPU; a second failure
/// fails the job, with the audio safe on disk.
sealed class JobRunner(HostCore core, WorkerSupervisor worker)
{
    /// No progress for this long means a hung driver: the Worker is killed. (A first GPU
    /// compile takes about 40 s and every batch reports.)
    static readonly TimeSpan Watchdog = TimeSpan.FromMinutes(3);

    CancellationTokenSource? currentJob;
    string? currentDir;

    /// Tests stand in for the Worker's job.
    internal Func<string, CancellationToken, Task<string?>>? Job;

    public async Task RunAsync(CancellationToken stop)
    {
        worker.Progress += OnProgress;
        while (!stop.IsCancellationRequested)
        {
            string dir;
            try { dir = await core.Queue.NextAsync(stop); }
            catch (OperationCanceledException) { break; }

            using var job = CancellationTokenSource.CreateLinkedTokenSource(stop);
            currentJob = job;
            currentDir = dir;
            core.SetJob(new JobState(dir, JobStages.Preparing, 0, 0, null));
            // quitting is a cancel too: the Worker may be in a batch or a download it does not stop
            // (cancelled first, or the dead Worker would look like a failure to retry on the CPU)
            using var quitting = stop.Register(() =>
            {
                job.Cancel();
                worker.Kill();
            });
            try
            {
                HostLog.Write($"job started: {Path.GetFileName(dir)}");
                var meetingEnd = HostCore.BringsNewText(new RecordingFolder(dir));
                var note = await (Job ?? RunJobWithRetryAsync)(dir, job.Token);
                HostLog.Write($"job done: {Path.GetFileName(dir)}" + (note is null ? "" : "; " + note));
                core.SetError(note is null ? null : $"{Path.GetFileName(dir)}: {note}");
                if (meetingEnd) AfterMeeting(dir);
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                core.SetError(null); // cancelled by the user
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                HostLog.Write($"job failed: {Path.GetFileName(dir)}: {e}");
                core.SetError($"{Path.GetFileName(dir)}: {e.Message}");
            }
            catch (Exception)
            {
                // quitting: the job stays queued for the next start
                HostLog.Write($"job interrupted: {Path.GetFileName(dir)}");
            }
            finally
            {
                currentJob = null;
                currentDir = null;
                // a cancelled job was taken off by who cancelled it, and may be queued again since
                // nothing here may end the loop: no other recording would be transcribed
                try
                {
                    if (!job.IsCancellationRequested) core.Queue.Complete(dir);
                }
                catch (Exception e)
                {
                    HostLog.Write($"job not taken off the queue: {Path.GetFileName(dir)}: {e}");
                }
                core.SetJob(null);
            }
        }
        worker.Progress -= OnProgress;
    }

    // the job is done whatever happens to the prompt after it
    void AfterMeeting(string dir)
    {
        try
        {
            core.MeetingTranscribed(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"the prompt was not run on {Path.GetFileName(dir)}: {e.Message}");
        }
    }

    /// Cancel = kill: OpenVINO cannot stop in the middle of a batch.
    public void CancelCurrent()
    {
        if (currentDir is { } dir) core.Queue.Complete(dir);
        currentJob?.Cancel();
        worker.Kill();
    }

    /// Returns what went partly wrong (the speakers could not be identified), or null.
    async Task<string?> RunJobWithRetryAsync(string dir, CancellationToken ct)
    {
        try
        {
            return await RunJobAsync(dir, forceCpu: false, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsWorkerFailure(e))
        {
            HostLog.Write($"worker failure, retrying on the CPU: {e.Message}");
            core.SetJob(new JobState(dir, JobStages.RetryOnCpu, 0, 0, "CPU"));
            return await RunJobAsync(dir, forceCpu: true, ct);
        }
    }

    static bool IsWorkerFailure(Exception e) =>
        e is ConnectionLostException or ObjectDisposedException or TimeoutException or IOException
        || (e is OperationCanceledException);

    async Task<string?> RunJobAsync(string dir, bool forceCpu, CancellationToken ct)
    {
        string? note = null;
        using var lease = await worker.AcquireAsync(ct);
        var api = lease.Api;
        var rec = new RecordingFolder(dir);
        var settings = core.Settings;
        var device = forceCpu ? Device.Cpu : DeviceFor(settings);
        var audio = rec.AudioPath("combined", retry: true) ?? rec.AudioPath("mic", retry: true) ?? rec.AudioPath("system", retry: true)
            ?? throw new FileNotFoundException("The recording has no audio.");

        // models: download what is missing; full diarization only with the PLDA or a token for it
        var token = core.HuggingFaceToken;
        var status = await Watched(c => api.GetModelsStatusAsync(device, settings.Transcription.Model, c), ct);
        var pldaPresent = status.Models.Any(m => m.Name == "plda" && m.Present);
        var canDiarize = settings.Diarization.Enabled && (pldaPresent || token is not null);
        if (!status.TranscriptionReady || (canDiarize && !status.DiarizationReady))
        {
            core.SetJob(new JobState(dir, JobStages.Downloading, 0, 0, null));
            await core.ModelsGate.WaitAsync(ct);
            try
            {
                status = await Watched(c => api.EnsureModelsAsync(canDiarize, token, device, settings.Transcription.Model, c), ct);
            }
            catch (RemoteInvocationException e) when (canDiarize)
            {
                // the speaker models failed to download: the text still comes, with "you"/"remote"
                HostLog.Write($"speaker models unavailable: {e.Message}");
                note = "speakers not identified, their models could not be downloaded (" + e.Message + ")";
                canDiarize = false;
                status = await Watched(c => api.EnsureModelsAsync(false, token, device, settings.Transcription.Model, c), ct);
            }
            finally
            {
                core.ModelsGate.Release();
            }
        }

        // a continued meeting: only the part after `from` is new, what came before is kept as
        // it is (with its corrections). Without a transcript yet, the whole recording is done.
        var pending = rec.LoadMetadata()?.TranscribeFrom;
        var earlier = pending is null ? null : rec.ReadTranscript(retry: true);
        var from = earlier is null ? 0 : pending!.Value;
        var firstNew = earlier?.Segments.Count(s => s.Start < from) ?? 0;

        // 1) transcription: the text is saved and shown before diarization starts. With live
        //    transcription, only the tail after what it covered is left.
        core.SetJob(new JobState(dir, JobStages.Transcribing, 0, 0, null));
        var (liveSegments, doneUntil) = await LiveResultAsync(dir);
        var t = await Watched(c => api.TranscribeAsync(new TranscribeRequest(audio, from + doneUntil / 16000.0, settings.Transcription.ModelLanguage(), device, settings.Transcription.Model), c), ct);
        var transcript = Transcript.Create(earlier?.Language is { Length: > 0 } lang ? lang : settings.Transcription.ModelLanguage() ?? "", t.DurationSeconds);
        foreach (var s in earlier?.Segments.Take(firstNew) ?? []) transcript.Append(s);
        foreach (var s in liveSegments.Concat(t.Segments)) transcript.Add(s.Start, s.End, s.Text);
        rec.SaveTranscript(transcript);
        core.NotifyRecordingChanged(dir);

        // 2) speakers, for every new segment: live ones too
        var segments = transcript.Segments.Select(s => (s.Start, s.End)).ToList();
        var added = segments.Skip(firstNew).ToList();
        var before = transcript.Segments.Take(firstNew).Select(s => s.Speaker).ToArray();
        string[] labels;
        Dictionary<string, double[]>? voices = null;
        if (canDiarize && status.DiarizationReady)
        {
            core.SetJob(new JobState(dir, JobStages.Speakers, 0, 0, null));
            var known = earlier is null ? [] : RecordingVoices.LoadEmbeddings(rec);
            var again = earlier is not null && known.Count == 0 && before.Any(l => l.StartsWith("SPEAKER_", StringComparison.Ordinal));
            // the part alone; the whole meeting when the earlier voices were not kept
            var d = await Watched(c => api.DiarizeAsync(new DiarizeRequest(audio, device, settings.Diarization.MaxSpeakers, again ? 0 : from), c), ct);
            var found = d.Centroids.ToDictionary(kv => kv.Key, kv => kv.Value.Select(x => (double)x).ToArray(), StringComparer.Ordinal);
            if (earlier is null)
            {
                labels = ByOverlap(segments, d.Turns);
                voices = found;
            }
            else if (again)
            {
                var all = ByOverlap(segments, d.Turns);
                var map = PartSpeakers.ByOverlap(before.Select((l, i) => (l, all[i], segments[i].End - segments[i].Start)), all.Distinct(), before);
                labels = [.. before, .. all.Skip(firstNew).Select(l => map[l])];
                voices = found.ToDictionary(kv => map.GetValueOrDefault(kv.Key, kv.Key), kv => kv.Value, StringComparer.Ordinal);
            }
            else
            {
                var part = ByOverlap(added, d.Turns);
                var map = PartSpeakers.ByVoice(known, found, before);
                labels = [.. before, .. part.Select(l => map.GetValueOrDefault(l, l))];
                voices = PartSpeakers.Merge(known, found, map);
            }
        }
        else
        {
            var part = await Watched(c => api.SimpleDiarizeAsync(new SimpleDiarizeRequest(
                rec.AudioPath("mic", retry: true), rec.AudioPath("system", retry: true), added.Select(s => new[] { s.Start, s.End }).ToList()), c), ct);
            labels = [.. before, .. part];
        }

        // "me": the speaker heard mostly on the microphone (without diarization, "You" is)
        try
        {
            var self = canDiarize && status.DiarizationReady
                ? await Watched(c => PickSelfAsync(api, rec, segments, labels, c), ct)
                : labels.Contains("You") ? "You" : null;
            SelfSpeaker.Write(rec, self);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // only the side the balloons are on: the UI asks again later
        }

        // 3) speakers onto the transcript as it is now: edits made meanwhile are kept
        var current = rec.ReadTranscript(retry: true) ?? transcript;
        var segs = current.Segments;
        if (segs.Count == labels.Length)
            for (var i = firstNew; i < labels.Length; i++) segs[i].Speaker = labels[i];
        if (voices is not null && settings.Diarization.VoiceProfiles)
        {
            note = ApplyVoices(rec, voices, core.VoiceProfiles) ?? note;
        }
        rec.SaveTranscript(current);
        if (pending is not null) RecordingStore.Update(rec, m => m.TranscribeFrom = null);
        core.NotifyRecordingChanged(dir);
        return note;
    }

    /// Keeps the recording's voices and names the known ones. Returns what went wrong, or null:
    /// held voice profiles never cost the job its transcript. (An IOException escaping here
    /// would read as a Worker failure.)
    internal static string? ApplyVoices(RecordingFolder rec, IReadOnlyDictionary<string, double[]> voices, VoiceProfileStore store)
    {
        Exception? failed = null;
        try
        {
            var (names, _) = RecordingVoices.ApplyToRecording(rec, voices, rec.ReadSpeakerNames(retry: true), store,
                trainingFailed: e => failed = e);
            rec.WriteSpeakerNames(names);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            failed = e;
        }
        if (failed is null) return null;
        HostLog.Write($"voice profiles not applied to {rec.Name}: {failed.Message}");
        return "voice profiles not applied (" + failed.Message + ")";
    }

    /// The speaker heard mostly on the microphone, from the Worker's per-segment comparison of
    /// the two tracks. Null without both tracks: then there is nothing to tell people apart.
    internal static async Task<string?> PickSelfAsync(IWorkerApi api, RecordingFolder rec, IReadOnlyList<(double Start, double End)> segments,
        IReadOnlyList<string> labels, CancellationToken ct)
    {
        if (rec.AudioPath("mic", retry: true) is not { } mic || rec.AudioPath("system", retry: true) is not { } system) return null;
        var side = await api.SimpleDiarizeAsync(new SimpleDiarizeRequest(mic, system, segments.Select(s => new[] { s.Start, s.End }).ToList()), ct);
        return SelfSpeaker.Pick(segments, labels, side.Select(l => l == "You").ToList());
    }

    /// What live transcription covered: nothing when there was none or it failed (then the job
    /// transcribes everything). A retry after a Worker failure starts from scratch too.
    async Task<(IReadOnlyList<TranscriptSegment>, long)> LiveResultAsync(string dir)
    {
        if (core.TakeLive(dir) is not { } live) return ([], 0);
        await live.Running;
        return live.Failed is null ? live.Result : ([], 0);
    }

    internal static Device DeviceFor(AppSettings settings) => settings.Transcription.Device switch
    {
        ComputeDevice.Cpu => Device.Cpu,
        ComputeDevice.Gpu => Device.Gpu,
        ComputeDevice.Nvidia => Device.Nvidia,
        _ => Device.Auto,
    };

    /// Runs a Worker call under the watchdog: cancelled (and the Worker killed) when no progress
    /// arrives for Watchdog.
    async Task<T> Watched<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        using var hung = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lastProgress = DateTime.UtcNow;
        using var timer = new Timer(HostLog.Guarded("watchdog", () =>
        {
            if (DateTime.UtcNow - lastProgress > Watchdog)
            {
                hung.Cancel();
                worker.Kill();
            }
        }), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        try
        {
            return await call(hung.Token);
        }
        catch (OperationCanceledException) when (hung.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The Worker made no progress for {Watchdog.TotalMinutes:0} minutes and was restarted.");
        }
    }

    DateTime lastProgress;

    void OnProgress(object? sender, WorkerProgress p)
    {
        lastProgress = DateTime.UtcNow;
        var job = core.State.CurrentJob;
        if (job is null) return;
        var stage = p.Stage switch
        {
            WorkerStage.Download => JobStages.Downloading,
            WorkerStage.Transcribe => JobStages.Transcribing,
            WorkerStage.Diarize => JobStages.Speakers,
            WorkerStage.DeviceFallback => JobStages.GpuFallback,
            _ => job.Stage,
        };
        core.SetJob(job with { Stage = stage, Done = p.Done, Total = p.Total, Device = p.Detail is "NVIDIA" or "GPU" or "CPU" ? p.Detail : job.Device });
    }

    /// The Python app's _merge_diarization_with_transcript: the speaker whose turns overlap the
    /// segment most, "Unknown" when none does.
    internal static string[] ByOverlap(IReadOnlyList<(double Start, double End)> segments, IReadOnlyList<SpeakerTurn> turns) =>
        segments.Select(s =>
        {
            var best = "Unknown";
            var bestOverlap = 0.0;
            foreach (var t in turns)
            {
                var overlap = Math.Max(0, Math.Min(s.End, t.End) - Math.Max(s.Start, t.Start));
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    best = t.Speaker;
                }
            }
            return best;
        }).ToArray();
}
