using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Ai;

namespace Witnix.App.ViewModels;

public sealed record PromptOption(string Name, IAsyncRelayCommand RunCommand);

/// The prompt of the recording shown: running it, how it goes and why it failed.
public sealed partial class RecordingPromptViewModel(IHostApi host, string directory, Func<IReadOnlyList<AiPrompt>> prompts) : ObservableObject
{
    [ObservableProperty] public partial bool Running { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }

    /// What the button offers, read when its list opens.
    [ObservableProperty] public partial IReadOnlyList<PromptOption> Options { get; set; } = [];

    public void Refresh() => Options = [.. prompts().Select(p => new PromptOption(p.Name, new AsyncRelayCommand(() => AskAsync(() => host.RunPromptAsync(directory, p)))))];

    public void Apply(PromptRun? run)
    {
        Running = run is { Error: null };
        Status = Running ? Tr.Format("ai.running", run!.PromptName) : null;
        Error = run?.Error is { } error ? PromptTexts.Error(error, run.Detail) : null;
    }

    [RelayCommand]
    Task CancelAsync() => AskAsync(() => host.CancelPromptAsync(directory));

    async Task AskAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error = e.Message;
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
