namespace Witnix.Inference;

/// One user of the GPU at a time, one batch at a time, with priority: a live-transcription batch
/// goes before the next batch of a running job. OpenVINO cannot be interrupted inside a batch,
/// so a priority caller waits at most for the batch in flight.
public sealed class PriorityGate
{
    readonly object gate = new(); // a plain object: Monitor.Wait needs the monitor, which System.Threading.Lock does not use
    bool busy;
    int priorityWaiting;

    /// Callers waiting with priority now (for tests).
    internal int PriorityWaiting
    {
        get { lock (gate) return priorityWaiting; }
    }

    /// Callers waiting without priority now (for tests).
    internal int NormalWaiting
    {
        get { lock (gate) return normalWaiting; }
    }

    int normalWaiting;

    public IDisposable Enter(bool priority, CancellationToken ct = default)
    {
        lock (gate)
        {
            if (priority) priorityWaiting++;
            else normalWaiting++;
            try
            {
                while (busy || (!priority && priorityWaiting > 0))
                {
                    ct.ThrowIfCancellationRequested();
                    Monitor.Wait(gate, 100);
                }
                busy = true;
            }
            finally
            {
                if (priority) priorityWaiting--;
                else normalWaiting--;
            }
        }
        return new Releaser(this);
    }

    void Exit()
    {
        lock (gate)
        {
            busy = false;
            Monitor.PulseAll(gate);
        }
    }

    sealed class Releaser(PriorityGate owner) : IDisposable
    {
        int done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 0) owner.Exit();
        }
    }
}
