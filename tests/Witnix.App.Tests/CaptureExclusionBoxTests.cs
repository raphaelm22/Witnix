using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Witnix.App.Localization;
using Witnix.App.ViewModels;
using Witnix.App.Views;
using Witnix.Core.Settings;

namespace Witnix.App.Tests;

/// The settings' box for leaving Witnix out of screen sharing and captures.
public sealed class CaptureExclusionBoxTests
{
    sealed class FakeExclusion : ICaptureExclusion
    {
        public bool IsSupported { get; init; } = true;
        public bool Refuses;
        public readonly List<bool> Calls = [];
        public bool Set(bool on)
        {
            Calls.Add(on);
            return !Refuses;
        }
    }

    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, TestContext.Current.CancellationToken);

    [Fact]
    public Task The_box_is_off_at_first_applies_at_once_and_is_saved() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var system = new FakeExclusion();
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: false, store: store) { CaptureExclusion = system };
        Assert.True(vm.CanHideFromCapture);
        Assert.True(vm.HideFromCaptureSupported);
        Assert.False(vm.HideFromCapture);
        Assert.Empty(system.Calls); // opening the settings changes nothing

        vm.HideFromCapture = true;
        Assert.Equal([true], system.Calls); // before the save
        Assert.False(vm.CaptureExclusionFailed);
        await vm.FlushAsync();
        Assert.True(store.Current.Ui.HideFromCapture);

        vm.HideFromCapture = false;
        Assert.Equal([true, false], system.Calls);
        await vm.FlushAsync();
        Assert.False(store.Current.Ui.HideFromCapture);
    });

    [Fact]
    public Task What_was_read_is_applied_but_a_save_that_ends_late_is_not() => Ui(async () =>
    {
        var system = new FakeExclusion();
        var before = Program.CaptureExclusion;
        Program.CaptureExclusion = system;
        try
        {
            MainViewModel.ApplyLook(new AppSettings { Ui = { HideFromCapture = true } });
            Assert.Equal([true], system.Calls);

            // sent before the box was ticked, answered after: it must not show the windows again
            var vm = new MainViewModel(new FakeHost(Path.GetTempPath()), a => a(), new FakePlayer());
            await vm.SaveSettingsAsync(new AppSettings());
            Assert.Equal([true], system.Calls);
        }
        finally { Program.CaptureExclusion = before; }
    });

    [Fact]
    public Task A_refusal_by_Windows_is_said() => Ui(() =>
    {
        var system = new FakeExclusion { Refuses = true };
        var vm = new SettingsViewModel(new AppSettings(), hasToken: false) { CaptureExclusion = system };

        vm.HideFromCapture = true;
        Assert.True(vm.CaptureExclusionFailed);

        system.Refuses = false;
        vm.HideFromCapture = false;
        Assert.False(vm.CaptureExclusionFailed);

        // saved on, and refused: said as soon as the settings open
        system.Refuses = true;
        var saved = new AppSettings { Ui = { HideFromCapture = true } };
        Assert.True(new SettingsViewModel(saved, hasToken: false) { CaptureExclusion = system }.CaptureExclusionFailed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Unsupported_Windows_shows_it_off_and_keeps_what_was_saved() => Ui(() =>
    {
        var saved = new AppSettings { Ui = { HideFromCapture = true } };
        var vm = new SettingsViewModel(saved, hasToken: false) { CaptureExclusion = new FakeExclusion { IsSupported = false } };
        Assert.True(vm.CanHideFromCapture);
        Assert.False(vm.HideFromCaptureSupported);
        Assert.False(vm.HideFromCapture);
        Assert.True(vm.Result().Ui.HideFromCapture);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public Task The_settings_window_shows_the_box_as_the_system_allows(bool possible, bool supported) => Ui(() =>
    {
        var vm = new SettingsViewModel(new AppSettings(), hasToken: false)
        {
            CaptureExclusion = possible ? new FakeExclusion { IsSupported = supported } : null,
        };
        var window = new SettingsWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var box = window.GetLogicalDescendants().OfType<CheckBox>().Single(c => c.Name == "HideFromCaptureBox");
        var setting = box.GetLogicalAncestors().OfType<Border>().First(b => b.Classes.Contains("setting"));
        Assert.Equal(possible, setting.IsVisible);
        Assert.Equal(supported, box.IsEnabled);
        // the reason shows only where the box is there and cannot be used
        var reason = setting.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == Tr.Get("settings.hide_from_capture.unsupported"));
        Assert.Equal(!supported, reason.IsVisible);

        // a search does not bring back what is not there
        vm.Search = Tr.Get("settings.hide_from_capture");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(possible, setting.IsVisible);
        // nor, in this development build, the box for starting at sign-in
        vm.Search = Tr.Get("settings.start_at_login");
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.GetLogicalDescendants().OfType<CheckBox>().Single(c => c.Content as string == Tr.Get("settings.start_at_login"))
            .GetLogicalAncestors().OfType<Border>().First(b => b.Classes.Contains("setting")).IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public Task No_box_where_there_is_no_way_to_hide() => Ui(() =>
    {
        var vm = new SettingsViewModel(new AppSettings { Ui = { HideFromCapture = true } }, hasToken: false);
        Assert.False(vm.CanHideFromCapture);
        Assert.True(vm.Result().Ui.HideFromCapture);
        return Task.CompletedTask;
    });
}
