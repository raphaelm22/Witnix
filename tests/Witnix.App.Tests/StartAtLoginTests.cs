using Witnix.App.ViewModels;
using Witnix.Core.Settings;
#if !MACOS
using Microsoft.Win32;
using Witnix.Platform.Windows;
#endif

namespace Witnix.App.Tests;

/// The settings' box for starting at sign-in: it shows what the system has, and changes it there.
public sealed class StartAtLoginBoxTests
{
    sealed class FakeStartAtLogin : IStartAtLogin
    {
        public bool IsOn { get; set; }
        public Exception? Fails;
        public void Set(bool on)
        {
            if (Fails is not null) throw Fails;
            IsOn = on;
        }
    }

    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, TestContext.Current.CancellationToken);

    [Fact]
    public Task The_box_shows_and_changes_what_the_system_has() => Ui(async () =>
    {
        var store = new FakeSettingsStore();
        var system = new FakeStartAtLogin { IsOn = true };
        var vm = new SettingsViewModel(store.Current.Clone(), hasToken: false, store: store) { StartAtLogin = system };
        Assert.True(vm.CanStartAtLogin);
        Assert.True(vm.StartsAtLogin);

        vm.StartsAtLogin = false;
        Assert.False(system.IsOn);
        await vm.FlushAsync();
        Assert.Empty(store.Calls); // the system holds it, not the settings file

        vm.StartsAtLogin = true;
        Assert.True(system.IsOn);
    });

    [Fact]
    public Task A_change_the_system_refuses_goes_back_to_what_it_has() => Ui(() =>
    {
        var system = new FakeStartAtLogin { Fails = new UnauthorizedAccessException("denied") };
        var vm = new SettingsViewModel(new AppSettings(), hasToken: false) { StartAtLogin = system };

        vm.StartsAtLogin = true;

        Assert.False(vm.StartsAtLogin);
        return Task.CompletedTask;
    });

    [Fact]
    public Task No_box_where_the_app_cannot_start_at_sign_in() => Ui(() =>
    {
        var vm = new SettingsViewModel(new AppSettings(), hasToken: false);
        Assert.False(vm.CanStartAtLogin);
        Assert.False(vm.StartsAtLogin);
        return Task.CompletedTask;
    });
}

#if !MACOS
/// Starting at sign-in on Windows: the user's Run key, read back as Windows reads it. The tests
/// write under a throwaway key of their own, never the real Run key.
public sealed class StartAtLoginTests : IDisposable
{
    readonly string path = @"Software\Witnix.Tests\" + Guid.NewGuid().ToString("N");
    readonly RegistryKey root;
    const string Command = "\"C:\\Witnix\\current\\Witnix.exe\" --tray";

    public StartAtLoginTests() => root = Registry.CurrentUser.CreateSubKey(path);

    public void Dispose()
    {
        root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
    }

    StartAtLogin Entry() => new(root, Command);

    string? RunValue()
    {
        using var run = root.OpenSubKey(StartAtLogin.RunKey);
        return run?.GetValue(StartAtLogin.Name) as string;
    }

    void TurnOffInTaskManager()
    {
        using var approved = root.CreateSubKey(StartAtLogin.ApprovedKey);
        approved.SetValue(StartAtLogin.Name, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
    }

    [Fact]
    public void Off_until_added_and_off_again_when_removed()
    {
        var entry = Entry();
        Assert.False(entry.IsOn);

        entry.Set(true);
        Assert.True(entry.IsOn);
        Assert.Equal(Command, RunValue());

        entry.Set(false);
        Assert.False(entry.IsOn);
        Assert.Null(RunValue());
    }

    [Fact]
    public void Turned_off_in_Task_Manager_reads_as_off_and_turning_it_on_undoes_that()
    {
        var entry = Entry();
        entry.Set(true);
        TurnOffInTaskManager();
        Assert.False(entry.IsOn);

        entry.Set(true);
        Assert.True(entry.IsOn);
    }

    [Fact]
    public void An_entry_for_an_older_path_is_pointed_at_this_one()
    {
        using (var run = root.CreateSubKey(StartAtLogin.RunKey)) run.SetValue(StartAtLogin.Name, "\"D:\\old\\Witnix.exe\" --tray");
        Entry().Set(true);
        Assert.Equal(Command, RunValue());
    }

    [Fact]
    public void Removing_an_entry_that_is_not_there_does_nothing() => Entry().Set(false);
}
#endif
