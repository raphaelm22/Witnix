using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Witnix.App.Localization;
using Witnix.Contracts;
using Witnix.Core.Ai;

namespace Witnix.App.ViewModels;

/// The prompts the app has until the user's own are saved, and how a prompt's failure reads.
static class PromptTexts
{
    public static List<AiPrompt> Of(AiSettings ai) => ai.Prompts ?? BuiltIn();

    static List<AiPrompt> BuiltIn() =>
        [.. new[] { "minutes", "actions", "briefing" }.Select(id => new AiPrompt { Id = id, Name = Tr.Get($"ai.prompt.{id}.name"), Text = Tr.Get($"ai.prompt.{id}.text") })];

    public static string Error(string error, string? detail) => Tr.Format("ai.error." + error, detail ?? "");
}

/// One of the user's prompts being edited. A name that is empty or taken is shown, not kept.
public sealed partial class PromptRow : ObservableObject
{
    readonly AiSettingsViewModel owner;
    string name;

    public PromptRow(AiSettingsViewModel owner, AiPrompt prompt)
    {
        this.owner = owner;
        Prompt = prompt;
        name = prompt.Name;
    }

    public AiPrompt Prompt { get; }

    /// What the name box shows.
    public string Name
    {
        get => name;
        set
        {
            if (!SetProperty(ref name, value ?? "")) return;
            var problem = owner.CheckName(Prompt, name);
            NameError = problem switch
            {
                PromptNameProblem.Empty => Tr.Get("ai.name.empty"),
                PromptNameProblem.Duplicate => Tr.Get("ai.name.duplicate"),
                _ => null,
            };
            if (problem != PromptNameProblem.None) return;
            Prompt.Name = name.Trim();
            OnPropertyChanged(nameof(Label));
            owner.Edited();
        }
    }

    public string Text
    {
        get => Prompt.Text;
        set
        {
            if (Prompt.Text == (value ?? "")) return;
            Prompt.Text = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasText));
            owner.Edited();
        }
    }

    public bool HasText => !string.IsNullOrWhiteSpace(Prompt.Text);

    /// The saved name, for the list.
    public string Label => Prompt.Name;

    [ObservableProperty] public partial string? NameError { get; set; }
    [ObservableProperty] public partial bool IsDefault { get; set; }
}

/// Settings, "AI": what runs after a meeting, with which tool, and the prompts.
public sealed partial class AiSettingsViewModel : ObservableObject
{
    readonly ISettingsStore? store;
    readonly Action changed;
    readonly string savedTool;
    bool keepPrompts;
    string defaultId;
    CancellationTokenSource? test;

    public AiSettingsViewModel(AiSettings ai, ISettingsStore? store, Action changed)
    {
        this.store = store;
        this.changed = changed;
        savedTool = ai.Tool;
        defaultId = ai.DefaultPrompt;
        keepPrompts = ai.Prompts is not null;
        Whens = [new(Tr.Get("ai.when.never"), AiWhen.Never), new(Tr.Get("ai.when.ask"), AiWhen.Ask), new(Tr.Get("ai.when.always"), AiWhen.Always)];
        When = Whens.First(w => w.Value == ai.When);
        foreach (var p in PromptTexts.Of(ai)) Prompts.Add(new PromptRow(this, new AiPrompt { Id = p.Id, Name = p.Name, Text = p.Text }));
        MarkDefault();
        Selected = Prompts.FirstOrDefault(p => p.IsDefault) ?? Prompts.FirstOrDefault();
    }

    public IReadOnlyList<Choice<AiWhen>> Whens { get; }
    [ObservableProperty] public partial Choice<AiWhen> When { get; set; }

