using Avalonia.Threading;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Contracts;

namespace Witnix.App.Tests;

public sealed class SetupViewModelTests
{
    // Tr reads its texts through Avalonia's asset loader, so these run in the headless app
    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, CancellationToken.None);

    static async Task<(SetupViewModel Vm, FakeHost Host)> MakeAsync(bool hasToken = false)
    {
        var host = new FakeHost(Path.GetTempPath()) { HasToken = hasToken };
        var vm = new SetupViewModel(host, host.Settings, a => a());
        await vm.LoadAsync();
        return (vm, host);
    }

    [Fact]
    public Task Walking_through_saves_the_choices_and_marks_the_guide_done() => Ui(async () =>
    {
        var (vm, host) = await MakeAsync();
        var finished = false;
        vm.Finished += () => finished = true;

        await vm.NextCommand.ExecuteAsync(null); // welcome → audio
        Assert.True(vm.IsAudio);
        Assert.Equal("mic1", vm.Microphone?.Id);
        await vm.NextCommand.ExecuteAsync(null); // audio → transcription
        Assert.Equal("Microfone (Headset)", host.Settings.Audio.LastMic);
        vm.Language = vm.Languages.First(l => l.Value == "pt");
        vm.Diarization = false;
        await vm.NextCommand.ExecuteAsync(null); // → models
        Assert.Equal("pt", host.Settings.Transcription.Language);
        Assert.False(host.Settings.Diarization.Enabled);
        Assert.True(vm.IsModels);
        Assert.False(host.Settings.Ui.SetupDone);

        await vm.NextCommand.ExecuteAsync(null); // → done
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.True(host.Settings.Ui.SetupDone);
        Assert.True(finished);
    });

    [Fact]
    public Task Skipping_the_guide_marks_it_done_without_changing_settings() => Ui(async () =>
    {
        var (vm, host) = await MakeAsync();
        await vm.NextCommand.ExecuteAsync(null);
        vm.Microphone = null;
        await vm.FinishCommand.ExecuteAsync(null);
        Assert.True(host.Settings.Ui.SetupDone);
        Assert.Equal("", host.Settings.Audio.LastMic);
    });

    [Fact]
    public Task Models_count_only_what_can_be_fetched() => Ui(async () =>
    {
        // no token, no PLDA: the speaker models are not offered, only Whisper is missing
        var (vm, _) = await MakeAsync(hasToken: false);
        await vm.SkipStepCommand.ExecuteAsync(null);
        await vm.SkipStepCommand.ExecuteAsync(null);
        await vm.SkipStepCommand.ExecuteAsync(null);
        Assert.True(vm.IsModels);
        Assert.Equal(Tr.Format("setup.models.size", 1.5.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " GB"), vm.ModelsText);

        // with a token they are
        var (withToken, _) = await MakeAsync(hasToken: true);
        for (var i = 0; i < 3; i++) await withToken.SkipStepCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Format("setup.models.size", 1.53.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " GB"), withToken.ModelsText);
    });

    [Fact]
    public Task Downloading_reports_progress_and_ends_ready() => Ui(async () =>
    {
        var (vm, host) = await MakeAsync();
        for (var i = 0; i < 3; i++) await vm.SkipStepCommand.ExecuteAsync(null);
        var progress = new List<double>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SetupViewModel.Progress)) progress.Add(vm.Progress); };
        await vm.DownloadCommand.ExecuteAsync(null);
        Assert.Contains("download", host.Calls);
        Assert.Contains(50, progress);
        Assert.True(vm.ModelsReady);
        Assert.Equal(Tr.Get("setup.models.ready"), vm.ModelsText);
        Assert.False(vm.Downloading);
    });

    [Fact]
    public Task The_audio_test_says_what_failed() => Ui(async () =>
    {
        var (vm, host) = await MakeAsync();
        host.AudioResult = new AudioTest(0, "Core Audio error 0x80070057", 0, null);
        await vm.TestCommand.ExecuteAsync(null);
        Assert.Contains("test mic1 out1", host.Calls);
        Assert.True(vm.MicFailed);
        Assert.Equal(Tr.Format("setup.audio.mic_failed", "Core Audio error 0x80070057"), vm.MicResult);
        Assert.False(vm.SystemFailed);
        Assert.Equal(Tr.Get("setup.audio.system_quiet"), vm.SystemResult);
    });

    [Fact]
    public Task A_refusal_by_Windows_points_at_security_software() => Ui(async () =>
    {
        var (vm, host) = await MakeAsync();
        host.AudioResult = new AudioTest(0, "mic: 0x80070057", 0, "out: 0x80070057", MicRefused: true, SystemRefused: true);
        await vm.TestCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Format("setup.audio.mic_refused", "mic: 0x80070057"), vm.MicResult);
        Assert.Equal(Tr.Format("setup.audio.system_refused", "out: 0x80070057"), vm.SystemResult);
        Assert.NotEqual("setup.audio.mic_refused", Tr.Get("setup.audio.mic_refused"));
    });

    [Fact]
    public Task The_window_shows_each_step() => Ui(async () =>
    {
        var (vm, _) = await MakeAsync();
        var window = new SetupWindow(vm);
        window.Show();
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await vm.SkipStepCommand.ExecuteAsync(null);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsDone);
        window.Close();
        Dispatcher.UIThread.RunJobs();
    });
}
