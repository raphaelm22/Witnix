namespace Witnix.Inference.Tests;

public class PriorityGateTests
{
    [Fact]
    public async Task A_priority_caller_goes_before_the_next_normal_batch()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new PriorityGate();
        var order = new List<string>();
        var first = gate.Enter(priority: false, ct);   // a job batch in flight

        var job = Task.Run(() => { using (gate.Enter(priority: false, ct)) lock (order) order.Add("job"); }, ct);
        while (gate.NormalWaiting == 0) await Task.Delay(10, ct);   // the next job batch is waiting
        var live = Task.Run(() => { using (gate.Enter(priority: true, ct)) lock (order) order.Add("live"); }, ct);
        while (gate.PriorityWaiting == 0) await Task.Delay(10, ct); // and a live batch too

        first.Dispose();
        await Task.WhenAll(job, live);
        Assert.Equal(["live", "job"], order);
    }

    [Fact]
    public void Releasing_twice_does_not_open_the_gate_for_two()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new PriorityGate();
        var a = gate.Enter(priority: false, ct);
        a.Dispose();
        a.Dispose();
        using var b = gate.Enter(priority: false, ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(300);
        Assert.Throws<OperationCanceledException>(() => gate.Enter(priority: false, timeout.Token));
    }
}
