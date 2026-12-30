using System.Reflection;
using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// The UI and the Host are compiled ahead of time: a type crossing the pipes that IpcJson does
/// not know fails only in the installed app, never in a debug build. This lists them all.
public class IpcJsonTests
{
    static IEnumerable<Type> Crossing(Type contract)
    {
        foreach (var m in contract.GetMethods().Where(m => !m.IsSpecialName)) // not the events' add/remove
        {
            foreach (var p in m.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken))) yield return p.ParameterType;
            if (m.ReturnType.IsGenericType && m.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)) yield return m.ReturnType.GetGenericArguments()[0];
        }
        foreach (var e in contract.GetEvents())
            if (e.EventHandlerType is { IsGenericType: true } h) yield return h.GetGenericArguments()[0];
    }

    [Theory]
    [InlineData(typeof(IHostApi))]
    [InlineData(typeof(IWorkerApi))]
    public void Every_type_crossing_the_pipes_is_known_to_the_serializer(Type contract)
    {
        var missing = Crossing(contract)
            .Select(t => Nullable.GetUnderlyingType(t) ?? t)
            .Distinct()
            .Where(t => IpcJson.Default.GetTypeInfo(t) is null)
            .Select(t => t.Name)
            .ToList();
        Assert.Empty(missing);
    }

    /// A Worker whose only answer is to wait to be cancelled.
    class Waiting : DispatchProxy
    {
        public readonly TaskCompletionSource Asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IWorkerApi.GetDevicesAsync)) return null; // the events' add and remove
            return WaitAsync((CancellationToken)args![^1]!);
        }

        async Task<IReadOnlyList<string>> WaitAsync(CancellationToken ct)
        {
            using var _ = ct.Register(Cancelled.SetResult);
            Asked.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }
    }

    [Fact]
    public async Task A_cancelled_call_is_cancelled_on_the_other_side_of_the_pipe()
    {
        var test = TestContext.Current.CancellationToken;
        using var serving = CancellationTokenSource.CreateLinkedTokenSource(test);
        var api = DispatchProxy.Create<IWorkerApi, Waiting>();
        var worker = (Waiting)(object)api;
        var pipe = Ipc.NewWorkerPipeName();
        var served = Ipc.ServeAsync(pipe, () => api, serving.Token);
        using var rpc = Ipc.Attach(await Ipc.ConnectAsync(pipe, TimeSpan.FromSeconds(10), test));
        var client = rpc.Attach<IWorkerApi>();
        rpc.StartListening();

        using var cancel = new CancellationTokenSource();
        var call = client.GetDevicesAsync(cancel.Token);
        await worker.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10), test);
        cancel.Cancel();

        await worker.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), test);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        serving.Cancel();
        await served;
    }
}
