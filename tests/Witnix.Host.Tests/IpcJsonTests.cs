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
}
