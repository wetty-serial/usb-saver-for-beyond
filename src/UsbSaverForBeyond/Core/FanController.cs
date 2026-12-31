namespace UsbSaverForBeyond;

/// <summary>Decides when to send the fan speed. Overridden is the speed another app has set since, if any.</summary>
internal sealed class FanController(IFan fan)
{
    private const double RetryS = 5.0;

    public int? Overridden { get; private set; }
    private int? _target;
    private int? _sent;
    private double? _sendAt;

    /// <summary>Call every second and on changes.</summary>
    public void Update(int target, double now)
    {
        if (target != _target)
        {
            _target = target;
            Overridden = null;
            _sendAt = now;
        }
        if (_sendAt is null) DetectOverride();
        else if (now >= _sendAt.Value) Send(target, now);
    }

    private void Send(int target, double now)
    {
        Overridden = null;
        if (fan.Send(target))
        {
            _sent = target;
            _sendAt = null;
        }
        else
        {
            _sendAt = now + RetryS;
        }
    }

    /// <summary>Respect the change of another app, such as OyasumiVR, until our own target changes.</summary>
    private void DetectOverride()
    {
        if (fan.Read() is { } value) Overridden = value != _sent ? value : null;
    }

    /// <summary>Go back to the usual speed, unless someone else has the fan already. Does nothing when repeated.</summary>
    public void Release(Func<int> usual)
    {
        if (_sent is not null && Overridden is null) fan.Send(usual());
        _target = null;
        _sent = null;
        _sendAt = null;
        Overridden = null;
    }
}
