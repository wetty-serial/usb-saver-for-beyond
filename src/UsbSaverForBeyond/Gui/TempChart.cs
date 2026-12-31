using System.Windows;
using System.Windows.Media;

namespace UsbSaverForBeyond;

/// <summary>The board temperature of the last minutes and where it is heading.</summary>
internal sealed class TempChart : FrameworkElement
{
    private const double Plot = 92, Axis = 26; // heights of the curve and of the time labels
    private const double TempMaxAgeS = 45, HistoryS = 600, ForecastS = 300;
    private const double SpanAboveLimitC = 9, SpanBelowLimitC = 20;

    private IReadOnlyList<TempSample> _temps = [];
    private double? _forecast;
    private double _limit;

    public void Show(IReadOnlyList<TempSample> temps, double? forecast, double limit)
    {
        _temps = temps;
        _forecast = forecast;
        _limit = limit;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, Plot + Axis);

    /// <summary>Splits where the headset was off, so that no line crosses the gap.</summary>
    internal static List<List<TempSample>> Runs(IReadOnlyList<TempSample> temps)
    {
        var runs = new List<List<TempSample>>();
        foreach (var sample in temps)
        {
            if (runs.Count > 0 && runs[^1][^1].Age - sample.Age <= TempMaxAgeS) runs[^1].Add(sample);
            else runs.Add([sample]);
        }
        return runs;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var values = new List<double>();
        foreach (var sample in _temps) values.Add(sample.Celsius);
        if (_forecast is { } forecast) values.Add(forecast);
        var low = _limit - SpanBelowLimitC;
        var high = _limit + SpanAboveLimitC;
        foreach (var value in values)
        {
            low = Math.Min(low, value - 2);
            high = Math.Max(high, value + 2);
        }
        var width = RenderSize.Width;
        var height = Plot;
        if (high <= low) high = low + 1; // keeps the mapping finite if a limit is odd

        Point Point(double age, double value) => new(
            width * (HistoryS - age) / (HistoryS + ForecastS),
            height * (high - value) / (high - low));

        var nowX = Point(0, low).X;
        if (_temps.Count > 0)
            dc.DrawRectangle(Theme.Brush(Theme.Future), null, new Rect(nowX, 0, Math.Max(0, width - nowX), height));

        var axis = new Rect(0, height, width, Axis);
        Theme.DrawText(dc, Words.T($"{HistoryS / 60}分前", $"{HistoryS / 60} min ago"), axis, HAlign.Left, VAlign.Center, Theme.Text3);
        Theme.DrawText(dc, Words.T("現在", "Now"), new Rect(nowX - 40, height, 80, Axis), HAlign.Center, VAlign.Center, Theme.Text3);
        Theme.DrawText(dc, Words.T($"{ForecastS / 60}分後", $"+{ForecastS / 60} min"), axis, HAlign.Right, VAlign.Center, Theme.Text3);

        var limitY = Point(0, _limit).Y;
        dc.DrawLine(Theme.Pen(Theme.Warning, 2), new Point(0, limitY), new Point(width, limitY));
        Theme.DrawText(dc, Words.T("上限", "Limit") + $" {_limit.ToString("G", System.Globalization.CultureInfo.InvariantCulture)}℃",
            new Rect(0, limitY - 28, nowX, 26), HAlign.Left, VAlign.Bottom, Theme.Warning);

        var curve = Theme.Pen(Theme.Accent, 3, round: true);
        foreach (var run in Runs(_temps))
        {
            if (run.Count < 2) continue;
            var geometry = new StreamGeometry();
            using (var c = geometry.Open())
            {
                c.BeginFigure(Point(run[0].Age, run[0].Celsius), false, false);
                c.PolyLineTo(run.Skip(1).Select(s => Point(s.Age, s.Celsius)).ToList(), true, true);
            }
            dc.DrawGeometry(null, curve, geometry);
        }

        if (_temps.Count > 0 && _temps[^1].Age <= TempMaxAgeS)
        {
            var last = _temps[^1];
            var at = Point(last.Age, last.Celsius);
            if (_forecast is { } f)
            {
                var pen = Theme.Pen(f >= _limit ? Theme.Warning : Theme.Accent, 3);
                pen.DashStyle = new DashStyle([1, 3], 0);
                dc.DrawLine(pen, at, Point(-ForecastS, f));
            }
            dc.DrawEllipse(Theme.Brush(Theme.Text), null, at, 5, 5);
        }
    }
}
