using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Ai;

namespace Witnix.App.ViewModels;

public sealed record PromptOption(string Name, IAsyncRelayCommand RunCommand);

/// The prompt of a recording: running it, how it goes, that it ended and why it failed. It answers
/// the click at once, before the Host does.
public sealed partial class RecordingPromptViewModel(IHostApi host, string directory, Func<IReadOnlyList<AiPrompt>> prompts, Func<DateTime>? utcNow = null) : ObservableObject
{
    readonly Func<DateTime> utcNow = utcNow ?? (() => DateTime.UtcNow);

    /// The run as the Host last told it; null while the Host has not answered the click.
    PromptRun? known;
    /// Asked for here and not told of by the Host yet: a state sent before the click ends nothing.
    bool asked;
    /// Stopped here: a run that leaves the list then did not end well.
    bool cancelled;
    string name = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Showing))]
    public partial bool Running { get; set; }

    /// Running, but another meeting's prompt goes first.
    [ObservableProperty] public partial bool Waiting { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial string? Hint { get; set; }

    /// How long it has been running, "0:42"; empty until its turn comes.
    [ObservableProperty] public partial string Elapsed { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Failed), nameof(Showing))]
    public partial string? Error { get; set; }

    /// "“Minutes” did not run", over the Error.
    [ObservableProperty] public partial string? ErrorTitle { get; set; }

    /// "“Minutes” is ready": its result is in the notes, until dismissed.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Done), nameof(Showing))]
    public partial string? DoneTitle { get; set; }

    public bool Failed => !string.IsNullOrEmpty(Error);
    public bool Done => DoneTitle is not null;
    public bool Showing => Running || Failed || Done;

    /// What the button offers, read when its list opens.
    [ObservableProperty] public partial IReadOnlyList<PromptOption> Options { get; set; } = [];

    public void Refresh() => Options = [.. prompts().Select(p => new PromptOption(p.Name, new AsyncRelayCommand(() => RunAsync(p))))];

    /// The Host's word on this recording: its run, or null for none.
    public void Apply(PromptRun? run)
    {
        if (run is null && asked) return;
        var before = known;
        known = run;
        if (run is null)
        {
            if (before is { Error: null, StartedUtc: not null } && !cancelled) DoneTitle = Tr.Format("ai.done", before.PromptName);
            // the Host lists a failed run until it is dismissed; what failed here is not in its list
            if (before is { Error: not null }) Error = null;
            Running = Waiting = cancelled = false;
            Tick();
            return;
        }
        asked = false;
        name = run.PromptName;
        if (run.Error is { } error)
        {
            Running = Waiting = false;
            Fail(PromptTexts.Error(error, run.Detail));
        }
        else Show(waiting: run.StartedUtc is null);
        Tick();
    }

    /// Called every second while it is on screen.
    public void Tick()
    {
        if (!Running || known?.StartedUtc is not { } started)
        {
            Elapsed = "";
            return;
        }
        var e = utcNow() - started;
        Elapsed = (e < TimeSpan.Zero ? TimeSpan.Zero : e).ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    void Show(bool waiting)
    {
        Error = DoneTitle = null;
        Waiting = waiting;
        Status = Tr.Format(waiting ? "ai.waiting" : "ai.running", name);
        Hint = Tr.Get(waiting ? "ai.waiting.hint" : "ai.running.hint");
        Running = true;
    }

    void Fail(string error)
    {
        DoneTitle = null;
        ErrorTitle = Tr.Format("ai.failed", name);
        Error = error;
    }

    async Task RunAsync(AiPrompt prompt)
    {
        if (Running) return;
        name = prompt.Name;
        known = null;
        asked = true;
        cancelled = false;
        Show(waiting: false);
        Tick();
        try
        {
            await host.RunPromptAsync(directory, prompt);
        }
        catch (Exception e) // of any kind: it is not running, whatever the reason
        {
            asked = Running = false;
            Fail(PromptTexts.Error(PromptErrors.Failed, e.Message));
        }
    }

    /// The prompt that failed once more, as it is written now.
    [RelayCommand]
    async Task RetryAsync()
    {
        if (prompts().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase)) is { } prompt) await RunAsync(prompt);
        else await DismissAsync(); // deleted or renamed since
    }

    [RelayCommand]
    async Task CancelAsync()
    {
        cancelled = true;
        asked = false;
        await TellHostAsync();
    }

    /// The notice is closed: the Host forgets a failed run too.
    [RelayCommand]
    async Task DismissAsync()
    {
        DoneTitle = null;
        var listed = known is { Error: not null };
        Error = null;
        if (listed) await TellHostAsync();
    }

    async Task TellHostAsync()
    {
        try
        {
            await host.CancelPromptAsync(directory);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            cancelled = false;
            Fail(e.Message);
        }
    }
}

public sealed partial class PromptChoice(AiPrompt prompt) : ObservableObject
{
    public AiPrompt Prompt { get; } = prompt;
    public string Name => Prompt.Name;
    [ObservableProperty] public partial bool IsChosen { get; set; }
}

/// "Run a prompt?" at the end of a meeting, until answered or closed.
public sealed partial class PromptAskViewModel : ObservableObject
{
    readonly IHostApi host;

    public PromptAskViewModel(IHostApi host, string directory, string meeting, IReadOnlyList<AiPrompt> prompts, string defaultId)
    {
        this.host = host;
        Directory = directory;
        Message = Tr.Format("ai.ask.message", meeting);
        Choices = [.. prompts.Select(p => new PromptChoice(p))];
        var id = AiPrompts.Default(prompts, defaultId)?.Id;
        foreach (var c in Choices) c.IsChosen = c.Prompt.Id == id;
    }

    public string Directory { get; }
    public string Message { get; }
    public IReadOnlyList<PromptChoice> Choices { get; }

    /// Answered: closing the window says nothing more.
    public bool Answered { get; set; }

    /// Why running it was not accepted: the question stays.
    [ObservableProperty] public partial string? Error { get; set; }

    [RelayCommand]
    async Task RunAsync()
    {
        if (Choices.FirstOrDefault(c => c.IsChosen) is not { } chosen) return;
        try
        {
            await host.RunPromptAsync(Directory, chosen.Prompt);
            Answered = true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = PromptTexts.Error(PromptErrors.Failed, e.Message);
        }
    }

    [RelayCommand]
    async Task NotNowAsync()
    {
        if (Answered) return;
        Answered = true;
        await host.DismissPromptAskAsync(Directory);
    }
}
