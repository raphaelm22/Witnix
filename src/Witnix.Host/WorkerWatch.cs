using Witnix.Contracts;

namespace Witnix.Host;

/// One call to the Worker as seen from here: how far it is, how long its steps take, and when
/// its silence means that it hung.
///
/// A step (a batch of up to a minute of speech) takes seconds on one computer and minutes on
/// another, or on the same one while a meeting runs. So a silence is measured against the steps
/// already seen; killing a Worker that is only slow loses its work, and the CPU that takes over
/// is slower still. On the CPU there is no driver to hang, and the wait is the longest.
///
/// `now` is the time the computer was awake: while it sleeps, nothing is expected of the Worker.
sealed class WorkerWatch(string what, string? device, Func<TimeSpan> now)
{
    /// Before any step ended: a model being compiled, the audio read and its speech found, and
    /// the first step itself.
    internal static readonly TimeSpan First = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan Least = TimeSpan.FromMinutes(5), Most = TimeSpan.FromMinutes(20);
    const int SlowerThanSeen = 6;

    readonly Lock gate = new();
    readonly TimeSpan started = now();
    TimeSpan heard = now(), slowest;
    string? device = device;
    string loading = "";
    long done, total;
    int steps, minutesSaid;

    /// How long the Worker has said nothing.
    public TimeSpan Silence { get { lock (gate) return now() - heard; } }

    /// How long it may.
    public TimeSpan Limit
    {
        get
        {
            lock (gate)
            {
                if (device == "CPU") return Most;
                if (steps == 0) return First;
                var wait = slowest * SlowerThanSeen;
                return wait < Least ? Least : wait > Most ? Most : wait;
            }
        }
    }

    public bool Hung => Silence > Limit;

    /// "transcription, 3 of 28 on GPU": for the log.
    public string Where { get { lock (gate) return $"{what}, {(total > 0 ? $"{done} of {total}" : loading.Length > 0 ? "loading " + loading : "starting")}{On}"; } }

    string On => device is null ? "" : " on " + device;

    /// Takes a progress event. Returns what is worth a line in the log, or null.
    public string? Hear(WorkerProgress p)
    {
        lock (gate)
        {
            var took = now() - heard;
            heard += took;
            if (p.Detail is "NVIDIA" or "GPU" or "CPU") device = p.Detail;
            minutesSaid = 0;
            switch (p.Stage)
            {
                case WorkerStage.Load when p.Done == 0:
                    loading = p.Detail ?? "";
                    return null;
                case WorkerStage.Load:
                    return $"{what}: {loading} loaded{On} in {Seconds(took)}";
                case WorkerStage.DeviceFallback:
                    if (p.Detail?.EndsWith("using the CPU", StringComparison.Ordinal) == true) device = "CPU";
                    return $"{what}: {p.Detail}";
                case WorkerStage.Download:
                    return null;
            }
            var first = total == 0;
            (done, total) = (p.Done, p.Total);
            if (p.Done > 0)
            {
                steps++;
                if (took > slowest) slowest = took;
            }
            return first && p.Done == 0 ? $"{what}: {p.Total} steps{On}, the audio was read in {Seconds(took)}" : null;
        }
    }

    /// Said once for each whole minute without a word: it tells a slow Worker from a hung one.
    public string? Quiet()
    {
        lock (gate)
        {
            var minutes = (int)(now() - heard).TotalMinutes;
            if (minutes <= minutesSaid) return null;
            minutesSaid = minutes;
        }
        return $"{Where}: nothing heard for {minutesSaid} min";
    }

    /// What it took, for the log; null for a call that has no steps.
    public string? Finished()
    {
        lock (gate) return steps == 0 ? null : $"{what}: done in {Seconds(now() - started)}, {steps} steps{On}, the slowest {Seconds(slowest)}";
    }

    static string Seconds(TimeSpan t) => FormattableString.Invariant($"{t.TotalSeconds:0.#} s");
}
