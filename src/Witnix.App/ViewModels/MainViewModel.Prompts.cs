using CommunityToolkit.Mvvm.ComponentModel;
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Recordings;

namespace Witnix.App.ViewModels;

public sealed partial class MainViewModel
{
    /// The meeting whose prompt is being asked about, one at a time.
    [ObservableProperty] public partial PromptAskViewModel? PromptAsk { get; set; }

    Task<IReadOnlyList<AiToolInfo>> ISettingsStore.ListAiToolsAsync() => host.ListAiToolsAsync();

    IReadOnlyList<AiPrompt> RunnablePrompts() => AiPrompts.Runnable(PromptTexts.Of(settings.Ai));

    /// By recording, kept while the app runs: a prompt that ends while another meeting is open
    /// still says so when its own is opened again.
    readonly Dictionary<string, RecordingPromptViewModel> promptViews = new(StringComparer.OrdinalIgnoreCase);

    RecordingPromptViewModel PromptViewOf(string directory)
    {
        if (promptViews.TryGetValue(directory, out var view)) return view;
        view = promptViews[directory] = new RecordingPromptViewModel(host, directory, RunnablePrompts, () => UtcNow());
        view.Apply(RunOf(directory));
        return view;
    }

    PromptRun? RunOf(string directory) =>
        lastState?.PromptRuns?.FirstOrDefault(r => string.Equals(r.RecordingDirectory, directory, StringComparison.OrdinalIgnoreCase));

    void ApplyPrompts(HostState s)
    {
        foreach (var run in s.PromptRuns ?? []) PromptViewOf(run.RecordingDirectory);
        foreach (var (directory, view) in promptViews) view.Apply(RunOf(directory));
        var next = s.PromptAsks is [var first, ..] ? first : null;
        if (next == PromptAsk?.Directory) return;
        PromptAsk = next is null ? null : new PromptAskViewModel(host, next, MeetingTitleOf(next), RunnablePrompts(), settings.Ai.DefaultPrompt);
    }

    string MeetingTitleOf(string directory) => Find(directory)?.Title ?? Path.GetFileName(directory)[RecordingFolder.Prefix.Length..];
}
