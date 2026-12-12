using Witnix.App.ViewModels;

namespace Witnix.App.Tests;

/// The Host could not read or write a held file: the app says so, and stays up.
public sealed class HeldFileTests
{
    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, TestContext.Current.CancellationToken);

    static IOException Held => new("held by another program");

    [Fact]
    public Task A_profile_that_cannot_be_deleted_says_so_and_stays() => Ui(async () =>
    {
        var store = new FakeSettingsStore { DeleteFails = Held };
        var vm = new SettingsViewModel(store.Current, hasToken: false, store: store);
        await vm.OpenedAsync("voices");
        var row = vm.Profiles.First();
        var shown = row.RecordingsText;

        await row.DeleteCommand.ExecuteAsync(null);

        Assert.Same(row, vm.Profiles.First());
        Assert.NotEqual(shown, row.RecordingsText);
    });

    [Fact]
    public Task Settings_that_cannot_be_saved_show_an_error() => Ui(async () =>
    {
        var host = new FakeHost(Path.GetTempPath()) { SaveFails = Held };
        var vm = new MainViewModel(host, a => a(), new FakePlayer());

        await vm.SaveSidebarWidthAsync(400);
        Assert.Contains("held by another program", vm.Error);

        vm.Error = null;
        await vm.SaveSettingsAsync(new() { General = { MinRecordingLength = 42 } });
        Assert.Contains("held by another program", vm.Error);
        Assert.NotEqual(42, ((ISettingsStore)vm).Current.General.MinRecordingLength);
    });

    [Fact]
    public Task The_first_run_guide_goes_on_when_a_step_cannot_be_saved() => Ui(async () =>
    {
        var host = new FakeHost(Path.GetTempPath()) { SaveFails = Held };
        var vm = new SetupViewModel(host, host.Settings, a => a());

        await vm.NextCommand.ExecuteAsync(null); // welcome: nothing to save
        await vm.NextCommand.ExecuteAsync(null); // audio

        Assert.Equal(SetupViewModel.Transcription, vm.Step);
    });
}
