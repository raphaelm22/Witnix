using System.Text.Json;
using Witnix.Core.IO;

namespace Witnix.Host;

/// Recordings waiting to be transcribed, in order, persisted in ~/.witnix/jobs.json so
/// that a Host that dies loses no job. The first entry is the one running.
sealed class JobQueue(string path)
{
    readonly Lock gate = new();
    readonly List<string> items = Load(path);
    readonly SemaphoreSlim available = new(0);

    public IReadOnlyList<string> Snapshot()
    {
        lock (gate) return items.ToList();
    }

    public void Enqueue(string recordingDir)
    {
        lock (gate)
        {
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
            Save();
        }
    }

    void Save() => AtomicFile.WriteAllText(path, JsonSerializer.Serialize(items, CoreJson.Default.ListString));

    static List<string> Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), CoreJson.Default.ListString) ?? [];
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return [];
        }
    }
}
