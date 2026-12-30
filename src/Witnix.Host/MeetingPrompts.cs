using System.ComponentModel;
using System.Globalization;
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The prompts run on a meeting by the user's AI tool: one at a time, apart from the
/// transcription queue, and never taken up again after the Host exits.
/// Lock: promptsGate protects the runs, the asks and the tasks. Taken under it: the state's lock
/// (publishing, so StateChanged can be raised under it). promptTurn gives a run its turn and is
/// never waited for under promptsGate.
sealed class MeetingPrompts(AppPaths paths, Func<AppSettings> settings, CancellationTokenSource exit,
    Action<Func<HostState, HostState>> update, Action<string, string?, string, string> addNotes)
{
    AppSettings Settings => settings();

    /// Tests point it at a fake tool.
    internal Func<IReadOnlyList<string>> AiSearchDirectories = AiTools.CurrentSearchDirectories;
    internal TimeSpan PromptTimeout = TimeSpan.FromMinutes(10);

    sealed class PromptWork(PromptRun run, CancellationTokenSource stop)
    {
        public PromptRun Run { get; set; } = run;
        public CancellationTokenSource Stop { get; } = stop;
        /// It has read the transcript: text that arrives now is not in it.
        public bool Read { get; set; }
        /// Nobody clicked for it: it only goes ahead while the setting is still "Always".
        public bool Automatic { get; set; }
    }

    /// Text, or the Error (PromptErrors) with what the tool said.
    sealed record PromptResult(string? Text, string? Error = null, string? Detail = null);

    readonly Lock promptsGate = new();
    readonly SemaphoreSlim promptTurn = new(1, 1);
    readonly List<PromptWork> prompts = [];
    readonly List<string> promptAsks = [];
    readonly List<Task> promptTasks = [];

    IReadOnlyList<InstalledAiTool> InstalledAiTools() => AiTools.Installed(AiSearchDirectories());

    public IReadOnlyList<AiToolInfo> ListAiTools() => InstalledAiTools().Select(t => new AiToolInfo(t.Tool.Id, t.Tool.Name)).ToList();

    /// A meeting's transcript and speakers are ready: runs, asks or does nothing, as set.
    public void MeetingTranscribed(string dir)
    {
        var ai = Settings.Ai;
        if (ai.When == AiWhen.Never) return;
        if (AiPrompts.Default(ai.Prompts ?? [], ai.DefaultPrompt) is not { } prompt) return;
        var rec = new RecordingFolder(dir);
        // the prompts are for the final text: not while any of it is a draft
        if (rec.ReadMetadata(retry: true)?.DraftFrom is not null) return;
        if (rec.ReadTranscript(retry: true)?.Segments is not { Count: > 0 }) return;
        if (ai.When == AiWhen.Always)
        {
            RunPrompt(dir, prompt, automatic: true);
            return;
        }
        lock (promptsGate)
            if (!promptAsks.Contains(dir, StringComparer.OrdinalIgnoreCase)) promptAsks.Add(dir);
        PublishPrompts();
    }

    public void RunPrompt(string dir, AiPrompt prompt) => RunPrompt(dir, prompt, automatic: false);

    /// An automatic run comes because the meeting's text just changed, so a run that already
    /// read it does not count.
    void RunPrompt(string dir, AiPrompt prompt, bool automatic)
    {
        lock (promptsGate)
        {
            promptAsks.RemoveAll(d => SameDir(d, dir));
            var same = prompts.FirstOrDefault(p => SameDir(p.Run.RecordingDirectory, dir) && p.Run.Error is null && !(automatic && p.Read));
            // a click on a run that waits makes it the user's
            if (same is not null) same.Automatic &= automatic;
            else
            {
                prompts.RemoveAll(p => SameDir(p.Run.RecordingDirectory, dir) && p.Run.Error is not null);
                var work = new PromptWork(new PromptRun(dir, prompt.Name), CancellationTokenSource.CreateLinkedTokenSource(exit.Token)) { Automatic = automatic };
                prompts.Add(work);
                var tool = Settings.Ai.Tool;
                // waits for its turn from this thread on, so runs keep the order they were asked in
                promptTasks.RemoveAll(t => t.IsCompleted);
                promptTasks.Add(RunPromptAsync(work, prompt, tool, promptTurn.WaitAsync(work.Stop.Token)));
            }
        }
        PublishPrompts();
    }

    public void CancelPrompt(string dir)
    {
        lock (promptsGate)
        {
            foreach (var work in prompts.Where(p => SameDir(p.Run.RecordingDirectory, dir)).ToList())
            {
                // a failed one has ended, and its source is disposed
                if (work.Run.Error is null) work.Stop.Cancel();
                prompts.Remove(work);
            }
        }
        PublishPrompts();
    }

    public void DismissPromptAsk(string dir)
    {
        lock (promptsGate) promptAsks.RemoveAll(d => SameDir(d, dir));
        PublishPrompts();
    }

    /// Until every run asked for has ended (or was stopped).
    public Task PromptsDone()
    {
        lock (promptsGate) return Task.WhenAll(promptTasks);
    }

    async Task RunPromptAsync(PromptWork work, AiPrompt prompt, string toolId, Task turn)
    {
        var dir = work.Run.RecordingDirectory;
        var mine = false;
        PromptResult? failed = null;
        try
        {
            await turn;
            mine = true;
            bool dropped;
            lock (promptsGate)
            {
                dropped = work.Automatic && Settings.Ai.When != AiWhen.Always;
                work.Read = true;
                if (!dropped) work.Run = work.Run with { StartedUtc = DateTime.UtcNow };
            }
            // before the transcript is read: whoever asked for it sees it start
            if (!dropped) PublishPrompts();
            var (result, tool) = dropped ? default : await ExecutePromptAsync(dir, prompt, toolId, work.Stop.Token);
            work.Stop.Token.ThrowIfCancellationRequested();
            if (!dropped && result!.Text is null) failed = result;
            else if (!dropped)
            {
                var notice = (Settings.Ui.Language ?? CultureInfo.CurrentUICulture.Name).StartsWith("pt", StringComparison.OrdinalIgnoreCase)
                    ? "[O resultado foi cortado: passou do limite das notas.]"
                    : "[The result was cut: it went past the notes' limit.]";
                addNotes(dir, prompt.Name, tool!, AiPrompts.Fit(result!.Text!, notice, MeetingNotes.MaxText));
                HostLog.Write($"prompt done: {Path.GetFileName(dir)}");
            }
        }
        catch (OperationCanceledException) when (work.Stop.IsCancellationRequested)
        {
            // cancelled, or the Host is exiting
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            failed = new(null, PromptErrors.Failed, e.Message);
        }
        finally
        {
            if (mine) promptTurn.Release();
        }
        lock (promptsGate)
        {
            // a deleted recording has nowhere to show an error
            if (failed is null || !Directory.Exists(dir)) prompts.Remove(work);
            else
            {
                // the code only: the detail is what the tool said, which can quote the meeting
                HostLog.Write($"prompt failed on {Path.GetFileName(dir)}: {failed.Error}");
                work.Run = work.Run with { Error = failed.Error, Detail = failed.Detail };
            }
        }
        work.Stop.Dispose();
        PublishPrompts();
    }

    async Task<(PromptResult Result, string? Tool)> ExecutePromptAsync(string dir, AiPrompt prompt, string toolId, CancellationToken ct)
    {
        var installed = InstalledAiTools();
        if ((toolId.Length == 0 ? installed.FirstOrDefault() : installed.FirstOrDefault(t => t.Tool.Id == toolId)) is not { } tool)
            return (new(null, PromptErrors.NoTool), null);
        var rec = new RecordingFolder(dir);
        if (rec.ReadFinalTranscript(retry: true) is not { Segments.Count: > 0 } transcript) return (new(null, PromptErrors.NoTranscript), null);
        var notesFile = rec.PathOf(RecordingFolder.NotesFile);
        var input = AiPrompts.Input(prompt.Text, transcript.ToText(rec.ReadSpeakerNames(retry: true)),
            File.Exists(notesFile) ? await File.ReadAllTextAsync(notesFile, ct) : "");
        // a folder of its own, empty: nothing of a project is picked up from where it runs
        var work = Directory.CreateDirectory(Path.Combine(paths.OwnDir, "ai")).FullName;
        try
        {
            var (code, output, error) = await AiProcess.RunAsync(tool.Path, tool.Tool.Arguments, input, work, PromptTimeout, ct);
            if (code != 0)
            {
                var said = (string.IsNullOrWhiteSpace(error) ? output : error).Trim();
                return (new(null, PromptErrors.Failed, said.Length > 300 ? said[^300..] : said), null);
            }
            return AiPrompts.Output(output) is { Length: > 0 } text ? (new(text), tool.Tool.Name) : (new(null, PromptErrors.Empty), null);
        }
        catch (TimeoutException)
        {
            return (new(null, PromptErrors.Timeout), null);
        }
        catch (Win32Exception e)
        {
            return (new(null, PromptErrors.Failed, e.Message), null);
        }
    }

    void PublishPrompts()
    {
        lock (promptsGate)
        {
            var runs = prompts.Select(p => p.Run).ToList();
            var asks = promptAsks.ToList();
            update(s => s with { PromptRuns = runs, PromptAsks = asks });
        }
    }

    static bool SameDir(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// Whether a job now is a meeting's end: the first transcript, a continued part, or a job
    /// that was cut short before the speakers. Transcribing a meeting again is not.
    /// A draft is no text. A transcript that is there but cannot be read is not a new meeting.
    internal static bool BringsNewText(RecordingFolder rec) =>
        !File.Exists(rec.PathOf(RecordingFolder.TranscriptFile))
        || rec.LoadMetadata() is { TranscribeFrom: not null } or { DraftFrom: not null }
        || rec.ReadTranscript(retry: true)?.Segments.Any(s => s.Speaker.Length == 0) == true;
}
