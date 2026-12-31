using StreamJsonRpc;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host;

/// Runs one job at a time: transcribe → diarize → save, against the Worker. The job is bound to
/// its recording folder, never to whatever the UI shows. A Worker that dies or stops reporting
/// progress (WorkerWatch) is killed and restarted, and the job goes on once more from where it was:
/// on the CPU, or, when the light engine was transcribing, with Whisper on the device of the
/// settings. A second failure fails the job, with the audio safe on disk. An error with a file
/// fails it at once.
sealed class JobRunner(HostCore core, WorkerSupervisor worker)
{
    CancellationTokenSource? currentJob;
    string? currentDir;
    Progress? done;             // the current job's
    volatile WorkerWatch? watch; // the call to the Worker under way

    /// Tests stand in for the Worker's job.
    internal Func<string, CancellationToken, Task<JobProblem?>>? Job;

    /// The time the computer was awake, and how often the Worker's silence is looked at; tests
    /// have their own.
    internal Func<TimeSpan> Awake { get; init; } = () => AwakeClock.Now;
    internal TimeSpan WatchPeriod { get; init; } = TimeSpan.FromSeconds(10);

    /// What a job has got done, for its second attempt to go on from.
    sealed class Progress
    {
        readonly Lock gate = new();
        readonly List<TranscriptSegment> segments = [];
        double until;

        /// The part of the recording to transcribe (all of it: From 0, no Earlier), read once: the
        /// first attempt may already have saved its text there.
        public (double? Pending, Transcript? Earlier, double From)? Part;

        /// The text is on disk; Kept: the segments that were there before this part.
        public (Transcript Transcript, int Kept)? Saved;

        /// The engine the first attempt got from the Worker; a second one keeps it.
        public TranscriptionEngine? Engine;

        /// Why the light engine was due and could not be used.
        public string? LightUnavailable;

        /// Live transcription, or a job's attempt that was lost, wrote part of the text with the
        /// light engine.
        public bool PartLight;

        /// The light engine is transcribing now: a Worker lost meanwhile is its doing.
        public volatile bool InLight;

        /// The text starts with the live draft.
        public bool UsedDraft;

        /// Whisper takes over a text started with the draft: all of it is to be done again, and
        /// what the call under way still tells of it is not wanted.
        public bool Redo;

        /// The user gave the job up.
        public volatile bool ByUser;

        /// The final text is never the draft followed by Whisper's: what was transcribed goes, and
        /// Whisper does the whole of it.
        public void DropDraft()
        {
            lock (gate)
            {
                segments.Clear();
                until = 0;
                UsedDraft = PartLight = false;
                Redo = true;
                Engine = TranscriptionEngine.Whisper;
            }
        }

        /// Transcribed so far: the text, and the second of the recording it reaches.
        public (List<TranscriptSegment> Segments, double Until) Transcribed
        {
            get { lock (gate) return ([.. segments], until); }
        }

