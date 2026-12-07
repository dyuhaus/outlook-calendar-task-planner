using TaskPlanner.Core.Views;

namespace TaskPlanner.Core.Tests.Views;

/// <summary>v0.3.1: the main window can be resized freely, opens within the screen, and keeps the owner's size. v0.3.2: and its place.</summary>
[TestClass]
public class WindowSizeTests
{
    // Gate 3, check W2 (owner, 2026-12-07): "Still has a default width that is larger than 50% of the screen so it overlaps windows."
    [TestMethod]
    public void The_default_width_is_half_the_screen_so_it_fits_beside_Outlook()
    {
        Assert.AreEqual((960d, 820d), WindowSize.Fit(null, null, 1920, 1040));
        Assert.AreEqual((1240d, 820d), WindowSize.Fit(null, null, 3840, 2080), "never wider than the old default");
        Assert.AreEqual((WindowSize.MinWidth, 820d), WindowSize.Fit(null, null, 1024, 1040), "never narrower than the minimum");
    }

    [TestMethod]
    public void The_default_size_shrinks_to_fit_a_small_or_scaled_screen()
    {
        // 1920 x 1080 at 150 % scaling: 1280 x 672 device-independent pixels above the taskbar.
        var (w, h) = WindowSize.Fit(null, null, 1280, 672);
        Assert.AreEqual(640d, w, "half the work area");
        Assert.AreEqual(638.4d, h, 0.001, "95 % of the work area, so the edges can be grabbed");
    }

    [TestMethod]
    public void The_owners_size_is_kept()
    {
        Assert.AreEqual((700d, 500d), WindowSize.Fit(700, 500, 1920, 1040), "for example half the screen, beside Outlook");
    }

    [TestMethod]
    public void A_saved_size_larger_than_this_screen_is_cut_to_the_screen()
    {
        Assert.AreEqual((1280d, 672d), WindowSize.Fit(2560, 1400, 1280, 672));
    }

    [TestMethod]
    public void The_window_never_gets_smaller_than_its_minimum()
    {
        Assert.AreEqual((WindowSize.MinWidth, WindowSize.MinHeight), WindowSize.Fit(300, 200, 1920, 1040));
        Assert.AreEqual((WindowSize.MinWidth, WindowSize.MinHeight), WindowSize.Fit(null, null, 500, 380), "the minimum wins over a tiny screen");
        Assert.AreEqual((960d, 820d), WindowSize.Fit(double.NaN, 0, 1920, 1040), "a damaged setting falls back to the default");
    }

    // Gate 3, check W2: a window snapped beside Outlook must open there again, not in the middle of the screen.
    [TestMethod]
    public void The_owners_place_is_kept_so_a_window_beside_Outlook_opens_there()
    {
        Assert.AreEqual((960d, 0d), WindowSize.Place(960, 0, 960, 1040, 0, 0, 1920, 1080), "the right half of the screen");
        Assert.AreEqual((-1500d, 100d), WindowSize.Place(-1500, 100, 900, 700, -1920, 0, 3840, 1080), "on a second screen to the left");
    }

    [TestMethod]
    public void A_place_off_every_screen_or_unusable_is_dropped_and_the_window_opens_centred()
    {
        Assert.IsNull(WindowSize.Place(null, null, 960, 700, 0, 0, 1920, 1080), "nothing kept yet");
        Assert.IsNull(WindowSize.Place(2500, 100, 960, 700, 0, 0, 1920, 1080), "the second screen it was on is gone");
        Assert.IsNull(WindowSize.Place(-900, 100, 960, 700, 0, 0, 1920, 1080), "under 100 pixels of the title bar would show");
        Assert.IsNull(WindowSize.Place(100, 1050, 960, 700, 0, 0, 1920, 1080), "the title bar is below the screen");
        Assert.IsNull(WindowSize.Place(100, -20, 960, 700, 0, 0, 1920, 1080), "the title bar is above the screen");
        Assert.IsNull(WindowSize.Place(double.NaN, 0, 960, 700, 0, 0, 1920, 1080), "a damaged setting");
        Assert.AreEqual((-800d, 0d), WindowSize.Place(-800, 0, 960, 700, 0, 0, 1920, 1080), "160 pixels of the title bar show: enough to drag it back");
    }
}
