using System.IO;
using System.Windows;
using System.Windows.Media;

namespace UsbSaverForBeyond.Tests;

public sealed class ScreenTests
{
    private static string Shots => Path.Combine(Path.GetTempPath(), "bc_cs_shots");

    [StaFact]
    public void Renders_the_six_states_and_nothing_is_cut_off()
    {
        Directory.CreateDirectory(Shots);
        var page = Gui.NewPage(new FakeEngine());
        var dashboard = Gui.NewDashboard(page);

        void Save(string name)
        {
            Gui.SavePng(page, Path.Combine(Shots, name));
            AssertFits(page);
            AssertTextFits(page);
        }

        var tabs = page.AllSegments[^1];
        void Tab(int index)
        {
            page.PrepareLayout();
            Gui.ClickSegment(tabs, index);
        }

        page.Show(States.Talking());
        Tab(0);
        Save("1.png");

        page.Show(States.Alone());
        Tab(0);
        Save("2.png");

        page.Show(States.Talking());
        Tab(1);
        Assert.Equal(1, page.Pages.CurrentIndex);
        Assert.Equal(1, tabs.SelectedIndex);
        Save("3.png");

        page.Show(States.Unregistered());
        Tab(1);
        Assert.Equal(1, page.Pages.CurrentIndex);
        Save("4.png");

        page.Show(States.Unregistered());
        Tab(0);
        Assert.Equal(0, page.Pages.CurrentIndex);
        Save("5.png");

        page.Show(States.Talking());
        Tab(0);
        page.PrepareLayout();
        var slider = page.Sliders["fan_normal"];
        var at = Gui.PagePoint(page, slider);
        dashboard.Mouse(LaserKind.Move, at.X, at.Y);
        Assert.True(slider.IsLaserOver);
        Save("6.png");
    }

    [StaFact]
    public void The_english_screen_fits_too()
    {
        Words.Japanese = false;
        try
        {
            var page = Gui.NewPage(new FakeEngine());
            (string Name, AppState State, int Tab)[] shots =
                [("en1", States.Talking(), 0), ("en2", States.Alone(), 0), ("en3", States.Unregistered(), 1), ("en4", States.Unregistered(), 0)];
            foreach (var (name, state, tab) in shots)
            {
                page.Show(state);
                page.PrepareLayout();
                Gui.ClickSegment(page.AllSegments[^1], tab);
                Gui.SavePng(page, Path.Combine(Shots, name + ".png"));
                AssertFits(page);
                AssertTextFits(page);
            }
        }
        finally
        {
            Words.Japanese = true;
        }
    }

