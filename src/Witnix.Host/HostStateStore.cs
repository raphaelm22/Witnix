using Witnix.Contracts;

namespace Witnix.Host;

/// The state the UI shows, changed in one place and published in the order it was made.
/// Lock: gate protects the state and what is still to be published. Under it only the queue's
/// lock is taken; subscribers are called outside it. Callers may hold their own locks
/// (recordingGate, promptsGate), so StateChanged can be raised under those.
sealed class HostStateStore(JobQueue queue, Action<HostState> raise)
{
    readonly Lock gate = new();
    HostState state = new(RecordingStatus.Idle, null, null, queue.Snapshot(), null, null, false);

    public HostState State
    {
        get { lock (gate) return state; }
    }

    // states reach the subscribers in the order they were made: an older one arriving last would
    // undo what the newer one said (a mute, for one)
    readonly Queue<HostState> unpublished = new();
    bool publishing;

    public void Update(Func<HostState, HostState> change)
    {
        lock (gate)
        {
            state = change(state) with { QueuedJobs = queue.Snapshot() };
            unpublished.Enqueue(state);
            if (publishing) return; // whoever is publishing takes this one too
            publishing = true;
        }
        var drained = false;
        try
        {
            while (true)
            {
                HostState next;
                lock (gate)
                {
                    if (!unpublished.TryDequeue(out next!))
                    {
                        publishing = false;
                        drained = true;
                        return;
                    }
                }
                raise(next);
            }
        }
        finally
        {
            if (!drained) lock (gate) publishing = false; // a subscriber threw
        }
    }
}
