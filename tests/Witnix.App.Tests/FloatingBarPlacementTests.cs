using Avalonia;
using Witnix.App.Views;

namespace Witnix.App.Tests;

/// Where the floating bar comes back to: two monitors, with different scales.
public class FloatingBarPlacementTests
{
    // the taskbar takes the bottom 40 pixels of each
    static readonly (PixelRect Bounds, PixelRect Area, double Scaling)[] Screens =
    [
        (new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1),
        (new(1920, 0, 2560, 1440), new(1920, 0, 2560, 1400), 1.5),
    ];
    static readonly Size Bar = new(300, 50);

    [Theory]
    [InlineData(100, 200, 100, 200)] // where it was left
    [InlineData(2000, 100, 2000, 100)] // on the second screen
    [InlineData(1700, 1010, 1620, 990)] // partly off: pushed back in
    [InlineData(4400, 100, 4030, 100)] // mostly past the right edge
    [InlineData(100, 1060, 100, 990)] // mostly below the bottom
    [InlineData(4200, 1350, 4030, 1325)] // 450x75 pixels on the 150% screen
    [InlineData(100, 1040, 100, 990)] // dropped over the taskbar
    public void A_saved_position_is_kept_on_its_screen(int x, int y, int atX, int atY) =>
        Assert.Equal(new PixelPoint(atX, atY), NoticePlacement.Restore(Screens, new PixelPoint(x, y), Bar));

    [Theory]
    [InlineData(-1800, 300)] // the monitor that was on the left is gone
    [InlineData(100, 3000)]
    public void A_position_on_a_screen_that_is_gone_is_dropped(int x, int y) =>
        Assert.Null(NoticePlacement.Restore(Screens, new PixelPoint(x, y), Bar));
}
