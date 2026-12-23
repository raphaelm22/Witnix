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
    Task<PromptResult> ISettingsStore.TestPromptAsync(AiPrompt prompt, string toolId, CancellationToken ct) => host.TestPromptAsync(prompt, toolId, ct);

    IReadOnlyList<AiPrompt> RunnablePrompts() => AiPrompts.Runnable(PromptTexts.Of(settings.Ai));

    RecordingPromptViewModel NewPromptView(string directory)
    {
        var view = new RecordingPromptViewModel(host, directory, RunnablePrompts);
        view.Apply(RunOf(directory));
        return view;
    }

    PromptRun? RunOf(string directory) =>
        lastState?.PromptRuns?.FirstOrDefault(r => string.Equals(r.RecordingDirectory, directory, StringComparison.OrdinalIgnoreCase));

    void ApplyPrompts(HostState s)
    {
        if (Selected is { Prompt: { } view } open) view.Apply(RunOf(open.Folder.Directory));
        var next = s.PromptAsks is [var first, ..] ? first : null;
        if (next == PromptAsk?.Directory) return;
        PromptAsk = next is null ? null : new PromptAskViewModel(host, next, MeetingTitleOf(next), RunnablePrompts(), settings.Ai.DefaultPrompt);
    }

    string MeetingTitleOf(string directory) => Find(directory)?.Title ?? Path.GetFileName(directory)[RecordingFolder.Prefix.Length..];
}
