using Witnix.Contracts;
using Witnix.Core.IO;
using Witnix.Core.Recordings;
using Witnix.Core.Search;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host;

/// The recorded meetings: search, speaker names, transcript edits, notes, title, tags and who
/// "me" is, with the voice profiles the names train.
/// Lock: notesGate protects notes.md and the notes added that the app has not read; no other lock
/// is taken under it. Speaker names are saved under RecordingStore's lock, and under that one the
/// voice profile store's.
sealed class RecordingLibrary(Func<AppSettings> settings, Func<WorkerSupervisor?> worker, VoiceProfileStore voiceProfiles,
    Func<HostState> state, Func<bool> recording, Action<string> changed)
{
    AppSettings Settings => settings();
    WorkerSupervisor? Worker => worker();

    /// "Me" of a recording: saved by its job; worked out here for recordings processed before
    /// (or by the Python app), with the Worker comparing the microphone and system tracks.
    public async Task<string?> GetSelfSpeakerAsync(string dir, CancellationToken ct)
    {
        var rec = new RecordingFolder(dir);
        var (computed, speaker) = SelfSpeaker.Read(rec, retry: true);
        if (computed) return speaker;
        // "me" is told apart by comparing the two sides; nothing is saved, as they may come back
        if (rec.AudioPath("mic", retry: true) is null || rec.AudioPath("system", retry: true) is null) return null;
        if (Worker is null || rec.ReadTranscript(retry: true) is not { } transcript) return null;
        if (string.Equals(state().CurrentJob?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase)) return null; // its job will save it
        var segs = transcript.Segments;
        if (segs.Count == 0 || segs.All(s => s.Speaker.Length == 0)) return null;
        using var lease = await Worker.AcquireAsync(ct);
        var self = await JobRunner.PickSelfAsync(lease.Api, rec, segs.Select(s => (s.Start, s.End)).ToList(), segs.Select(s => s.Speaker).ToList(), ct);
        SelfSpeaker.Write(rec, self);
        return self;
    }

    IEnumerable<string> TranscribedRecordings() =>
        Directory.Exists(Settings.Output.Directory)
            ? Directory.GetDirectories(Settings.Output.Directory, RecordingFolder.Prefix + "*")
                .Where(d => File.Exists(Path.Combine(d, RecordingFolder.TranscriptFile)))
            : [];

    /// Semantic search embeds only segments not in a recording's cache yet (new or edited
    /// text), and writes the cache back: the Host is the only writer of recording folders.
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, bool semantic, CancellationToken ct)
    {
        // newest first and a few per recording: the app groups them by meeting
        if (!semantic || Worker is null)
            return await Task.Run(() => TranscriptSearch.Text(TranscribedRecordings().OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase),
                query, max: 3000, perRecording: 3, ct), ct);
        using var lease = await Worker.AcquireAsync(ct);
        var api = lease.Api;
        var q = await api.EmbedAsync([query], ct);
        return await RankAsync(TranscribedRecordings().ToList(), q.ModelId, q.Vectors[0], async texts => (await api.EmbedAsync(texts, ct)).Vectors, ct);
    }

    /// Recordings read ahead for a search; one at a time while recording, to leave it the disk.
    const int SearchReaders = 4;

    /// The best segments for a query vector, one recording at a time: only the best so far are
    /// held, never the library's texts and vectors together.
    internal async Task<List<SearchHit>> RankAsync(IReadOnlyList<string> dirs, string modelId, float[] query,
        Func<List<string>, Task<IReadOnlyList<float[]>>> embed, CancellationToken ct)
    {
        var best = new List<SearchHit>();
        for (var next = 0; next < dirs.Count;)
        {
            ct.ThrowIfCancellationRequested();
            // asked each time: a recording may start in the middle of the search
            var readers = !recording() ? Math.Clamp(Environment.ProcessorCount, 1, SearchReaders) : 1;
            var batch = dirs.Skip(next).Take(readers).ToArray();
            next += batch.Length;
            var reading = batch.Select(dir => Task.Run(() => ReadForSearch(dir, modelId), ct)).ToArray();
            // taken in the order listed, which is the order that settles ties
            foreach (var read in await Task.WhenAll(reading))
            {
                if (read is not var (rec, segs, hashes, cache)) continue;
                var missing = hashes.Select((h, i) => (h, i)).Where(x => !cache.ContainsKey(x.h)).ToList();
                if (missing.Count > 0)
                {
                    var vectors = await embed(missing.Select(m => segs[m.i].Text).ToList());
                    for (var k = 0; k < missing.Count; k++) cache[missing[k].h] = vectors[k];
                }
                // keep only the current segments' vectors: edits drop the old ones
                var current = hashes.Distinct().ToDictionary(h => h, h => cache[h], StringComparer.Ordinal);
                if (missing.Count > 0 || current.Count != cache.Count) EmbeddingCache.Save(rec, modelId, current);
                best = TranscriptSearch.Best(best, TranscriptSearch.Semantic(
                    segs.Select((s, i) => (rec.Directory, i, s.Start, s.Text, current[hashes[i]])), query));
            }
        }
        return best;
    }

    /// What a search reads of a recording; null when its transcript cannot be read. Not read is
    /// not empty: an empty one would throw the recording's cache away.
    static (RecordingFolder Rec, IReadOnlyList<Transcript.Segment> Segments, List<string> Hashes, Dictionary<string, float[]> Cache)? ReadForSearch(string dir, string modelId)
    {
        var rec = new RecordingFolder(dir);
        try
        {
            if (rec.ReadTranscript(retry: true)?.Segments is not { } segs) return null;
            return (rec, segs, segs.Select(s => EmbeddingCache.Hash(s.Text)).ToList(), EmbeddingCache.Load(rec, modelId));
        }
        // JSON that is not a transcript, as in the text search
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or InvalidCastException)
        {
            return null;
        }
    }

    /// Set by tests, to edit between the transcript's read and its write below.
    internal Action? SavingNames { get; set; }

    public void SaveSpeakerNames(string dir, IReadOnlyDictionary<string, string> names)
    {
        var rec = new RecordingFolder(dir);
        // together with the profiles they train: a job naming speakers does not come in between
        RecordingStore.Exclusive(() =>
        {
            RecordingStore.WriteSpeakerNames(rec, names);
            if (rec.ReadTranscript(retry: true) is { } t)
            {
                SavingNames?.Invoke();
                RecordingStore.SaveTranscript(rec, t);
            }
            // only names the user typed train voice profiles (untouched auto-fills never do)
            try
            {
                if (Settings.Diarization.VoiceProfiles) RecordingVoices.TrainFromNames(rec, names, voiceProfiles);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the names are saved; the profiles learn them the next time one is saved here
                HostLog.Write($"voice profiles not updated from {rec.Name}: {e.Message}");
            }
        });
        changed(dir);
    }

    public void EditSegment(string dir, int index, string text) => EditSegments(dir, [new SegmentEdit(index, text)]);

    /// All of them or none, saved once: an index out of range changes nothing.
    public void EditSegments(string dir, IReadOnlyList<SegmentEdit> edits)
    {
        var rec = new RecordingFolder(dir);
        var draft = rec.ReadMetadata(retry: true)?.DraftFrom;
        RecordingStore.EditTranscript(rec, t =>
        {
            var segments = t.Segments;
            if (edits.Any(e => e.Index < 0 || e.Index >= segments.Count)) throw new ArgumentOutOfRangeException(nameof(edits));
            if (edits.Any(e => segments[e.Index].Start >= draft)) throw new InvalidOperationException("A draft cannot be edited: the final text replaces it.");
            foreach (var (index, text) in edits)
            {
                var s = segments[index];
                if (s.OriginalText is null && s.Text != text) s.OriginalText = s.Text;
                s.Text = text;
            }
        });
        changed(dir);
    }

    readonly Lock notesGate = new();
    readonly AddedNotes addedNotes = new(AddedNotes.DefaultWindow);

    /// The notes as the app saves them. A block an agent added that the app had not read yet
    /// when it saved (not in `loaded`) is kept; one it had read is the user's to edit or remove.
    public void SaveNotes(string dir, string notes, string? loaded = null)
    {
        lock (notesGate)
        {
            notes = addedNotes.Keep(dir, notes, loaded, DateTime.UtcNow);
            AtomicFile.WriteAllText(new RecordingFolder(dir).PathOf(RecordingFolder.NotesFile), notes);
        }
        changed(dir);
    }

    /// An agent's notes, after the ones there (MeetingNotes); the app reloads them.
    public void AddNotes(string dir, string? title, string author, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("There is no text to add.");
        if (text.Length > MeetingNotes.MaxText) throw new ArgumentException($"The text is too long: at most {MeetingNotes.MaxText:N0} characters.");
        var folder = new RecordingFolder(dir);
        if (folder.LoadMetadata() is null) throw new InvalidOperationException("Not a recording: " + dir);
        lock (notesGate)
        {
            var path = folder.PathOf(RecordingFolder.NotesFile);
            var notes = File.Exists(path) ? File.ReadAllText(path) : "";
            var block = MeetingNotes.Block(title, author, DateTime.Now, text);
            AtomicFile.WriteAllText(path, MeetingNotes.Append(notes, block));
            addedNotes.Added(dir, block, DateTime.UtcNow);
        }
        HostLog.Write($"notes added by {author}: {folder.Name}");
        changed(dir);
    }

    public IReadOnlyList<VoiceProfileInfo> ListVoiceProfiles() =>
        voiceProfiles.Summary().Select(p => new VoiceProfileInfo(p.Name, p.Recordings)).ToList();

    public void DeleteVoiceProfile(string name) => voiceProfiles.DeleteProfile(name);

    public void Rename(string dir, string name)
    {
        var rec = new RecordingFolder(dir);
        _ = RecordingStore.Update(rec, m => m.Name = name.Trim().Length == 0 ? null : name.Trim())
            ?? throw new FileNotFoundException("The recording has no metadata.");
        changed(dir);
    }

    public void SetTags(string dir, IReadOnlyList<string> tags)
    {
        var rec = new RecordingFolder(dir);
        _ = RecordingStore.Update(rec, m => m.Tags = RecordingMetadata.CleanTags(tags))
            ?? throw new FileNotFoundException("The recording has no metadata.");
        changed(dir);
    }
}
