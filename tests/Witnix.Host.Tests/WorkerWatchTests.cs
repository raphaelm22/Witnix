using Witnix.Contracts;

namespace Witnix.Host.Tests;

/// How long the Worker may say nothing, and what the log says of it.
public class WorkerWatchTests
{
    TimeSpan now;

    WorkerWatch Watch(string? device = null) => new("transcription", device, () => now);

    static WorkerProgress Step(long done, string device = "GPU") => new(WorkerStage.Transcribe, done, 28, device);

    void Pass(double seconds) => now += TimeSpan.FromSeconds(seconds);

    [Fact]
    public void The_wait_follows_the_slowest_step_seen()
    {
        var w = Watch();
        Assert.Equal(WorkerWatch.First, w.Limit);
        Pass(20);
        w.Hear(Step(1));
        Assert.Equal(WorkerWatch.Least, w.Limit);
        Pass(100);
        w.Hear(Step(2));
        Pass(5);
        w.Hear(Step(3));
        Assert.Equal(TimeSpan.FromMinutes(10), w.Limit);
        Pass(599);
        Assert.False(w.Hung);
        Pass(2);
        Assert.True(w.Hung);
        w.Hear(Step(4)); // so slow a step is waited for, but not without end
        Assert.Equal(WorkerWatch.Most, w.Limit);
    }

    [Fact]
    public void On_the_cpu_the_wait_is_the_longest_from_the_start_or_from_the_fallback()
    {
        Assert.Equal(WorkerWatch.Most, Watch("CPU").Limit);
        var w = Watch();
        var said = w.Hear(new(WorkerStage.DeviceFallback, 0, 0, "whisper: GPU failed (device lost), using the CPU"));
        Assert.Equal("transcription: whisper: GPU failed (device lost), using the CPU", said);
        Assert.Equal(WorkerWatch.Most, w.Limit);
    }

    [Fact]
    public void The_log_tells_the_stage_the_device_and_each_silent_minute()
    {
        var w = Watch();
        Assert.Null(w.Hear(new(WorkerStage.Load, 0, 1, "whisper")));
        Pass(41.5);
        Assert.Equal("transcription: whisper loaded on GPU in 41.5 s", w.Hear(new(WorkerStage.Load, 1, 1, "GPU")));
        Pass(9);
        Assert.Equal("transcription: 28 steps on GPU, the audio was read in 9 s", w.Hear(Step(0)));
        Pass(30);
        Assert.Null(w.Hear(Step(1)));
        Assert.Null(w.Quiet());
        Pass(61);
        Assert.Equal("transcription, 1 of 28 on GPU: nothing heard for 1 min", w.Quiet());
        Assert.Null(w.Quiet());
        Pass(60);
        Assert.Equal("transcription, 1 of 28 on GPU: nothing heard for 2 min", w.Quiet());
        Assert.Null(w.Hear(Step(2)));
        Assert.Null(w.Quiet());
        Assert.Equal("transcription: done in 201.5 s, 2 steps on GPU, the slowest 121 s", w.Finished());
    }
}
