using System.Globalization;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// Settings > Transcription: the quality choice, what is recommended on this computer and the
/// settings folded under "Avançado".
public sealed class SettingsQualityTests
{
    const string Gpu = "NVIDIA GeForce RTX 5070";

    static Gpus Nvidia(string? name) => new(name, null);

    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, CancellationToken.None);

    static (SettingsViewModel Vm, FakeSettingsStore Store) Make(TranscriptionEngine engine = TranscriptionEngine.Auto, string? language = "pt",
        string? gpu = Gpu, string model = WhisperModels.DefaultId, ComputeDevice device = ComputeDevice.Auto, bool quality = true)
    {
        Tr.Instance.Use("pt-BR");
        var store = new FakeSettingsStore
        {
            Current = new AppSettings { Transcription = { Engine = engine, Language = language, Model = model, Device = device } },
            Gpu = Task.FromResult(Nvidia(gpu)),
        };
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, store: store) { HasQuality = quality };
        return (vm, store);
    }

    static async Task<SettingsViewModel> OpenedAsync(SettingsViewModel vm)
    {
        await vm.OpenedAsync("transcription");
        return vm;
    }

    [Fact]
    public Task The_page_waits_for_no_answer_to_open_and_says_nothing_until_it_comes() => Ui(async () =>
    {
        var (vm, store) = Make(TranscriptionEngine.Light);
        var answer = new TaskCompletionSource<Gpus>();
        store.Gpu = answer.Task;
        var asking = vm.OpenedAsync("transcription");

        Assert.False(asking.IsCompleted);
        Assert.False(vm.ShowRecommended);
        Assert.False(vm.HasWarning);
        Assert.Null(vm.AutomaticText);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        answer.SetResult(Nvidia(Gpu));
        await asking;

        Assert.True(vm.ShowRecommended);
        Assert.Equal($"Neste computador: melhor qualidade, na {Gpu}.", vm.AutomaticText);
        Assert.Equal($"Este computador tem uma GPU ({Gpu}). A melhor qualidade roda nela e erra menos.", vm.WarningText);
        Assert.Contains(nameof(vm.WarningText), changed);
        Assert.Contains(nameof(vm.ShowRecommended), changed);
    });

    [Fact]
    public Task A_question_that_fails_shows_no_tag_and_no_warning() => Ui(async () =>
    {
        var (vm, store) = Make(TranscriptionEngine.Whisper);
        store.Gpu = Task.FromException<Gpus>(new InvalidOperationException("No Worker."));
        await vm.OpenedAsync("transcription");

        Assert.False(vm.ShowRecommended);
        Assert.False(vm.HasWarning);
        Assert.Null(vm.AutomaticText);
        Assert.True(vm.CanChooseModel);
    });

    [Fact]
    public Task With_a_GPU_the_light_choice_is_warned_and_one_click_goes_back_to_automatic() => Ui(async () =>
    {
        var (vm, store) = Make(TranscriptionEngine.Light);
        await OpenedAsync(vm);
        Assert.True(vm.IsLight && vm.HasWarning);

        vm.UseRecommendedCommand.Execute(null);

        Assert.True(vm.IsAutomatic);
        Assert.False(vm.HasWarning);
        await vm.FlushAsync();
        Assert.Equal(TranscriptionEngine.Auto, store.Current.Transcription.Engine);
    });

    [Fact]
    public Task Without_a_GPU_automatic_is_light_and_the_best_quality_is_warned() => Ui(async () =>
    {
        var (vm, _) = Make(gpu: null);
        await OpenedAsync(vm);
        Assert.Equal("Neste computador: leve, porque não há GPU que o Witnix use.", vm.AutomaticText);
        Assert.False(vm.HasWarning);

        vm.IsBestQuality = true;
        Assert.Equal("Sem GPU, o texto pode levar de 6 a 18 minutos por hora de reunião.", vm.WarningText);
        vm.WhisperModel = vm.WhisperModelChoices.Single(m => m.Value == "small");
        Assert.Equal("O modo Leve é mais rápido e erra menos que este modelo.", vm.WarningText);
    });

    [Theory]
    [InlineData(TranscriptionEngine.Auto)]
    [InlineData(TranscriptionEngine.Whisper)]
    public Task With_a_GPU_a_small_model_is_warned_and_the_recommended_one_is_a_click_away(TranscriptionEngine engine) => Ui(async () =>
    {
        var (vm, store) = Make(engine, model: "small");
        await OpenedAsync(vm);
        Assert.Equal("O modelo Small erra mais em português. O recomendado é o Large v3 turbo.", vm.WarningText);
        Assert.True(vm.ShowRecommended);

        vm.UseRecommendedCommand.Execute(null);

        Assert.True(vm.IsAutomatic);
        Assert.False(vm.HasWarning);
        await vm.FlushAsync();
        Assert.Equal((TranscriptionEngine.Auto, WhisperModels.DefaultId),
            (store.Current.Transcription.Engine, store.Current.Transcription.Model));
    });

    [Fact]
    public Task The_warning_is_gone_even_when_Automatic_would_raise_one_about_the_model() => Ui(async () =>
    {
        var (vm, _) = Make(TranscriptionEngine.Light, model: "small");
        await OpenedAsync(vm);

        vm.UseRecommendedCommand.Execute(null);

        Assert.False(vm.HasWarning);
        Assert.Equal(WhisperModels.DefaultId, vm.WhisperModel.Value);
    });

    [Fact]
    public Task Where_Automatic_does_not_run_Whisper_the_model_is_left_as_it_is() => Ui(async () =>
    {
        var (vm, _) = Make(TranscriptionEngine.Light, gpu: null, model: "small");
        await OpenedAsync(vm);
        vm.IsBestQuality = true;
        vm.Language = vm.Languages.Single(l => l.Value == "en"); // a warning, not about the model

        vm.UseRecommendedCommand.Execute(null);

        Assert.False(vm.HasWarning);
        Assert.Equal("small", vm.WhisperModel.Value);
    });

    [Fact]
    public Task The_device_and_the_language_are_weighed_at_once() => Ui(async () =>
    {
        var (vm, _) = Make();
        await OpenedAsync(vm);
        Assert.True(vm.CanChooseModel);

        vm.Device = vm.Devices.Single(d => d.Value == ComputeDevice.Cpu);
        Assert.Equal("Neste computador: leve, porque não há GPU que o Witnix use.", vm.AutomaticText);
        Assert.False(vm.CanChooseModel);

        vm.IsBestQuality = true;
        Assert.True(vm.CanChooseModel);
        vm.WhisperModel = vm.WhisperModelChoices.Single(m => m.Value == "base");
        Assert.True(vm.HasWarning);
        var small = vm.WarningText;
        vm.Language = vm.Languages.Single(l => l.Value == "en");
        Assert.NotEqual(small, vm.WarningText); // no GPU is still said
    });

    [Fact]
    public Task With_the_Intel_GPU_chosen_it_is_the_one_named_and_without_one_there_is_none() => Ui(async () =>
    {
        var (vm, store) = Make(device: ComputeDevice.Gpu);
        store.Gpu = Task.FromResult(new Gpus(Gpu, "Intel Arc"));
        await OpenedAsync(vm);
        Assert.Equal("Neste computador: melhor qualidade, na Intel Arc.", vm.AutomaticText);
        vm.Device = vm.Devices.Single(d => d.Value == ComputeDevice.Auto);
        Assert.Equal($"Neste computador: melhor qualidade, na {Gpu}.", vm.AutomaticText);
        Assert.Equal(1, store.GpuAsked);

        var (other, _) = Make(device: ComputeDevice.Gpu);
        await OpenedAsync(other);
        Assert.Equal("Neste computador: leve, porque não há GPU que o Witnix use.", other.AutomaticText);
    });

    [Theory]
    [InlineData("pt", 32)]
    [InlineData("fr", 32)]
    [InlineData(null, 68)]
    public Task The_light_text_says_the_download_of_the_language(string? language, int megabytes) => Ui(async () =>
    {
        var (vm, _) = Make(language: language);
        await OpenedAsync(vm);
        Assert.Contains($"um download de {megabytes} MB.", vm.LightText);

        vm.Language = vm.Languages.Single(l => l.Value == (language is null ? "it" : null));
        Assert.Contains(language is null ? "32 MB" : "68 MB", vm.LightText);
    });

    [Theory]
    [InlineData(Gpu)]
    [InlineData(null)]
    public Task Settings_from_the_version_before_keep_engine_and_model(string? gpu) => Ui(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("witnix-old-").FullName;
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, """{"transcription": {"model": "small"}}""");
        var store = new FakeSettingsStore { Current = AppSettings.Load(path), Gpu = Task.FromResult(Nvidia(gpu)) };
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: true, store: store) { HasQuality = true };

        await OpenedAsync(vm);
        var saved = vm.Result().Transcription;

        Assert.True(vm.IsBestQuality);
        Assert.Equal((TranscriptionEngine.Whisper, "small"), (saved.Engine, saved.Model));
        Directory.Delete(dir, recursive: true);
    });

    static SettingsWindow Open(SettingsViewModel vm)
    {
        var window = new SettingsWindow(vm);
        window.Show();
        vm.Category = vm.Categories.Single(c => c.Key == "transcription");
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    static bool Shows(Window window, string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;

    [Fact]
    public Task The_quality_group_comes_first_and_model_and_device_are_folded() => Ui(() =>
    {
        var (vm, _) = Make(TranscriptionEngine.Light);
        var window = Open(vm);

        var page = window.GetVisualDescendants().OfType<StackPanel>().Single(p => Equals(p.Tag, "transcription"));
        Assert.Equal("QualityGroup", page.Children.OfType<StackPanel>().First().Name);
        Assert.True(Shows(window, "QualityWarningBox") && Shows(window, "RecommendedTag"));
        Assert.False(Shows(window, "ModelSetting") || Shows(window, "DeviceSetting"));

        window.FindControl<Button>("AdvancedButton")!.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "ModelSetting") && Shows(window, "DeviceSetting"));
        Assert.False(window.FindControl<ComboBox>("ModelBox")!.IsEffectivelyEnabled);
        Assert.True(Shows(window, "ModelUnused"));

        window.FindControl<Button>("RecommendedButton")!.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindControl<RadioButton>("AutomaticRadio")!.IsChecked);
        Assert.False(Shows(window, "QualityWarningBox"));
        Assert.True(window.FindControl<ComboBox>("ModelBox")!.IsEffectivelyEnabled);
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_screen_reader_hears_what_each_choice_says_and_whether_the_rest_is_open() => Ui(async () =>
    {
        var (vm, _) = Make();
        var window = Open(vm);
        await vm.OpenedAsync("transcription");
        Dispatcher.UIThread.RunJobs();
        string? Help(string name) => AutomationProperties.GetHelpText(window.FindControl<Control>(name)!);

        Assert.Equal($"Recomendado. Neste computador: melhor qualidade, na {Gpu}.", Help("AutomaticRadio"));
        Assert.Equal(Tr.Get("settings.quality.whisper.about"), Help("BestRadio"));
        Assert.Equal(vm.LightText, Help("LightRadio"));

        var fold = ControlAutomationPeer.CreatePeerForElement(window.FindControl<Button>("AdvancedButton")!).GetProvider<IExpandCollapseProvider>()!;
        Assert.Equal(ExpandCollapseState.Collapsed, fold.ExpandCollapseState);
        fold.Expand();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ExpandCollapseState.Expanded, fold.ExpandCollapseState);
        Assert.True(Shows(window, "ModelSetting"));
        fold.Collapse();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ExpandCollapseState.Collapsed, fold.ExpandCollapseState);
        window.Close();
    });

    [Fact]
    public Task A_search_finds_the_group_and_unfolds_what_it_finds() => Ui(() =>
    {
        var (vm, _) = Make();
        var window = Open(vm);

        vm.Search = "tinyasr";
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "LightRadio"));
        Assert.False(Shows(window, "ModelSetting"));

        vm.Search = "modelo do whisper";
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "ModelSetting"));
        Assert.True(Shows(window, "AdvancedButton"));

        vm.Search = "nvidia";
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "DeviceSetting"));

        vm.Search = "avançado";
        Dispatcher.UIThread.RunJobs();
        Assert.True(Shows(window, "ModelSetting") && Shows(window, "DeviceSetting"));

        vm.Search = "";
        Dispatcher.UIThread.RunJobs();
        Assert.False(Shows(window, "ModelSetting"));
        window.Close();
        return Task.CompletedTask;
    });

    [Fact]
    public Task Where_there_is_no_light_engine_the_page_is_as_it_was() => Ui(async () =>
    {
        var (vm, store) = Make(quality: false);
        var window = Open(vm);

        Assert.False(Shows(window, "LightRadio") || Shows(window, "AdvancedButton"));
        Assert.True(Shows(window, "ModelSetting") && Shows(window, "DeviceSetting"));
        Assert.True(vm.CanChooseModel);
        Assert.Equal(0, store.GpuAsked);
        window.Close();
        await Task.CompletedTask;
    });
}
