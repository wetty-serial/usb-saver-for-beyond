using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace UsbSaverForBeyond;

/// <summary>Board temperature from utility.log lines.</summary>
internal sealed partial class BoardTemp
{
    private const double TempMaxAgeS = 45; // written every 15 s
    private const double HistoryS = 600;
    private const double TrendS = 120; // long enough to smooth the steps of the sensor
    private const double ForecastS = 300; // a faster fan needs 2 to 5 minutes to show an effect

    private readonly List<(double At, double Celsius)> _samples = new(); // (time, temperature)

    public void Feed(string line, double now)
    {
        if (Temp().Match(line) is not { Success: true } match) return;
        _samples.Add((now, double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)));
        while (now - _samples[0].At > HistoryS) _samples.RemoveAt(0);
    }

    public double? Value(double now) =>
        _samples.Count > 0 && now - _samples[^1].At <= TempMaxAgeS ? _samples[^1].Celsius : null;

    /// <summary>(age in seconds, temperature), oldest first.</summary>
    public List<TempSample> History(double now)
    {
        var history = new List<TempSample>();
        foreach (var (at, celsius) in _samples)
            if (now - at <= HistoryS) history.Add(new TempSample(now - at, celsius));
        return history;
    }

    /// <summary>The temperature a few minutes ahead if the trend goes on, null without enough data.</summary>
    public double? Forecast(double now)
    {
        if (Value(now) is not { } value) return null;
        var recent = new List<(double At, double Celsius)> { _samples[^1] };
        for (var i = _samples.Count - 2; i >= 0; i--)
        {
            var sample = _samples[i];
            if (recent[^1].At - sample.At > TempMaxAgeS || _samples[^1].At - sample.At > TrendS)
                break; // the trend starts again after a gap
            recent.Add(sample);
        }
        if (recent[0].At - recent[^1].At < TrendS * 0.75) return null;
        return value + Slope(recent) * ForecastS;
    }

    private static double Slope(List<(double At, double Celsius)> points)
    {
        var meanAt = points.Average(p => p.At);
        var meanCelsius = points.Average(p => p.Celsius);
        double covariance = 0, variance = 0;
        foreach (var (at, celsius) in points)
        {
            covariance += (at - meanAt) * (celsius - meanCelsius);
            variance += (at - meanAt) * (at - meanAt);
        }
        return covariance / variance;
    }

    [GeneratedRegex("\"MainboardT\":(-?\\d+(?:\\.\\d+)?)")]
    private static partial Regex Temp();
}

/// <summary>The last lines of utility.log with their times on the clock of now.</summary>
internal static class PastLines
{
    private const double HistoryS = 600;
    private const long PastBytes = 16_384; // more than HistoryS of lines

    public static List<(string Line, double At)> Read(string path, double now)
    {
        string text;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(Math.Max(0, file.Length - PastBytes), SeekOrigin.Begin);
            using var rest = new MemoryStream();
            file.CopyTo(rest);
            text = Encoding.UTF8.GetString(rest.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        var today = DateTime.Now;
        var past = new List<(string Line, double At)>();
        foreach (var line in text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            if (line.Length < 14) continue;
            var date = $"{today.Year}-{line[..14]}";
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var at)) continue;
            if (at > today) at = at.AddYears(-1); // the log has no year
            var age = (today - at).TotalSeconds;
            if (age is >= 0 and <= HistoryS) past.Add((line, now - age));
        }
        return past;
    }
}

/// <summary>Averages the IMU sample loss of vrserver.txt over the last 30 seconds or a little more.</summary>
internal sealed partial class ImuLoss(string hmdSerial)
{
    private const double ImuRateHz = 1003.3; // measured on the Beyond 2e with no loss
    private const int WindowS = 30;
    private const double LossMaxAgeS = 90; // written every 10 to 60 s

    private readonly List<(int Seconds, int Samples)> _samples = new(); // (seconds, IMU samples)
    private double? _at;

    public void Feed(string line, double now)
    {
        var m = Imu().Match(line);
        if (!m.Success || m.Groups[1].Value != hmdSerial
            || int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) == 0) return;
        if (_at is { } at && now - at > LossMaxAgeS) _samples.Clear();
        _at = now;
        _samples.Add((int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)));
        while (Seconds() - _samples[0].Seconds >= WindowS) _samples.RemoveAt(0);
    }

    private int Seconds()
    {
        var seconds = 0;
        foreach (var (span, _) in _samples) seconds += span;
        return seconds;
    }

    /// <summary>Percent, or null while there is not enough recent data.</summary>
    public double? Value(double now)
    {
        if (_at is not { } at || now - at > LossMaxAgeS || Seconds() < WindowS) return null;
        var received = 0;
        foreach (var (_, count) in _samples) received += count;
        return Math.Max(0.0, 100 * (1 - (double)received / Seconds() / ImuRateHz));
    }

    [GeneratedRegex("lighthouse: .*?(LHR-\\w+): light diagnostics \\((\\d+) s\\).* (\\d+) IMU samples")]
    private static partial Regex Imu();
}
