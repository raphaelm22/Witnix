using System.Text.Json;
using System.Text.Json.Nodes;
using Witnix.Core.IO;

namespace Witnix.Host;

/// Recordings waiting to be transcribed, in order, persisted in ~/.witnix/jobs.json so
/// that a Host that dies loses no job. The first entry is the one running.
/// What is in memory is the truth: a file that another program holds is written later, and
/// never stops the queue.
sealed class JobQueue
{
    static readonly TimeSpan RetryIn = TimeSpan.FromSeconds(1);

    readonly string path;
    readonly Lock gate = new();
    readonly List<string> items = [];
    // taken off while the file was not read: it may still hold them
    readonly HashSet<string> removed = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim available = new(0);
    readonly Timer retry;
    // false while the file could not be read: saving then would drop the jobs it has
    bool loaded;
    bool failing;

    public JobQueue(string path)
    {
        this.path = path;
        retry = new Timer(HostLog.Guarded("jobs file retry", Retry));
        lock (gate)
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
            Save();
        }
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
            Save();
        }
    }

    void Save()
    {
        try
        {
            if (!loaded) Load();
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(items, CoreJson.Default.ListString));
            failing = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Failed(e);
        }
    }

    void Failed(Exception e)
    {
        if (!failing) HostLog.Write("jobs.json is held, trying again: " + e.Message);
        failing = true;
        retry.Change(RetryIn, Timeout.InfiniteTimeSpan);
    }

    void Retry()
    {
        int added;
        lock (gate)
        {
            if (!failing) return;
            var before = items.Count;
            Save();
            added = items.Count - before;
        }
        if (added > 0) available.Release();
    }

    /// The jobs on disk, ahead of what was queued since. A corrupt file is kept as ".bak".
    /// Throws when it is there and cannot be read.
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
        var since = items.ToList();
        items.Clear();
        items.AddRange((stored ?? []).Where(i => !removed.Contains(i)));
        removed.Clear();
        items.AddRange(since.Where(i => !items.Contains(i, StringComparer.OrdinalIgnoreCase)));
        loaded = true;
    }
}