    [StaFact]
    public void Tabs_are_underlined()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        var pixels = Gui.Pixels(page);
        Color At(double x, double y)
        {
            var i = ((int)y * 1200 + (int)x) * 4;
            return Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
        }
        // The tabs sit on the page background; the selected tab has a 3 px accent underline, the other a grey one.
        Assert.Equal(Theme.Background, At(600, 38));
        Assert.Equal(Theme.Accent, At(600, 58));
        Assert.Equal(Theme.Line, At(1000, 58));
        Assert.Equal(Theme.Background, At(1000, 38));
    }

    [StaFact]
    public void Layout_of_the_automatic_tab()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        page.Pages.CurrentIndex = 0;
        page.PrepareLayout();

        var cards = Gui.Descendants<Card>(page).Where(c => Gui.Shown(c, page)).Select(c => Gui.Bounds(page, c)).ToList();
        Assert.Equal(
            new Rect[]
            {
                new(24, 16, 440, 291), new(24, 319, 440, 164), new(24, 495, 440, 116), new(24, 623, 440, 116),
                new(488, 72, 688, 260), new(488, 344, 688, 164), new(488, 520, 688, 260),
            }, cards);

        // Temperature card
        Assert.Equal(new Rect(48, 76, 392, 118), Gui.Bounds(page, page.Chart));
        Assert.Equal(new Rect(48, 28, 80, 44), Gui.Bounds(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "基板温度")));
        Assert.Equal((440.0, 28.0, 44.0), RightTopHeight(page, page.Values["temp"]));
        Assert.Equal((8.0, 44.0), GapAndHeight(page, page.Values["forecast"], page.Values["temp"]));
        Assert.Equal((48.0, 206.0, 27.0), LeftTopHeight(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "トラッキング欠け")));
        Near((243.0, 206.0), RightTop(page, page.Values["loss"]));
        Near((283.0, 206.0), LeftTop(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "他の人")));
        Assert.Equal((440.0, 206.0), RightTop(page, page.Values["others"]));
        Near((215.0, 237.0), LeftTop(page, page.Values["drop"]));
        Near((283.0, 237.0), LeftTop(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "マイク")));
        Near((420.0, 268.0), LeftTop(page, page.Values["cause"]));

        // Fan card
        Assert.Equal(new Rect(245.0, 337.0, 114.0, 32.0), RectOf(page, page.FanTags[0]));
        Assert.Equal(new Rect(367.0, 337.0, 73.0, 32.0), RectOf(page, page.FanTags[1]));
        Assert.Equal(new Rect(48, 379, 392, 44), Gui.Bounds(page, page.AllSegments[0]));
        Assert.Equal(new Rect(48, 427, 56, 44), Gui.Bounds(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "手動")));
        Assert.Equal(new Rect(112, 427, 248, 44), Gui.Bounds(page, page.Sliders["fan_manual"]));
        Assert.Equal(new Rect(368, 427, 72, 44), Gui.Bounds(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "60%" && l.Role == LabelStyle.Value)));

        // Camera cards
        Assert.Equal(new Rect(386.0, 513.0, 54.0, 32.0), RectOf(page, page.Tags[Camera.Face].State));
        Assert.Equal(new Rect(48, 555, 392, 44), Gui.Bounds(page, page.Modes[Camera.Face]));
        Assert.Equal(new Rect(48, 683, 392, 44), Gui.Bounds(page, page.Modes[Camera.Eye]));
        Assert.Equal(new Rect(24.0, 757.0, 440.0, 27.0),
            RectOf(page, Gui.Descendants<TextLabel>(page).First(l => l.Text.StartsWith("USB Saver for Beyond"))));

        // Automatic page
        Assert.Equal(new Rect(512, 132, 208, 44), Gui.Bounds(page, Gui.Descendants<TextLabel>(page).First(l => l.Text == "通常")));
        Assert.Equal(new Rect(728, 132, 344, 44), Gui.Bounds(page, page.Sliders["fan_normal"]));
        Assert.Equal(new Rect(1080.0, 132.0, 72.0, 44.0), RectOf(page, Gui.Descendants<TextLabel>(page).Last(l => l.Text == "60%")));
        Assert.Equal(new Rect(512, 180, 208, 44), Gui.Bounds(page, Gui.Check(page, "高温予測")));
        Assert.Equal(new Rect(728, 180, 344, 44), Gui.Bounds(page, page.Sliders["fan_forecast"]));
        Assert.Equal(new Rect(728, 228, 344, 44), Gui.Bounds(page, page.Sliders["fan_boost"]));
        Assert.Equal(new Rect(536.0, 276.0, 96.0, 44.0), RectOf(page, Gui.Check(page, "ミュート")));
        Assert.Equal(new Rect(685.0, 276.0, 104.0, 44.0), RectOf(page, Gui.Check(page, "移動中")));
        Assert.Equal(new Rect(841.0, 276.0, 84.0, 44.0), RectOf(page, Gui.Check(page, "離席")));
        Assert.Equal(new Rect(978.0, 276.0, 174.0, 44.0), RectOf(page, Gui.Check(page, "VRChat 停止中")));
        Assert.Equal(new Rect(964.0, 356.0, 98.0, 44.0), RectOf(page, Gui.Check(page, "フェイス")));
        Assert.Equal(new Rect(1078.0, 356.0, 74.0, 44.0), RectOf(page, Gui.Check(page, "アイ")));
        Assert.Equal(new Rect(728, 580, 344, 44), Gui.Bounds(page, page.Sliders["temp_limit_c"]));
        Assert.Equal(new Rect(728, 628, 344, 44), Gui.Bounds(page, page.Sliders["loss_limit"]));
        Assert.Equal(new Rect(728, 676, 344, 44), Gui.Bounds(page, page.Sliders["drop_limit"]));
        Assert.Equal(new Rect(728, 724, 344, 44), Gui.Bounds(page, page.Sliders["protect_wait_min"]));
    }

    [StaFact]
    public void Layout_of_the_app_settings_tab()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        page.PrepareLayout();
        Gui.ClickSegment(page.AllSegments[^1], 1);
        page.PrepareLayout();
        Assert.Equal(1, page.Pages.CurrentIndex);

        var cards = Gui.Descendants<Card>(page).Where(c => Gui.Shown(c, page)).Select(c => Gui.Bounds(page, c)).ToList();
        Assert.Equal(new Rect[] { new(488, 72, 688, 164), new(488, 248, 688, 212), new(488, 472, 688, 68) }, cards.TakeLast(3));
        Assert.Equal(new Rect(512.0, 132.0, 640.0, 44.0), RectOf(page, Gui.Check(page, "SteamVR 連動起動")));
        Assert.Equal(new Rect(512.0, 180.0, 640.0, 44.0), RectOf(page, Gui.Check(page, "タスクトレイ内起動")));
        Assert.Equal(new Rect(512, 308, 208, 44), Gui.Bounds(page, Gui.Descendants<TextLabel>(page).Last(l => l.Text == "フェイスカメラ")));
        Assert.Equal(new Rect(728, 308, 424, 44), Gui.Bounds(page, page.Picker));
        Assert.Equal(new Rect(728.0, 362.0, 94.0, 32.0), RectOf(page, page.Registrations["usb"].State));
        Assert.Equal(new Rect(1078.0, 356.0, 74.0, 44.0), RectOf(page, page.Registrations["usb"].Button));
        Assert.Equal(new Rect(1078.0, 404.0, 74.0, 44.0), RectOf(page, page.Registrations["eye"].Button));
        Assert.Equal(new Rect(1032.0, 484.0, 120.0, 44.0), RectOf(page, page.ResetButton));
    }

    internal static void AssertFits(MainPage page)
    {
        page.PrepareLayout();
        Assert.Equal((Theme.WindowWidth, Theme.WindowHeight), (page.RenderSize.Width, page.RenderSize.Height));
        Check(page, page);
    }

    private static void Check(DependencyObject parent, MainPage page)
    {
        const double eps = 0.01;
        var parentBounds = parent == page
            ? new Rect(0, 0, Theme.WindowWidth, Theme.WindowHeight)
            : ((FrameworkElement)parent).TransformToAncestor(page)
                .TransformBounds(new Rect(0, 0, ((FrameworkElement)parent).RenderSize.Width,
                    ((FrameworkElement)parent).RenderSize.Height));
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Visibility: not Visibility.Visible }) continue;
            if (child is FrameworkElement element)
            {
                var bounds = element.TransformToAncestor(page).TransformBounds(
                    new Rect(0, 0, element.RenderSize.Width, element.RenderSize.Height));
                Assert.True(
                    bounds.Left >= parentBounds.Left - eps && bounds.Top >= parentBounds.Top - eps
                    && bounds.Right <= parentBounds.Right + eps && bounds.Bottom <= parentBounds.Bottom + eps,
                    $"{element.GetType().Name} {bounds} is outside {parent.GetType().Name} {parentBounds}");
            }
            Check(child, page);
        }
    }

    private static void AssertTextFits(MainPage page)
    {
        page.PrepareLayout();
        foreach (var label in Gui.Descendants<TextLabel>(page).Where(l => Gui.Shown(l, page) && l.Text.Length > 0))
        {
            var bold = label.Role switch
            {
                LabelStyle.Title or LabelStyle.Value or LabelStyle.Figure => true,
                LabelStyle.Muted => label.Over,
                _ => false,
            };
            var size = label.Role == LabelStyle.Figure ? 32 : 20;
            var room = label.RenderSize.Width - (label.Role == LabelStyle.Tag ? 12 : 0);
            var width = Theme.Width(label.Text, bold, size);
            Assert.True(width <= room + 0.75, $"{label.Role} '{label.Text}' needs {width:F1}, has {room:F1}");
        }
        foreach (var check in page.Checks.Where(c => Gui.Shown(c, page)))
            Assert.True(Theme.Width(check.Text) <= check.RenderSize.Width - 40 + 0.75, $"Check '{check.Text}'");
        foreach (var button in Gui.Descendants<Button>(page).Where(b => Gui.Shown(b, page)))
            Assert.True(Theme.Width(button.Text, button.Kind == ButtonKind.Danger) + 34 <= button.RenderSize.Width + 0.75,
                $"Button '{button.Text}'");
        foreach (var segments in page.AllSegments.Where(s => Gui.Shown(s, page)))
        {
            var cell = segments.RenderSize.Width / segments.Texts.Length;
            foreach (var text in segments.Texts)
                Assert.True(Theme.Width(text) <= cell + 0.75, $"Segment '{text}'");
        }
        if (Gui.Shown(page.Picker, page))
        {
            var picker = page.Picker;
            if (picker.Items.Count > 1)
            {
                var counter = $"{picker.SelectedIndex + 1}/{picker.Items.Count}";
                Assert.True(Theme.Px(counter) + 17 + 16 + 8 <= picker.RenderSize.Width, "CameraPicker counter");
            }
        }
    }

    private static Rect RectOf(MainPage page, FrameworkElement element) => Gui.Bounds(page, element);

    /// <summary>Text widths may differ by a pixel or two between PCs.</summary>
    private static void Near((double, double) expected, (double Left, double Top) actual, double tolerance = 2.0)
    {
        Assert.True(Math.Abs(expected.Item1 - actual.Left) <= tolerance && Math.Abs(expected.Item2 - actual.Top) <= tolerance,
            $"expected {expected}, got {actual}");
    }

    private static (double Right, double Top, double Height) RightTopHeight(MainPage page, FrameworkElement element)
    {
        var r = Gui.Bounds(page, element);
        return (r.Right, r.Top, r.Height);
    }

    private static (double Gap, double Height) GapAndHeight(MainPage page, FrameworkElement left, FrameworkElement right)
    {
        var a = Gui.Bounds(page, left);
        var b = Gui.Bounds(page, right);
        return (b.Left - a.Right, a.Height);
    }

    private static (double Left, double Top, double Height) LeftTopHeight(MainPage page, FrameworkElement element)
    {
        var r = Gui.Bounds(page, element);
        return (r.Left, r.Top, r.Height);
    }

    private static (double Left, double Top) LeftTop(MainPage page, FrameworkElement element)
    {
        var r = Gui.Bounds(page, element);
        return (r.Left, r.Top);
    }

    private static (double Right, double Top) RightTop(MainPage page, FrameworkElement element)
    {
        var r = Gui.Bounds(page, element);
        return (r.Right, r.Top);
    }
}
