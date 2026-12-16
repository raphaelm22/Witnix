using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Witnix.Audio;
using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// Live transcription with the real Worker on a real meeting replayed as growing track files,
/// then the tail after Stop. Local only:
///   WITNIX_REAL_MEETING  a recording folder with mic_audio.wav and system_audio.wav
///   WITNIX_POC           the PoC folder (its normal transcript of the same meeting, out-ov/)
public class LiveEndToEndTests
{
    [Fact]
    public async Task Live_steps_then_the_tail_match_a_normal_transcription()
    {
        var meeting = Environment.GetEnvironmentVariable("WITNIX_REAL_MEETING");
        var poc = Environment.GetEnvironmentVariable("WITNIX_POC");
        if (meeting is null || poc is null) Assert.Skip("set WITNIX_REAL_MEETING and WITNIX_POC");
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("recording_").FullName;
        try
        {
            var mic = AudioFile.ReadWav(Path.Combine(meeting, "mic_audio.wav")).Samples;
            var sys = AudioFile.ReadWav(Path.Combine(meeting, "system_audio.wav")).Samples;
            var length = Math.Min(mic.Length, sys.Length);

            await using var worker = new WorkerSupervisor(Path.Combine(AppContext.BaseDirectory, Witnix.Contracts.Ipc.Executable("Witnix.Worker")));
            var api = await worker.EnsureRunningAsync(ct);
            var micPath = Path.Combine(dir, RecordingCapture.MicFile);
            var sysPath = Path.Combine(dir, RecordingCapture.SystemFile);
            var live = new List<TranscriptSegment>();
            long doneUntil = 0;
            float peak = 0;
            var step = 150 * 16000; // the recording grows 2.5 min between steps
            for (var written = step; ; written = Math.Min(length, written + step))
            {
                await WritePrefixAsync(micPath, mic, written);
                await WritePrefixAsync(sysPath, sys, written);
                var r = await api.LiveTranscribeAsync(new LiveRequest([micPath], sysPath, doneUntil, peak, "pt", Device.Auto), ct);
                live.AddRange(r.Segments);
                Assert.True(r.DoneUntil >= doneUntil);
                (doneUntil, peak) = (r.DoneUntil, r.Peak);
                if (written == length) break;
            }

            // Stop: the final mix, then only the tail is left
            var combined = Path.Combine(dir, RecordingCapture.CombinedFile);
            WavMixer.Mix([micPath, sysPath], combined, WavMixer.Normalize.Always);
            var sw = Stopwatch.StartNew();
            var tail = await api.TranscribeAsync(new TranscribeRequest(combined, doneUntil / 16000.0, "pt", Device.Auto), ct);
            var tailSeconds = sw.Elapsed.TotalSeconds;

            var reference = JsonNode.Parse(File.ReadAllText(Path.Combine(poc, "out-ov", Path.GetFileName(meeting) + ".net-ovgenai.json")))!;
            var refWords = Words(reference["segments"]!.AsArray().Select(s => s![2]!.GetValue<string>()));
            var all = live.Concat(tail.Segments).ToList();
            var wer = Wer(refWords, Words(all.Select(s => s.Text)));
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"live covered {doneUntil / 16000.0 / 60:F1} of {length / 16000.0 / 60:F1} min in {live.Count} segments; tail {tailSeconds:F1}s ({tail.Segments.Count} segments); WER vs normal {wer:P1}");
            Assert.True(doneUntil > length * 0.8, "live should cover most of the meeting");
            Assert.True(all.Zip(all.Skip(1)).All(p => p.Second.Start >= p.First.Start - 0.5), "segments in time order");
            // the Python app measured 0.886 agreement between live and normal transcripts
            Assert.True(wer < 0.15, $"WER {wer:P1}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    static async Task WritePrefixAsync(string path, float[] samples, int frames)
    {
        var tmp = path + ".next";
        await using (var w = new ChunkWriter(tmp, 16000)) w.Put(samples[..frames]);
        File.Move(tmp, path, overwrite: true);
    }

    static string[] Words(IEnumerable<string> texts) =>
        Regex.Matches(string.Join(" ", texts).ToLowerInvariant(), @"\w+").Select(m => m.Value).ToArray();

    static double Wer(string[] r, string[] h)
    {
        var prev = Enumerable.Range(0, h.Length + 1).ToArray();
        for (var i = 1; i <= r.Length; i++)
        {
            var cur = new int[h.Length + 1];
            cur[0] = i;
            for (var j = 1; j <= h.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
            prev = cur;
        }
        return prev[h.Length] / (double)r.Length;
    }
}
