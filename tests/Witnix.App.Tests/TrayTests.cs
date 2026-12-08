namespace Witnix.App.Tests;

public class TrayTests
{
    [Fact]
    public void The_tooltip_shows_the_meeting_and_the_time()
    {
        Assert.Equal("Witnix · Recording · Weekly sync · 12:34", TrayIcons.RecordingTip("Recording", "Weekly sync", "12:34"));
        Assert.Equal("Witnix · Recording · 00:05", TrayIcons.RecordingTip("Recording", null, "00:05"));
        var tip = TrayIcons.RecordingTip("Recording", new string('x', 300), "1:02:03");
        Assert.True(tip.Length <= TrayIcons.TipLength);
        Assert.EndsWith("… · 1:02:03", tip);
    }
}
