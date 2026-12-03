using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host.Tests;

public class DeviceChoiceTests
{
    [Theory]
    [InlineData(ComputeDevice.Auto, Device.Auto)]
    [InlineData(ComputeDevice.Nvidia, Device.Nvidia)]
    [InlineData(ComputeDevice.Gpu, Device.Gpu)]
    [InlineData(ComputeDevice.Cpu, Device.Cpu)]
    public void The_setting_picks_the_worker_device(ComputeDevice setting, Device expected)
    {
        var s = new AppSettings();
        s.Transcription.Device = setting;
        Assert.Equal(expected, JobRunner.DeviceFor(s));
    }

    [Fact]
    public void Transcription_on_NVIDIA_also_waits_for_the_CUDA_runtime()
    {
        ModelsStatus Status(bool runtime) => new([new("whisper", true, 1, false), new("nvidia", runtime, 1, false), new("vad", true, 1, false)]);
        Assert.False(Status(runtime: false).TranscriptionReady);
        Assert.True(Status(runtime: true).TranscriptionReady);
        Assert.True(new ModelsStatus([new("whisper", true, 1, false), new("vad", true, 1, false)]).TranscriptionReady);
    }

    [Fact]
    public void Download_sizes_read_as_MB_or_GB()
    {
        var c = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal("828 MB", HostCore.FormatSize(828_096_445));
            Assert.Equal("2.2 GB", HostCore.FormatSize(1_624_555_275L + 568_990_961L));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = c;
        }
    }
}
