namespace Witnix.Audio;

/// Loopback streams captured together, one per key: one that ends is opened again, as
/// StreamHealth says. `open` returns a started stream that calls `ended` when it ends by itself.
public sealed class KeptStreams<T>(Func<TimeSpan> now, Func<int, Action, T> open) : IDisposable where T : class, IDisposable
{
    sealed class Kept(int key, StreamHealth health)
    {
        public readonly int Key = key;
        public readonly StreamHealth Health = health;
        public T? Stream;
        public volatile int Opening; // the current stream: an older one's end says nothing about it
    }

    readonly Lock gate = new();
    volatile Kept[] kept = [];
    bool stopped;

    /// A stream ended and is not open again yet.
    public bool Stalled => kept.Any(k => k.Health.Stalled);

    /// Opens the key's first stream; throws what `open` does, and then the key is not kept.
    public void Add(int key)
    {
        lock (gate)
        {
            var k = new Kept(key, new StreamHealth(loopback: true, now));
            Open(k);
            kept = [.. kept, k];
        }
    }

    void Open(Kept k)
    {
        k.Health.Opening();
        var opening = ++k.Opening;
        k.Stream = open(k.Key, () =>
        {
            if (opening == k.Opening) k.Health.Ended();
        });
        k.Health.Opened();
    }

    /// Opens again what ended. Called every so often.
    public void Check()
    {
        lock (gate)
        {
            if (stopped) return;
            foreach (var k in kept)
            {
                if (!k.Health.TakeReopen()) continue;
                try
                {
                    var old = k.Stream;
                    k.Stream = null;
                    k.Opening++;
                    try { old?.Dispose(); }
                    catch (Exception e) { CaptureLog.Write?.Invoke($"closing the ended stream of {k.Key} failed: {e.Message}"); }
                    Open(k);
                    CaptureLog.Write?.Invoke($"capture of {k.Key} reopened");
                }
                catch (Exception e)
                {
                    k.Health.Ended();
                    CaptureLog.Write?.Invoke($"reopening the capture of {k.Key} failed: {e.Message}");
                }
            }
        }
    }

    /// Stops every stream; nothing is opened after it.
    public void Stop(Action<T> stop)
    {
        lock (gate)
        {
            stopped = true;
            foreach (var k in kept)
                if (k.Stream is { } s) stop(s);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            stopped = true;
            foreach (var k in kept) k.Stream?.Dispose();
            kept = [];
        }
    }
}
