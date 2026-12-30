using Avalonia.Controls;
using Avalonia.Threading;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// Settings > Transcription > During the meeting: who writes while it is recorded, in every
/// combination with the final text's quality.
public sealed class SettingsLiveTests
{
    const string Gpu = "NVIDIA GeForce RTX 5070";
    const string Redone = "Quase não usa o computador. Depois de parar, é descartado e refeito com melhor qualidade.";
    const string Ready = "Quase não usa o computador. O texto fica pronto segundos depois de parar.";
    const string Unknown = "Quase não usa o computador.";
    const string Whisper = "Usa a GPU a reunião toda. O texto fica pronto segundos depois de parar, mas erra um pouco mais que o refeito.";
    const string WhisperOnCpu = "Usa bastante o processador a reunião toda. O texto fica pronto segundos depois de parar, mas erra um pouco mais que o refeito.";
    const string WhisperSomewhere = "Usa o Whisper a reunião toda. O texto fica pronto segundos depois de parar, mas erra um pouco mais que o refeito.";

    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, TestContext.Current.CancellationToken);

    static (SettingsViewModel Vm, FakeSettingsStore Store) Make(TranscriptionEngine engine = TranscriptionEngine.Auto, LiveEngine live = LiveEngine.Light,
        string? gpu = Gpu, string? language = "pt", bool quality = true)
    {
        Tr.Instance.Use("pt-BR");
        var store = new FakeSettingsStore
        {
            Current = new AppSettings { Transcription = { Engine = engine, LiveEngine = live, Language = language } },
            Gpu = Task.FromResult(new Gpus(gpu, null)),
        };
        return (new SettingsViewModel(store.Current.Clone(), hasToken: true, store: store) { HasQuality = quality }, store);
    }

    [Theory]
    [InlineData(TranscriptionEngine.Auto, true, LiveEngine.Light, true, true, Redone, false)]
    [InlineData(TranscriptionEngine.Auto, true, LiveEngine.Whisper, false, true, Redone, true)]
    [InlineData(TranscriptionEngine.Auto, false, LiveEngine.Light, true, false, Ready, false)]
    [InlineData(TranscriptionEngine.Auto, false, LiveEngine.Whisper, true, false, Ready, false)]
    [InlineData(TranscriptionEngine.Whisper, true, LiveEngine.Whisper, false, true, Redone, true)]
    // Quality already warns about Whisper without a GPU: one notice at a time
    [InlineData(TranscriptionEngine.Whisper, false, LiveEngine.Whisper, false, true, Redone, false)]
    // and about the light mode with a GPU
    [InlineData(TranscriptionEngine.Light, true, LiveEngine.Whisper, true, false, Ready, false)]
    [InlineData(TranscriptionEngine.Light, false, LiveEngine.Light, true, false, Ready, false)]
    public Task The_options_follow_the_final_text(TranscriptionEngine engine, bool hasGpu, LiveEngine live, bool draftChecked,
        bool whisperOffered, string draftText, bool suggests) => Ui(async () =>
    {
        var (vm, _) = Make(engine, live, hasGpu ? Gpu : null);
        await vm.OpenedAsync("transcription");

        Assert.Equal(draftChecked, vm.IsLiveDraft);
        Assert.Equal(!draftChecked, vm.IsLiveWhisper);
        Assert.Equal(whisperOffered, vm.CanLiveWhisper);
        Assert.Equal(draftText, vm.LiveDraftText);
        Assert.Equal(!whisperOffered ? "Disponível com Melhor qualidade" : hasGpu ? Whisper : WhisperOnCpu, vm.LiveWhisperText);
        Assert.Equal(suggests, vm.SuggestsDraft);
    });

    [Fact]
    public Task Nothing_that_depends_on_the_GPU_is_said_before_it_is_known() => Ui(async () =>
    {
        var (vm, store) = Make(live: LiveEngine.Whisper);
        var answer = new TaskCompletionSource<Gpus>();
        store.Gpu = answer.Task;
        var asking = vm.OpenedAsync("transcription");

        Assert.Equal((Unknown, WhisperSomewhere), (vm.LiveDraftText, vm.LiveWhisperText));
        Assert.True(vm.CanLiveWhisper);
        Assert.False(vm.SuggestsDraft);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        answer.SetResult(new Gpus(Gpu, null));
        await asking;

        Assert.Equal(Redone, vm.LiveDraftText);
        Assert.Equal(Whisper, vm.LiveWhisperText);
        Assert.True(vm.SuggestsDraft);
        Assert.Contains(nameof(vm.LiveWhisperText), changed);
        Assert.Contains(nameof(vm.LiveDraftText), changed);
        Assert.Contains(nameof(vm.SuggestsDraft), changed);
    });

    [Fact]
    public Task Quality_device_and_language_are_weighed_at_once() => Ui(async () =>
    {
        var (vm, store) = Make(live: LiveEngine.Whisper);
        await vm.OpenedAsync("transcription");

        vm.Device = vm.Devices.Single(d => d.Value == ComputeDevice.Cpu);
        Assert.False(vm.CanLiveWhisper);
        Assert.True(vm.IsLiveDraft);
        Assert.Equal(Ready, vm.LiveDraftText);

        vm.IsBestQuality = true;
        Assert.True(vm.CanLiveWhisper && vm.IsLiveWhisper);
        Assert.False(vm.SuggestsDraft); // Quality warns about the CPU

        vm.Device = vm.Devices.Single(d => d.Value == ComputeDevice.Auto);
        Assert.True(vm.SuggestsDraft);
        vm.WhisperModel = vm.WhisperModelChoices.Single(m => m.Value == "small");
        Assert.False(vm.SuggestsDraft);

        // the choice made is kept while the final text does not allow it
        vm.IsAutomatic = true;
        vm.Device = vm.Devices.Single(d => d.Value == ComputeDevice.Cpu);
        vm.IsLiveWhisper = false;
        await vm.FlushAsync();
        Assert.Equal(LiveEngine.Whisper, store.Current.Transcription.LiveEngine);
    });

    [Fact]
    public Task The_recommended_one_is_a_click_away_and_saved() => Ui(async () =>
    {
        var (vm, store) = Make(live: LiveEngine.Whisper);
        await vm.OpenedAsync("transcription");

        vm.UseDraftCommand.Execute(null);

        Assert.True(vm.IsLiveDraft);
        Assert.False(vm.SuggestsDraft);
        await vm.FlushAsync();
        Assert.Equal(LiveEngine.Light, store.Current.Transcription.LiveEngine);
    });

    [Fact]
    public Task The_group_is_under_Quality_found_by_the_search_and_not_shown_on_macOS() => Ui(async () =>
    {
        var (vm, _) = Make();
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == "transcription");
        await vm.OpenedAsync("transcription");
        var line = window.FindControl<Border>("LiveLine")!;
        Assert.True(line.IsEffectivelyVisible);
        foreach (var query in new[] { "rascunho", "ao vivo", "durante" })
        {
            vm.Search = query;
            Assert.True(line.IsVisible, query);
        }
        window.Close();

        var (mac, _) = Make(quality: false);
        var other = new SettingsWindow(mac);
        other.Show();
        mac.Category = mac.Categories.Single(c => c.Key == "transcription");
        Dispatcher.UIThread.RunJobs();
        Assert.False(other.FindControl<Border>("LiveLine")!.IsVisible);
        other.Close();
    });
}
