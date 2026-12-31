using System.Windows.Media;

namespace UsbSaverForBeyond.Tests;

public sealed class ChartTests
{
    [Fact]
    public void Runs_split_where_the_headset_was_off()
    {
        var temps = new[]
        {
            new TempSample(180, 60), new TempSample(165, 61), new TempSample(110, 62), new TempSample(105, 63),
        };
        var runs = TempChart.Runs(temps);
        Assert.Equal(2, runs.Count);
        Assert.Equal(new double[] { 180, 165 }, runs[0].Select(t => t.Age));
        Assert.Equal(new double[] { 110, 105 }, runs[1].Select(t => t.Age));
        Assert.Empty(TempChart.Runs([]));

        // 45 s between samples still belongs to one run; more splits it.
        var gap = TempChart.Runs([new TempSample(101, 60), new TempSample(55, 61), new TempSample(54, 62)]);
        Assert.Equal(2, gap.Count);
        Assert.Equal(2, gap[1].Count);
        var noGap = TempChart.Runs([new TempSample(100, 60), new TempSample(55, 61)]);
        Assert.Single(noGap);
    }

    [StaFact]
    public void Chart_draws_the_curve_the_future_and_the_limit()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Talking());
        var pixels = Gui.Pixels(page);
        var chart = Gui.Bounds(page, page.Chart);
        Assert.Equal(new System.Windows.Rect(48, 76, 392, 118), chart);

        Color At(double x, double y)
        {
            var i = ((int)Math.Round(chart.Y + y) * 1200 + (int)Math.Round(chart.X + x)) * 4;
            return Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
        }

        // Future area right of now (x = 392 * 600 / 900 = 261.3) is #333333; the past is the card #292929.
        Assert.Equal(Theme.Future, At(300, 60));
        Assert.Equal(Theme.Card, At(240, 60));

        // The limit line (75 C, y = 92 * (84 - 75) / 29 = 28.55) crosses the whole chart.
        var warning = 0;
        for (var x = 0; x < 392; x++)
        {
            var c = At(x, 28);
            if (c.R > 230 && c.G is > 115 and < 145 && c.B is > 50 and < 80) warning++;
        }
        Assert.True(warning > 380, $"limit line pixels: {warning}");

        var accent = 0;
        var white = 0;
        for (var y = 0; y < 92; y++)
        {
            for (var x = 0; x < 392; x++)
            {
                var c = At(x, y);
                if (c == Theme.Accent) accent++;
                if (c == Theme.Text) white++;
            }
        }
        Assert.True(accent > 100, $"accent pixels: {accent}");
        Assert.True(white > 20, $"last point pixels: {white}");
    }

    [StaFact]
    public void Chart_without_temps_still_shows_the_scale_and_the_limit()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Unregistered());
        var pixels = Gui.Pixels(page);
        var chart = Gui.Bounds(page, page.Chart);
        Color At(double x, double y)
        {
            var i = ((int)Math.Round(chart.Y + y) * 1200 + (int)Math.Round(chart.X + x)) * 4;
            return Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
        }
        // No future fill: the whole plot is the card colour.
        Assert.Equal(Theme.Card, At(300, 60));
        // Limit line at 75 C with limit 75 and no data: low 55, high 84 -> same y as above.
        var warning = 0;
        for (var x = 0; x < 392; x++)
        {
            var c = At(x, 28);
            if (c.R > 230 && c.G is > 115 and < 145 && c.B is > 50 and < 80) warning++;
        }
        Assert.True(warning > 380, $"limit line pixels: {warning}");
    }
}