        /// A batch heard late, of an attempt already over, is behind what is known and left out.
        public void Add(IReadOnlyList<TranscriptSegment> batch, double reaches)
        {
            lock (gate)
            {
                if (Redo || reaches <= until) return;
                PartLight |= InLight && batch.Count > 0;
                segments.AddRange(batch);
                until = reaches;
            }
        }
    }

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
            done = new Progress();
            core.ForgetJobProblem(dir);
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
                var problem = await (Job ?? RunJobWithRetryAsync)(dir, job.Token);
                HostLog.Write($"job done: {Path.GetFileName(dir)}" + (problem is null ? "" : $"; {problem.Code}: {problem.Detail}"));
                core.SetError(null);
                if (problem is not null) core.SetJobProblem(problem);
                if (meetingEnd) AfterMeeting(dir);
            }
            // whatever the killed Worker's call ends in: a job stopped on purpose has not failed
            catch (Exception) when (job.IsCancellationRequested && !stop.IsCancellationRequested)
            {
                core.SetError(null);
                // not when stopped to delete the recording: it may go back to the queue
                if (done.ByUser) KeepDraft(dir);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                HostLog.Write($"job failed: {Path.GetFileName(dir)}: {e}");
                core.SetJobProblem(ProblemOf(dir, e));
                DropBestQuality(dir);
                KeepDraft(dir);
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

    /// What the user is told of a job that failed: with the text already saved, only the speakers
    /// are missing.
    JobProblem ProblemOf(string dir, Exception e) => new(dir,
        done?.Saved is not null ? JobErrors.Speakers : e switch
        {
            TimeoutException => JobErrors.Stuck,
            WorkerLostException => JobErrors.EngineStopped,
            NoAudioException => JobErrors.NoAudio,
            _ => JobErrors.Failed,
        }, e.Message);

    sealed class NoAudioException() : FileNotFoundException("The recording has no audio.");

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

    /// The user gave the job up; CancelCurrent alone is also how a delete stops one that may go
    /// back to the queue.
    public void CancelByUser()
    {
        var dir = currentDir;
        if (done is { } going) going.ByUser = true;
        CancelCurrent();
        if (dir is not null) DropBestQuality(dir);
    }

    // no final text came: the draft held for this job becomes the recording's text
    void KeepDraft(string dir)
    {
        if (done?.Saved is not null) return;
        core.KeepDraft(dir);
        core.NotifyRecordingChanged(dir);
    }

    /// Returns what went partly wrong (the speakers could not be identified), or null.
    async Task<JobProblem?> RunJobWithRetryAsync(string dir, CancellationToken ct)
    {
        var progress = done!;
        try
        {
            return await RunJobAsync(dir, progress, forceCpu: false, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsWorkerFailure(e) && progress.InLight)
        {
            // the GPU had no part in it: Whisper takes over where the settings say
            HostLog.Write($"worker failure in the light engine, going on with Whisper: {e.Message}");
            progress.InLight = false;
            if (progress.UsedDraft) progress.DropDraft();
            progress.Engine = TranscriptionEngine.Whisper;
            progress.LightUnavailable = e.Message;
            core.SetJob(new JobState(dir, JobStages.Preparing, 0, 0, null));
            return await RunJobAsync(dir, progress, forceCpu: false, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsWorkerFailure(e))
        {
            HostLog.Write($"worker failure, going on on the CPU from {(progress.Saved is null
                ? FormattableString.Invariant($"{progress.Transcribed.Until:0} s") : "the speakers")}: {e.Message}");
            core.SetJob(new JobState(dir, JobStages.RetryOnCpu, 0, 0, "CPU"));
            return await RunJobAsync(dir, progress, forceCpu: true, ct);
        }
    }

    // a cancel nobody asked for is the Worker's too
    static bool IsWorkerFailure(Exception e) => e is WorkerLostException or TimeoutException or OperationCanceledException;

    async Task<JobProblem?> RunJobAsync(string dir, Progress progress, bool forceCpu, CancellationToken ct)
    {
        JobProblem? problem = null;
        using var lease = await worker.AcquireAsync(ct);
        var api = lease.Api;
        var rec = new RecordingFolder(dir);
        var settings = core.Settings;
        var device = forceCpu ? Device.Cpu : DeviceFor(settings);
        var audio = rec.AudioPath("combined", retry: true) ?? rec.AudioPath("mic", retry: true) ?? rec.AudioPath("system", retry: true)
            ?? throw new NoAudioException();

        var metadata = rec.LoadMetadata();
        var bestQuality = metadata?.BestQuality == true;
        // a second attempt keeps the engine of the first; one that died before knowing it must
        // not take the CPU it now runs on for a computer without a GPU
        var choice = bestQuality ? TranscriptionEngine.Whisper : settings.Transcription.Engine;
        var engine = progress.Engine ?? (forceCpu && choice == TranscriptionEngine.Auto ? TranscriptionEngine.Whisper : choice);
        var language = settings.Transcription.Language;
        var whisperModel = bestQuality ? WhisperModels.ForBestQuality(settings.Transcription.Model) : settings.Transcription.Model;

        // models: download what is missing; full diarization only with the PLDA or a token for it
        var token = core.HuggingFaceToken;
        var status = await Watched("models", device, c => api.GetModelsStatusAsync(device, whisperModel, engine, language, c), ct);
        progress.Engine ??= status.Engine;
        engine = progress.Engine.Value;
        progress.LightUnavailable ??= status.LightUnavailable;
        var pldaPresent = status.Models.Any(m => m.Name == "plda" && m.Present);
        var canDiarize = settings.Diarization.Enabled && (pldaPresent || token is not null);
        if ((progress.Saved is null && !status.TranscriptionReady) || (canDiarize && !status.DiarizationReady))
        {
            core.SetJob(new JobState(dir, JobStages.Downloading, 0, 0, null));
            await core.ModelsGate.WaitAsync(ct);
            try
            {
                status = await Watched("model download", device, c => api.EnsureModelsAsync(canDiarize, token, device, whisperModel, engine, language, c), ct);
            }
            catch (RemoteInvocationException e) when (canDiarize)
            {
                // the speaker models failed to download: the text still comes, with "you"/"remote"
                HostLog.Write($"speaker models unavailable: {e.Message}");
                problem = new JobProblem(dir, JobErrors.SpeakerModels, e.Message);
                canDiarize = false;
                status = await Watched("model download", device, c => api.EnsureModelsAsync(false, token, device, whisperModel, engine, language, c), ct);
            }
            finally
            {
                core.ModelsGate.Release();
            }
        }

        // a continued meeting: only the part after `from` is new, what came before is kept as
        // it is (with its corrections). Without a transcript yet, the whole recording is done.
        if (progress.Part is null)
        {
            // a draft nobody replaced is no text: it is transcribed again with what came after it
            var transcribeFrom = metadata?.DraftFrom is not { } draft ? metadata?.TranscribeFrom
                : draft <= 0 ? null : Math.Min(metadata.TranscribeFrom ?? draft, draft);
            // the best quality redoes the whole meeting, a part still to transcribe included
            var there = transcribeFrom is null || bestQuality ? null : rec.ReadTranscript(retry: true);
            progress.Part = (transcribeFrom, there, there is null ? 0 : transcribeFrom!.Value);
        }
        var (pending, earlier, from) = progress.Part.Value;

        // 1) transcription: the text is saved and shown before diarization starts. With live
        //    transcription, only the tail after what it covered is left; after a failure, what
        //    the first attempt had not reached.
        if (progress.Saved is null)
        {
            core.SetJob(new JobState(dir, JobStages.Transcribing, 0, 0, null));
            var live = await AddLiveResultAsync(dir, from, bestQuality, engine, language, progress);
            TranscriptionResult t;
            List<TranscriptSegment> segmentsDone;
            bool keptLight;
            while (true)
            {
                (segmentsDone, var until) = progress.Transcribed;
                // of the text that is kept: a switch inside the Worker does this attempt's part again
                keptLight = progress.PartLight;
                var start = Math.Max(from, until);
                // detected, the tail goes on in the language the draft was confirmed in
                var spoken = progress.UsedDraft ? language ?? live : language;
                HostLog.Write(FormattableString.Invariant($"transcription: from {start:0} s, {engine} engine, model {whisperModel ?? "default"}, asked for on {device}"));
                // until the Worker says it went over to Whisper
                progress.InLight = engine == TranscriptionEngine.Light;
                progress.Redo = false;
                t = await Watched("transcription", device, c => api.TranscribeAsync(new TranscribeRequest(audio, start, spoken, device, whisperModel, engine), c), ct);
                if (!progress.Redo && !(progress.UsedDraft && t.Engine == TranscriptionEngine.Whisper)) break;
                HostLog.Write("the light engine gave way to Whisper: the draft is left out and the text is done again");
                progress.DropDraft();
                progress.LightUnavailable ??= t.LightFailed;
                engine = TranscriptionEngine.Whisper;
            }
            progress.InLight = false;
            progress.LightUnavailable ??= t.LightFailed;
            progress.Saved = SaveText(rec, earlier, from, LanguageOf(t, language, settings, core.FindLive(dir),
                    segmentsDone.Sum(s => s.End - s.Start) + (earlier?.Segments.Where(s => s.Start < from).Sum(s => s.End - s.Start) ?? 0)), t.DurationSeconds,
                segmentsDone.Concat(t.Segments));
            MarkEngine(rec, t.Engine == TranscriptionEngine.Light || keptLight, progress.Saved.Value.Kept);
            if (metadata?.DraftFrom is not null) RecordingStore.Update(rec, m => m.DraftFrom = null);
            // only now that the final text is on disk is the draft let go
            core.TakeLive(dir);
            core.NotifyRecordingChanged(dir);
        }
        var (transcript, firstNew) = progress.Saved.Value;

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
            var d = await Watched("speakers", device, c => api.DiarizeAsync(new DiarizeRequest(audio, device, settings.Diarization.MaxSpeakers, again ? 0 : from), c), ct);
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
            var part = await Watched("speakers by track", device, c => api.SimpleDiarizeAsync(new SimpleDiarizeRequest(
                rec.AudioPath("mic", retry: true), rec.AudioPath("system", retry: true), added.Select(s => new[] { s.Start, s.End }).ToList()), c), ct);
            labels = [.. before, .. part];
        }

        // "me": the speaker heard mostly on the microphone (without diarization, "You" is)
        try
        {
            var self = canDiarize && status.DiarizationReady
                ? await Watched("own voice", device, c => PickSelfAsync(api, rec, segments, labels, c), ct)
                : labels.Contains("You") ? "You" : null;
            SelfSpeaker.Write(rec, self);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // only the side the balloons are on: the UI asks again later
        }

        // 3) speakers onto the transcript as it is now: edits made meanwhile are kept
        if (SaveSpeakers(rec, transcript, labels, firstNew, settings.Diarization.VoiceProfiles ? voices : null, core.VoiceProfiles) is { } held)
            problem = new JobProblem(dir, JobErrors.Voices, held);
        // the request for the best quality is met only now: a Host that dies during the speakers
        // must not redo the text with the other engine
        // a draft of the whole recording is redone from its start, with nothing pending of a later part
        if (pending is not null || metadata?.TranscribeFrom is not null || bestQuality)
            RecordingStore.Update(rec, m =>
            {
                m.TranscribeFrom = null;
                if (bestQuality) m.BestQuality = false;
            });
        core.NotifyRecordingChanged(dir);
        if (progress.LightUnavailable is not { } why) return problem;
        HostLog.Write($"light engine not used: {why}");
        return problem ?? new JobProblem(dir, JobErrors.LightEngine, why);
    }

    /// Which engine wrote the text now saved; with any of it light, the whole is marked so.
    static void MarkEngine(RecordingFolder rec, bool light, int kept) => RecordingStore.Update(rec, m =>
        m.TranscribedWith = light || (kept > 0 && m.TranscribedWith == TranscriptionEngine.Light)
            ? TranscriptionEngine.Light : TranscriptionEngine.Whisper);

    /// The job left the queue without its text (cancelled, or failed for good): what was asked
    /// for it must not reach a later one. A held file only leaves the request there.
    static void DropBestQuality(string dir)
    {
        try
        {
            var rec = new RecordingFolder(dir);
            if (rec.LoadMetadata() is { BestQuality: true }) RecordingStore.Update(rec, m => m.BestQuality = false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"request for the best quality not dropped: {Path.GetFileName(dir)}: {e.Message}");
        }
    }

    /// The language to save with the text; the next meeting's draft starts in it. `others`: the
    /// seconds of text that `t` did not write: a language Whisper heard in less than that is a
    /// short end of the meeting, too little to name all of it. Where Whisper does not say what
    /// it heard, the draft does, though its text is not used.
    static string LanguageOf(TranscriptionResult t, string? chosen, AppSettings settings, LiveTranscription? live, double others)
    {
        var heard = chosen is null && t.Engine == TranscriptionEngine.Whisper && t.Segments.Sum(s => s.End - s.Start) < others ? null : t.Language;
        return heard ?? settings.Transcription.ModelLanguage()
            ?? (live is { Light: true } && live.LanguageHolds(chosen) ? live.Language : null) ?? "";
    }

    /// Saves the new text. For a continued part (`earlier` is what was there when it started)
    /// only what comes from `from` on is replaced: the rest is read again now, with the
    /// corrections made while the new part was transcribed. Returns how many segments were kept.
    internal static (Transcript Transcript, int Kept) SaveText(RecordingFolder rec, Transcript? earlier, double from,
        string language, double duration, IEnumerable<TranscriptSegment> fresh, Action? midway = null) => RecordingStore.Exclusive(() =>
    {
        var before = earlier is null ? null : rec.LoadTranscript() ?? earlier;
        midway?.Invoke(); // tests: an edit made between the read and the write
        var transcript = Transcript.Create(before?.Language is { Length: > 0 } known ? known : language, duration);
        var kept = before?.Segments.Where(s => s.Start < from).ToList() ?? [];
        foreach (var s in kept) transcript.Append(s);
        foreach (var s in fresh) transcript.Add(s.Start, s.End, s.Text);
        RecordingStore.SaveTranscript(rec, transcript);
        return (transcript, kept.Count);
    });

    /// Puts the speakers of the new segments on the transcript as it is on disk, and names the
    /// known voices. Returns what went wrong with the voices, or null.
    internal static string? SaveSpeakers(RecordingFolder rec, Transcript transcribed, IReadOnlyList<string> labels, int firstNew,
        IReadOnlyDictionary<string, double[]>? voices, VoiceProfileStore store, Action? midway = null) => RecordingStore.Exclusive(() =>
    {
        var current = rec.LoadTranscript() ?? transcribed;
        midway?.Invoke(); // tests: an edit made between the read and the write
        var segs = current.Segments;
        if (segs.Count == labels.Count)
            for (var i = firstNew; i < labels.Count; i++) segs[i].Speaker = labels[i];
        var note = voices is null ? null : ApplyVoices(rec, voices, store);
        RecordingStore.SaveTranscript(rec, current);
        return note;
    });

    /// Keeps the recording's voices and names the known ones. Returns what went wrong, or null:
    /// held voice profiles never cost the job its transcript.
    internal static string? ApplyVoices(RecordingFolder rec, IReadOnlyDictionary<string, double[]> voices, VoiceProfileStore store,
        Action? midway = null)
    {
        Exception? failed = null;
        try
        {
            RecordingStore.Exclusive(() =>
            {
                // not read is not empty: saved over that, the names typed would be lost
                var (names, _) = RecordingVoices.ApplyToRecording(rec, voices, rec.LoadSpeakerNames(), store,
                    trainingFailed: e => failed = e);
                midway?.Invoke(); // tests: a name typed between the read and the write
                RecordingStore.WriteSpeakerNames(rec, names);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            failed = e;
        }
        if (failed is null) return null;
        HostLog.Write($"voice profiles not applied to {rec.Name}: {failed.Message}");
        return failed.Message;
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

    /// What live transcription covered, even when it gave up: a step cut short is never applied.
    /// Nothing when there was none, or when the final text is not to be built on it: the light
    /// engine's when Whisper writes the final one, or in a language nobody was sure of. Returns
    /// the draft's language when the text starts with it.
    /// With the best quality nothing of it is used: it covers only the part that was being
    /// recorded, and the whole meeting is done again.
    async Task<string?> AddLiveResultAsync(string dir, double from, bool bestQuality, TranscriptionEngine final, string? chosen, Progress progress)
    {
        if (core.FindLive(dir) is not { } live) return null;
        await live.Running;
        // one of an earlier part, or after a part that was never transcribed, leaves a gap
        if (bestQuality || Math.Abs(live.Offset - from) > 0.5) return null;
        if (live.Light)
        {
            if (!LiveDraft.Keeps(TranscriptionEngine.Light, final) || !live.LanguageHolds(chosen)) return null;
            progress.UsedDraft = true;
        }
        var (segments, doneUntil) = live.Result;
        progress.PartLight |= live.Light && segments.Count > 0;
        progress.Add(segments, from + doneUntil / 16000.0);
        return live.Light ? live.Language : null;
    }

    internal static Device DeviceFor(AppSettings settings) => settings.Transcription.Device switch
    {
        ComputeDevice.Cpu => Device.Cpu,
        ComputeDevice.Gpu => Device.Gpu,
        ComputeDevice.Nvidia => Device.Nvidia,
        _ => Device.Auto,
    };

    /// Runs a Worker call under the watchdog: cancelled, and the Worker killed, once its silence
    /// means that it hung.
    async Task<T> Watched<T>(string what, Device device, Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        using var hung = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var seen = new WorkerWatch(what, device == Device.Cpu ? "CPU" : null, Awake);
        string? where = null;
        watch = seen;
        using var timer = new Timer(HostLog.Guarded("watchdog", () =>
        {
            if (where is not null) return;
            if (seen.Quiet() is { } quiet) HostLog.Write($"{quiet} ({worker.Usage() ?? "no Worker process"})");
            if (!seen.Hung) return;
            where = FormattableString.Invariant($"{seen.Limit.TotalMinutes:0} minutes ({seen.Where})");
            hung.Cancel();
            worker.Kill();
        }), null, WatchPeriod, WatchPeriod);
        try
        {
            var result = await call(hung.Token);
            if (seen.Finished() is { } finished) HostLog.Write(finished);
            return result;
        }
        catch (Exception) when (hung.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"The Worker made no progress for {where} and was restarted.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested && WorkerLostException.Is(e))
        {
            throw new WorkerLostException(e);
        }
        finally
        {
            watch = null;
        }
    }

    void OnProgress(object? sender, WorkerProgress p)
    {
        if (watch?.Hear(p) is { } line) HostLog.Write(line);
        if (p is { Stage: WorkerStage.Load, Detail: "whisper" } && done is { } going)
        {
            going.InLight = false;
            if (going.UsedDraft) going.DropDraft();
        }
        if (p is { Stage: WorkerStage.Transcribe, Segments: { } batch }) done?.Add(batch, p.Until);
        var job = core.State.CurrentJob;
        if (job is null) return;
        // the live draft's model comes down the same Worker, beside whatever the job is doing
        if (p.Stage == WorkerStage.Download && job.Stage != JobStages.Downloading) return;
        var stage = p.Stage switch
        {
            WorkerStage.Download => JobStages.Downloading,
            WorkerStage.Transcribe => JobStages.Transcribing,
            WorkerStage.Diarize => JobStages.Speakers,
            WorkerStage.DeviceFallback => JobStages.GpuFallback,
            _ => job.Stage,
        };
        // loading a model is not a count of anything
        var (count, total) = p.Stage == WorkerStage.Load ? (0, 0) : (p.Done, p.Total);
        core.SetJob(job with { Stage = stage, Done = count, Total = total, Device = p.Detail is "NVIDIA" or "GPU" or "CPU" ? p.Detail : job.Device });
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