    public ObservableCollection<Choice<string>> Tools { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SentTo))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    public partial Choice<string>? Tool { get; set; }

    /// Looked for, and none found: the fields are off and the reason shows.
    [ObservableProperty] public partial bool NoTool { get; set; }

    public bool HasTool => Tool is not null;
    public string? SentTo => Tool is { } t ? Tr.Format("ai.sent_to", t.Label) : null;

    public ObservableCollection<PromptRow> Prompts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(DeleteCommand), nameof(MakeDefaultCommand))]
    public partial PromptRow? Selected { get; set; }

    public bool HasSelected => Selected is not null;

    [ObservableProperty] public partial string? TestResult { get; set; }
    [ObservableProperty] public partial string? TestError { get; set; }
    [ObservableProperty] public partial bool Testing { get; set; }

    bool loaded;

    partial void OnWhenChanged(Choice<AiWhen> value)
    {
        if (loaded) changed();
    }

    partial void OnToolChanged(Choice<string>? value)
    {
        OnPropertyChanged(nameof(HasTool));
        if (loaded) changed();
    }

    /// The tools installed now: read when the page opens.
    public async Task LoadToolsAsync()
    {
        if (store is null) return;
        IReadOnlyList<AiToolInfo> found;
        try
        {
            found = await store.ListAiToolsAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Write("AI tools not listed: " + e.Message);
            found = [];
        }
        loaded = false;
        Tools.Clear();
        foreach (var t in found) Tools.Add(new(t.Name, t.Id));
        Tool = Tools.FirstOrDefault(t => t.Value == savedTool) ?? Tools.FirstOrDefault();
        NoTool = Tools.Count == 0;
        loaded = true;
    }

    internal PromptNameProblem CheckName(AiPrompt prompt, string name) => AiPrompts.CheckName(Prompts.Select(p => p.Prompt), prompt, name);

    internal void Edited()
    {
        keepPrompts = true;
        MarkDefault();
        TestCommand.NotifyCanExecuteChanged();
        MakeDefaultCommand.NotifyCanExecuteChanged();
        changed();
    }

    void MarkDefault()
    {
        var id = AiPrompts.Default(Prompts.Select(p => p.Prompt), defaultId)?.Id;
        foreach (var p in Prompts) p.IsDefault = p.Prompt.Id == id;
    }

    [RelayCommand]
    void New()
    {
        var name = Tr.Get("ai.new_name");
        for (var i = 2; Prompts.Any(p => string.Equals(p.Label, name, StringComparison.CurrentCultureIgnoreCase)); i++)
            name = $"{Tr.Get("ai.new_name")} {i}";
        var row = new PromptRow(this, new AiPrompt { Id = Guid.NewGuid().ToString("N"), Name = name });
        Prompts.Add(row);
        Selected = row;
        Edited();
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    void Delete()
    {
        if (Selected is not { } row) return;
        var at = Prompts.IndexOf(row);
        // the default goes: the first of the list takes its place
        if (row.IsDefault) defaultId = "";
        Prompts.Remove(row);
        Selected = Prompts.Count == 0 ? null : Prompts[Math.Min(at, Prompts.Count - 1)];
        Edited();
    }

    bool CanMakeDefault => Selected is { HasText: true };

    [RelayCommand(CanExecute = nameof(CanMakeDefault))]
    void MakeDefault()
    {
        if (Selected is not { HasText: true } row) return;
        defaultId = row.Prompt.Id;
        Edited();
    }

    bool CanTest => Selected is { HasText: true } && Tool is not null;

    /// The selected prompt on the last meeting: shown here, not written to its notes.
    [RelayCommand(CanExecute = nameof(CanTest))]
    async Task TestAsync()
    {
        if (store is null || Selected is not { } row || Tool is not { } tool) return;
        using var stop = test = new CancellationTokenSource();
        Testing = true;
        TestResult = TestError = null;
        try
        {
            var result = await store.TestPromptAsync(row.Prompt, tool.Value, stop.Token);
            if (result.Error is { } error) TestError = PromptTexts.Error(error, result.Detail);
            else TestResult = result.Text;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            TestError = PromptTexts.Error(PromptErrors.Failed, e.Message);
        }
        finally
        {
            Testing = false;
            test = null;
        }
    }

    [RelayCommand]
    public void CancelTest() => test?.Cancel();

    public void Apply(AiSettings ai)
    {
        ai.When = When.Value;
        if (Tool is { } t) ai.Tool = t.Value;
        // the built-in ones stay in the app's language until edited, or needed by the Host
        if (keepPrompts || ai.When != AiWhen.Never)
            ai.Prompts = [.. Prompts.Select(p => p.Prompt)];
        ai.DefaultPrompt = defaultId;
    }
}
