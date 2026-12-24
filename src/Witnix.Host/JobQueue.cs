using System.Text.Json;
using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Host;

/// Recordings waiting to be transcribed, in order, persisted in ~/.witnix/jobs.json so
/// that a Host that dies loses no job. The first entry is the one running.
/// What is in memory is the truth: a file that another program holds is written later, and
/// never stops the queue. The disk is never touched under the lock of the jobs: who reads the
/// queue (the Host's state does, under its own lock) does not wait for a held file.
sealed class JobQueue
{
    static readonly TimeSpan RetryIn = TimeSpan.FromSeconds(1);

    readonly string path;
    readonly Lock gate = new();
    // the file's: one reader or writer at a time, always taken before `gate`, never under it
    readonly Lock io = new();
    readonly List<string> items = [];
    // taken off while the file was not read: it may still hold them
    readonly HashSet<string> removed = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim available = new(0);
    readonly Timer retry;
    // false while the file could not be read: saving then would drop the jobs it has
    bool loaded;
    volatile bool failing;
    // a change not on disk yet
    volatile bool dirty;

    public JobQueue(string path)
    {
        this.path = path;
        retry = new Timer(HostLog.Guarded("jobs file retry", Retry));
        lock (io)
        {
            try { Load(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failed(e); }
        }
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (gate) return items.ToList();
    }

    public void Enqueue(string recordingDir)
    {
        lock (gate)
        {
            removed.Remove(recordingDir);
            if (items.Contains(recordingDir, StringComparer.OrdinalIgnoreCase)) return;
            items.Add(recordingDir);
        }
        Changed();
        available.Release();
    }

    /// Waits for the next job; it stays in the queue (and on disk) until Complete.
    public async Task<string> NextAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (gate)
                if (items.Count > 0) return items[0];
            await available.WaitAsync(ct);
        }
    }

    public void Complete(string recordingDir)
    {
        lock (gate)
        {
            items.RemoveAll(i => string.Equals(i, recordingDir, StringComparison.OrdinalIgnoreCase));
            if (!loaded) removed.Add(recordingDir);
        }
        Changed();
    }

    /// Writes the change now, or, while the file is held, has the retry's thread try at once.
    void Changed()
    {
        dirty = true;
        if (failing) retry.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        else Save();
    }

    /// Writes the jobs as they are now. A caller that finds another one writing leaves its
    /// change to it, which goes round again: the last write is the newest, and nobody waits.
    void Save()
    {
        do
        {
            if (!io.TryEnter()) return;
            try
            {
                dirty = false;
                if (!loaded) Load();
                List<string> copy;
                lock (gate) copy = items.ToList();
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(copy, CoreJson.Default.ListString));
                failing = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Failed(e);
                return;
            }
            finally
            {
                io.Exit();
            }
        }
        while (dirty);
    }

    void Failed(Exception e)
    {
        if (!failing) HostLog.Write("jobs.json is held, trying again: " + e.Message);
        failing = true;
        retry.Change(RetryIn, Timeout.InfiniteTimeSpan);
    }

    void Retry()
    {
        if (failing) Save();
    }

    /// The jobs on disk, ahead of what was queued since. A corrupt file is kept as ".bak".
    /// Throws when it is there and cannot be read. The caller holds `io`.
    void Load()
    {
        List<string>? stored = null;
        var node = JsonFile.Read(path);
        try
        {
            stored = node?.Deserialize(CoreJson.Default.ListString);
        }
        catch (JsonException) { }
        if (stored is null && File.Exists(path))
        {
            HostLog.Write("jobs.json is corrupt: set aside, the queue starts empty");
            JsonFile.BackupCorrupt(path);
        }
        lock (gate)
        {
            var since = items.ToList();
            items.Clear();
            items.AddRange((stored ?? []).Where(i => !removed.Contains(i)));
            removed.Clear();
            items.AddRange(since.Where(i => !items.Contains(i, StringComparer.OrdinalIgnoreCase)));
            loaded = true;
            if (items.Count > since.Count) available.Release();
        }
    }
}
