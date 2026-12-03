using Witnix.App.Localization;
using Witnix.App.ViewModels;

namespace Witnix.App.Tests;

public sealed class UpdateViewModelTests
{
    sealed class FakeUpdater(params UpdateCheck[] results) : IUpdater
    {
        int calls;
        public int Calls => calls;
        public string? CurrentVersion => "1.0.0";
        public string? ReadyVersion { get; private set; }
        public TaskCompletionSource? Gate;

        public async Task<UpdateCheck> CheckAsync(Action<int>? progress = null, CancellationToken ct = default)
        {
            var result = results[Math.Min(calls++, results.Length - 1)];
            if (Gate is { } gate) await gate.Task;
            if (result == UpdateCheck.Ready)
            {
                progress?.Invoke(50);
                ReadyVersion = "1.1.0";
            }
            return result;
        }
    }

    // Tr reads its texts through Avalonia's asset loader, so these run in the headless app
    static Task Ui(Func<Task> test) => UiSession.Instance.Dispatch(async () => { await test(); return true; }, CancellationToken.None);

    static UpdateViewModel Make(FakeUpdater updater, Action? restart = null) => new(updater, restart ?? (() => { }), a => a());

    [Theory]
    [InlineData(UpdateCheck.UpToDate, "update.up_to_date")]
    [InlineData(UpdateCheck.NotInstalled, "update.not_installed")]
    [InlineData(UpdateCheck.Failed, "update.failed")]
    public Task Shows_what_the_check_found(UpdateCheck result, string key) => Ui(async () =>
    {
        var vm = Make(new FakeUpdater(result));
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Get(key), vm.Status);
        Assert.False(vm.IsReady);
        Assert.True(vm.HasChecked);
    });

    [Fact]
    public Task A_downloaded_version_offers_the_restart() => Ui(async () =>
    {
        var restarted = false;
        var vm = Make(new FakeUpdater(UpdateCheck.Ready), () => restarted = true);
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.True(vm.IsReady);
        Assert.Equal(Tr.Format("update.ready_short", "1.1.0"), vm.Status);
        vm.RestartCommand.Execute(null);
        Assert.True(restarted);
    });

    [Fact]
    public Task Opening_checks_again_unless_a_version_is_waiting() => Ui(async () =>
    {
        var updater = new FakeUpdater(UpdateCheck.UpToDate, UpdateCheck.Ready);
        var vm = Make(updater);
        await vm.CheckCommand.ExecuteAsync(null);
        vm.OnOpened();
        await Task.Yield();
        Assert.Equal(2, updater.Calls);
        Assert.True(vm.IsReady);
        vm.OnOpened();
        Assert.Equal(2, updater.Calls);
    });

    [Fact]
    public Task Opening_during_a_check_does_not_start_another() => Ui(async () =>
    {
        var updater = new FakeUpdater(UpdateCheck.UpToDate) { Gate = new() };
        var vm = Make(updater);
        var running = vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal(Tr.Get("update.checking"), vm.Status);
        vm.OnOpened();
        updater.Gate.SetResult();
        await running;
        Assert.Equal(1, updater.Calls);
    });
}
