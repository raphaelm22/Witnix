using Witnix.Audio;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host.Tests;

/// A whole job through HostCore, JobRunner and the real Worker, on a copy of a real meeting,
/// with voice profiles on (a copy of the user's profiles). Local only:
///   WITNIX_REAL_MEETING  a recording folder (its audio is copied, never written)
///   WITNIX_POC           the PoC folder, for the speaker embedder (not published yet)
public class JobEndToEndTests
{
    [Fact]
    public async Task A_queued_recording_ends_with_speakers_and_known_voices_named()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var poc = Environment.GetEnvironmentVariable("WITNIX_POC");
        var profiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".talktrack", "voice_profiles.json");
        if (meeting is null || poc is null || !File.Exists(profiles)) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_POC, and have voice profiles");
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("tt-e2e-").FullName;
        using var exit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var paths = new AppPaths(home);
            Directory.CreateDirectory(paths.Models);
            File.Copy(poc + "/models/wespeaker-chunk-embedder.onnx", Path.Combine(paths.Models, "wespeaker-chunk-embedder.onnx"));
            Directory.CreateDirectory(Path.Combine(paths.Models, "segmentation-3.0"));
            File.Copy(poc + "/models/sherpa-onnx-pyannote-segmentation-3-0/model.onnx", Path.Combine(paths.Models, "segmentation-3.0", "model.onnx"));
            File.Copy(profiles, paths.VoiceProfiles);

            var recordings = Path.Combine(home, "recordings");
            var dir = Directory.CreateDirectory(Path.Combine(recordings, Path.GetFileName(meeting))).FullName;
            foreach (var f in new[] { "combined_audio.wav", "mic_audio.wav", "system_audio.wav" })
                if (File.Exists(Path.Combine(meeting, f))) File.Copy(Path.Combine(meeting, f), Path.Combine(dir, f));

            var core = new HostCore(paths, new MemorySecrets(), exit);
            var settings = new AppSettings { Output = { Directory = recordings } };
            settings.Transcription.Language = "pt";
            settings.Diarization.VoiceProfiles = true;
            core.SaveSettings(settings);

            await using var worker = new WorkerSupervisor(Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker")), "--home", home);
            var runner = new JobRunner(core, worker);
            core.Runner = runner;
            var stages = new List<string>();
            core.StateChanged += (_, s) => { if (s.CurrentJob is { } j) lock (stages) stages.Add(j.Stage); };
            var running = runner.RunAsync(exit.Token);

            core.Enqueue(dir);
            while (core.Queue.Snapshot().Count > 0) await Task.Delay(1000, ct);
            Assert.Null(core.State.LastError);

            var rec = new RecordingFolder(dir);
            var t = rec.ReadTranscript()!;
            Assert.True(t.Segments.Count > 100);
            Assert.Equal(5, t.Segments.Select(s => s.Speaker).Where(s => s.StartsWith("SPEAKER_")).Distinct().Count());
            var matches = RecordingVoices.LoadMatches(rec);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{t.Segments.Count} segments; voices matched: {matches.Count} ({string.Join(", ", matches.Values.Select(m => m.Score.ToString("F3")))}); stages: {string.Join(" > ", stages.Distinct())}");
            Assert.True(matches.Count >= 3, "known voices should be recognised");
            Assert.All(matches.Values, m => Assert.True(m.Score >= VoiceMatching.MatchThreshold));
            Assert.True(File.Exists(rec.PathOf(RecordingVoices.EmbeddingsFile)));
            Assert.Equal(matches.Count, rec.ReadSpeakerNames().Count);
            Assert.All(t.Segments.Where(s => matches.ContainsKey(s.Speaker)), s => Assert.Equal(matches[s.Speaker].Name, s.SpeakerName));

            exit.Cancel();
            await running;
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(home, recursive: true);
        }
    }

    /// The same real meeting, as if it had been paused halfway and continued: the second half
    /// is transcribed and diarized alone, and its speakers must be the first half's.
    [Fact]
    public async Task A_meeting_continued_after_a_break_keeps_its_speakers_across_the_parts()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var poc = Environment.GetEnvironmentVariable("WITNIX_POC");
        if (meeting is null || poc is null) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_POC");
        var ct = TestContext.Current.CancellationToken;
        var home = Directory.CreateTempSubdirectory("tt-e2e-").FullName;
        using var exit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var paths = new AppPaths(home);
            Directory.CreateDirectory(paths.Models);
            File.Copy(poc + "/models/wespeaker-chunk-embedder.onnx", Path.Combine(paths.Models, "wespeaker-chunk-embedder.onnx"));
            Directory.CreateDirectory(Path.Combine(paths.Models, "segmentation-3.0"));
            File.Copy(poc + "/models/sherpa-onnx-pyannote-segmentation-3-0/model.onnx", Path.Combine(paths.Models, "segmentation-3.0", "model.onnx"));

            // first half as the recording, second half as a part recorded after a break
            var recordings = Path.Combine(home, "recordings");
            var rec = new RecordingFolder(Directory.CreateDirectory(Path.Combine(recordings, Path.GetFileName(meeting))).FullName);
            var total = WavJoiner.Frames(Path.Combine(meeting, RecordingCapture.CombinedFile));
            var half = total / 2;
            var part = Directory.CreateDirectory(rec.PathOf("part_2")).FullName;
            var partFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (track, f) in new[] { ("mic", RecordingCapture.MicFile), ("system", RecordingCapture.SystemFile), ("combined", RecordingCapture.CombinedFile) })
            {
                var source = Path.Combine(meeting, f);
                if (!File.Exists(source)) continue;
                WavJoiner.Join([(source, half)], rec.PathOf(f));
                files[track] = rec.PathOf(f);
                var (rest, _, _) = AudioFile.ReadWavFrom(source, half);
                await using (var w = new ChunkWriter(Path.Combine(part, f), AudioFile.SpeechRate)) w.Put(rest);
                partFiles[track] = Path.Combine(part, f);
            }
            var started = new DateTime(2026, 10, 16, 15, 13, 40);
            var meta = RecordingMetadata.Start(rec, started);
            meta.Stop(started.AddSeconds(half / 16000.0), half / 16000.0, files);
            rec.WriteMetadata(meta);

            var core = new HostCore(paths, new MemorySecrets(), exit);
            var settings = new AppSettings { Output = { Directory = recordings } };
            settings.Transcription.Language = "pt";
            settings.Diarization.VoiceProfiles = true; // the recording keeps its voices: no profiles to match
            core.SaveSettings(settings);
            await using var worker = new WorkerSupervisor(Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker")), "--home", home);
            var runner = new JobRunner(core, worker);
            core.Runner = runner;
            var running = runner.RunAsync(exit.Token);

            core.Enqueue(rec.Directory);
            while (core.Queue.Snapshot().Count > 0) await Task.Delay(1000, ct);
            Assert.Null(core.State.LastError);
            var first = rec.ReadTranscript()!.Segments.Select(s => s.Speaker).ToList();

            meta = rec.ReadMetadata()!;
            meta.BeginPart(started.AddMinutes(30), half / 16000.0);
            rec.WriteMetadata(meta);
            RecordingSession.FinishPart(rec, part, partFiles, started.AddMinutes(30).AddSeconds((total - half) / 16000.0));
            Assert.Equal(total, WavJoiner.Frames(rec.PathOf(RecordingCapture.CombinedFile)));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            core.Enqueue(rec.Directory);
            while (core.Queue.Snapshot().Count > 0) await Task.Delay(1000, ct);
            Assert.Null(core.State.LastError);

            var t = rec.ReadTranscript()!;
            var segs = t.Segments;
            Assert.Equal(first, segs.Take(first.Count).Select(s => s.Speaker)); // the first part as it was
            var second = segs.Skip(first.Count).ToList();
            Assert.True(second.Count > 50);
            Assert.All(second, s => Assert.True(s.Start >= half / 16000.0 - 1));
            Assert.Null(rec.ReadMetadata()!.TranscribeFrom);
            // checked against the whole meeting diarized at once (the transcript beside its audio)
            var truth = new RecordingFolder(meeting).ReadTranscript()!.Segments;
            string TrueSpeaker(Transcript.Segment s) => truth.MaxBy(o => Math.Min(s.End, o.End) - Math.Max(s.Start, o.Start))!.Speaker;
            double Seconds(IEnumerable<Transcript.Segment> ss) => ss.Sum(s => s.End - s.Start);
            var spokeBefore = truth.Where(s => s.Start < half / 16000.0).GroupBy(s => s.Speaker).Where(g => Seconds(g) >= 30).Select(g => g.Key).ToHashSet();
            var heardBefore = truth.Where(s => s.Start < half / 16000.0).Select(s => s.Speaker).ToHashSet();
            var labelsBefore = first.ToHashSet();
            var returning = second.Where(s => spokeBefore.Contains(TrueSpeaker(s))).ToList();
            var newcomers = second.Where(s => !heardBefore.Contains(TrueSpeaker(s))).ToList();
            var recognised = Seconds(returning.Where(s => labelsBefore.Contains(s.Speaker))) / Seconds(returning);
            var mistaken = Seconds(newcomers.Where(s => labelsBefore.Contains(s.Speaker))) / Seconds(newcomers);
            var speakers = segs.Select(s => s.Speaker).Where(s => s.StartsWith("SPEAKER_")).Distinct().Count();
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"part 1: {first.Count} segments, {labelsBefore.Count} speakers; part 2: {second.Count} segments in {sw.Elapsed.TotalSeconds:0} s; "
                + $"people back from part 1: {recognised:P0} of their speech recognised; people new in part 2: {mistaken:P0} taken for someone of part 1; {speakers} speakers in all");
            Assert.True(recognised >= 0.8, "who spoke in the first part should keep their label");
            Assert.True(mistaken <= 0.2, "someone new should not take the label of someone else");

            exit.Cancel();
            await running;
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(home, recursive: true);
        }
    }
}
