namespace UsbSaverForBeyond;

/// <summary>Percentage of late frames over the last 30 s of cumulative compositor counters.</summary>
internal sealed class FrameDropWindow(double windowS = FrameDropWindow.WindowS)
{
    public const double WindowS = 30.0;

    private readonly LinkedList<(double Time, long Shown, long Late)> _samples = new();

    public double? Update(double now, long shown, long late)
    {
        if (_samples.Last is { } last && (shown < last.Value.Shown || late < last.Value.Late))
            _samples.Clear();  // a new scene app restarted the counters
        _samples.AddLast((now, shown, late));
        var cutoff = now - windowS;
        while (_samples.Count >= 2 && _samples.First!.Next!.Value.Time <= cutoff) _samples.RemoveFirst();
        var oldest = _samples.First!.Value;
        if (oldest.Time > cutoff) return null;
        var total = shown - oldest.Shown;
        return total <= 0 ? null : 100.0 * (late - oldest.Late) / total;
    }
}
