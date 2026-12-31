namespace UsbSaverForBeyond;

/// <summary>
/// Finds out whether the cameras cause dropped frames: turn them off for a moment and compare.
/// A single comparison proves little, because the view and the people around change as well. So the
/// cameras come back after the first time it helped, and only a second success counts as proof.
/// </summary>
internal sealed class DropTrial
{
    public const double TrialS = 40; // the 30 s average must hold nothing from before the cameras were off
    public const double SwitchS = 15; // a camera that is still on after this cannot be switched
    public const double Helped = 0.5; // at most this share of the drops is left
    public const double ProofWindowS = 60 * 60; // between the two successes
    public const double RetryS = 30 * 60, MaxRetryS = 60 * 60; // after a trial that did not help

    public DropCause Cause { get; private set; } = DropCause.Unknown;
    public double Before { get; private set; }
    public double After { get; private set; }
    private double _startedAt;
    private double? _offAt;
    private double? _helpedAt;
    private double _retryAt;
    private double _retryS;

    public bool Testing => Cause == DropCause.Testing;

    public bool CanStart(double now) => !Testing && now >= _retryAt;

    public void Start(double drop, double now)
    {
        Cause = DropCause.Testing;
        Before = drop;
        _startedAt = now;
        _offAt = null;
    }

    public void Update(double drop, bool stillOn, double now)
    {
        if (stillOn)
        {
            if (now - _startedAt >= SwitchS)
            {
                Cancel();
                _retryAt = now + RetryS;
            }
            return;
        }
        _offAt ??= now;
        if (now - _offAt < TrialS) return;
        After = drop;
        if (drop > Before * Helped)
        {
            Refute(now);
        }
        else if (_helpedAt is { } helpedAt && now - helpedAt <= ProofWindowS)
        {
            Cause = DropCause.Camera;
            _helpedAt = now;
            _retryS = 0;
        }
        else
        {
            Cause = DropCause.Suspected;
            _helpedAt = now;
        }
    }

    /// <summary>The situation changed, so the comparison would say nothing.</summary>
    public void Cancel() => Cause = _helpedAt is null ? DropCause.Unknown : DropCause.Suspected;

    /// <summary>Frames drop although the cameras are off.</summary>
    public void Refute(double now)
    {
        Cause = DropCause.Other;
        _helpedAt = null;
        _retryS = Math.Min(Math.Max(RetryS, _retryS * 2), MaxRetryS);
        _retryAt = now + _retryS;
    }

    public void NewWorld()
    {
        if (Cause == DropCause.Other) Cause = DropCause.Unknown;
    }
}
