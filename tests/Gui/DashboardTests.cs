using System.Windows;
using System.Windows.Media;

namespace UsbSaverForBeyond.Tests;

public sealed class DashboardTests
{
    private static List<(byte[] Pixels, int Width, int Height)> Frames(out Dashboard dashboard, MainPage page)
    {
        var frames = new List<(byte[], int, int)>();
        dashboard = Gui.NewDashboard(page, (pixels, width, height) => frames.Add((pixels, width, height)));
        return frames;
    }

    [StaFact]
    public void Dashboard_mouse_and_frames()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        dashboard.Render();
        Assert.Single(frames);
        Assert.Equal((1200 * 800 * 4, 1200, 800), (frames[0].Pixels.Length, frames[0].Width, frames[0].Height));

        var face = page.Modes[Camera.Face];
        var segment = Gui.SegmentPoint(page, face, 2, 24);
        foreach (var kind in new[] { LaserKind.Move, LaserKind.Down, LaserKind.Up })
            dashboard.Mouse(kind, segment.X, segment.Y);
        Assert.Equal(Mode.Off, engine.Settings.FaceMode);

        var slider = page.Sliders["fan_normal"];
        var start = Gui.PagePoint(page, slider, (int)(slider.RenderSize.Width / 2), 24);
        var end = Gui.PagePoint(page, slider, slider.RenderSize.Width - 1, 24);
        dashboard.Mouse(LaserKind.Down, start.X, start.Y);
        dashboard.Mouse(LaserKind.Move, end.X, 10); // off the slider: it keeps the grab
        Assert.Equal(60, engine.Settings.FanNormal);
        dashboard.Mouse(LaserKind.Up, end.X, 10);
        Assert.Equal(100, engine.Settings.FanNormal);
        dashboard.Render();
        Assert.Equal(2, frames.Count);
    }

    [StaFact]
    public void A_lost_release_does_not_keep_the_old_slider()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        var normal = page.Sliders["fan_normal"];
        var boost = page.Sliders["fan_boost"];
        var a = Gui.PagePoint(page, normal);
        var b = Gui.PagePoint(page, boost);

        dashboard.Mouse(LaserKind.Down, a.X, a.Y);
        dashboard.Mouse(LaserKind.Leave, 0, 0); // the button is released outside: no "up" arrives
        Assert.Equal(70, engine.Settings.FanNormal);
        dashboard.Mouse(LaserKind.Move, b.X + 100, b.Y);
        dashboard.Mouse(LaserKind.Down, b.X, b.Y);
        dashboard.Mouse(LaserKind.Up, b.X, b.Y);
        Assert.Equal((70, 70), (engine.Settings.FanNormal, engine.Settings.FanBoost));
    }

    [StaFact]
    public void A_press_always_goes_to_what_is_under_the_laser()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        var normal = page.Sliders["fan_normal"];
        var boost = page.Sliders["fan_boost"];
        var a = Gui.PagePoint(page, normal);
        var b = Gui.PagePoint(page, boost);

        dashboard.Mouse(LaserKind.Down, a.X, a.Y);
        dashboard.Mouse(LaserKind.Down, b.X, b.Y); // neither "up" nor "leave" arrived
        dashboard.Mouse(LaserKind.Up, b.X, b.Y);
        Assert.Equal((70, 70), (engine.Settings.FanNormal, engine.Settings.FanBoost));
    }

    [StaFact]
    public void Leaving_while_a_button_is_held_does_not_press_it()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        var at = Gui.SegmentPoint(page, page.Modes[Camera.Face], 2);

        dashboard.Mouse(LaserKind.Down, at.X, at.Y);
        dashboard.Mouse(LaserKind.Leave, at.X, at.Y);
        Assert.Equal(Mode.Auto, engine.Settings.FaceMode);
    }

    [StaFact]
    public void The_first_dashboard_frame_has_the_full_size_even_when_never_shown()
    {
        var page = Gui.NewPage(new FakeEngine());
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        Assert.Equal((1200 * 800 * 4, 1200, 800), (frames[0].Pixels.Length, frames[0].Width, frames[0].Height));
    }

    [StaFact]
    public void The_dashboard_draws_only_while_visible_and_when_something_changed()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        var frames = Frames(out var dashboard, page);
        dashboard.Refresh();
        Assert.Empty(frames);
        dashboard.SetVisible(true);
        Assert.Single(frames);
        Assert.False(dashboard.TimerActive);
        dashboard.Mouse(LaserKind.Move, 10, 10);
        Assert.True(dashboard.TimerActive);
        dashboard.ActiveUntil = 0;
        dashboard.Tick();
        Assert.False(dashboard.TimerActive);
        dashboard.SetVisible(false);
        dashboard.Refresh();
        Assert.Single(frames);
    }

    [StaFact]
    public void The_laser_highlights_what_it_would_press()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        var check = Gui.Check(page, "ミュート");
        var at = Gui.PagePoint(page, check);

        dashboard.Mouse(LaserKind.Move, at.X, at.Y);
        Assert.True(check.IsLaserOver);
        dashboard.Render();
        Assert.Equal(2, frames.Count); // the hover background changed the picture
        dashboard.Mouse(LaserKind.Leave, 0, 0);
        Assert.False(check.IsLaserOver);
    }

    [StaFact]
    public void The_laser_highlights_the_slider_it_is_over()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        var slider = page.Sliders["fan_normal"];
        var at = Gui.PagePoint(page, slider, 30, 22);

        dashboard.Mouse(LaserKind.Move, at.X, at.Y);
        Assert.True(slider.IsLaserOver);
        dashboard.Render();
        Assert.Equal(2, frames.Count);
    }

    [StaFact]
    public void The_laser_can_turn_the_page_to_the_app_settings()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.PrepareLayout();
        var frames = Frames(out var dashboard, page);
        dashboard.Render();
        var tabs = page.AllSegments[^1];
        Assert.Equal(0, page.Pages.CurrentIndex);
        var at = Gui.SegmentPoint(page, tabs, 1);
        foreach (var kind in new[] { LaserKind.Move, LaserKind.Down, LaserKind.Up })
            dashboard.Mouse(kind, at.X, at.Y);
        Assert.Equal(1, page.Pages.CurrentIndex);
        dashboard.Render();
        Assert.Equal(2, frames.Count);

        // The automatic page is collapsed now: the old place of its normal-fan slider is not that slider any more.
        var slider = page.Sliders["fan_normal"];
        var old = Gui.PagePoint(page, slider, 30, 22);
        dashboard.Mouse(LaserKind.Move, old.X, old.Y);
        dashboard.Mouse(LaserKind.Down, old.X, old.Y);
        dashboard.Mouse(LaserKind.Up, old.X, old.Y);
        Assert.False(slider.IsLaserOver);
        Assert.Equal(60, engine.Settings.FanNormal);
    }
}
