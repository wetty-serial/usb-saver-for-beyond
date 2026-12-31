namespace UsbSaverForBeyond;

/// <summary>The set of cameras that are running or that a trial turns off.</summary>
[Flags]
internal enum CameraSet
{
    None = 0,
    Face = 1,
    Eye = 2,
}

internal static class CameraSets
{
    public static CameraSet Of(Camera camera) => camera == Camera.Face ? CameraSet.Face : CameraSet.Eye;

    public static bool Has(this CameraSet set, Camera camera) => (set & Of(camera)) != 0;

    public static CameraSet Running(Snapshot s) =>
        (s.FaceRunning ? CameraSet.Face : CameraSet.None) | (s.EyeRunning ? CameraSet.Eye : CameraSet.None);
}

/// <summary>Decides the fan speed and camera states from a snapshot. No I/O, no clock access.</summary>
internal sealed class Rules
{
    private const double ReleaseMarginC = 2.0;
    // The forecast counts only this close to the limit: a cold headset also warms up quickly.
    // A faster fan lowers the board by 2 to 4 degrees, so a smaller margin would make it go up and down.
    private const double ForecastMarginC = 4.0;
    private const double ForecastHoldS = 5 * 60;
    // Mute flips on a double click that is bound to something else, so follow it only when it lasts.
    private const double MuteHoldS = 1;
    private const double RetriggerWindowS = 30 * 60;
    private const double MaxWaitS = 40 * 60;
    // imu_loss / frame_drop are 30 s averages, so ignore them until the window holds only
    // samples taken after the cameras came back.
    private const double SettleS = 30;

    private bool _muted;
    private double? _muteChangedAt;
    private bool _alone;
    private double? _aloneSince;
    private double? _heatingSince; // null = no need for a faster fan
    private Reason? _cause; // why protection is active, null = inactive
    private double _protectedAt;
    private double? _releasedAt;
    private double _waitS;
    private CameraSet _trialCameras;

    public DropTrial Trial { get; } = new();

    /// <summary>Keeps only the timers that the rules need. `now` is monotonic seconds.</summary>
    public Decision Next(Snapshot s, Settings settings, double now)
    {
        UpdateTrial(s, settings, now);
        UpdateProtection(s, settings, now);
        UpdateAlone(s, settings, now);
        UpdateHeating(s, settings, now);
        var (fan, reason) = Fan(s, settings, now);
        return new Decision(fan, reason, DecideCamera(Camera.Face, settings),
            DecideCamera(Camera.Eye, settings), Trial.Cause);
    }

    private CameraDecision DecideCamera(Camera camera, Settings settings)
    {
        if (_cause is not null && settings.ProtectOff(camera)) return new(false, _cause.Value);
        var mode = settings.ModeOf(camera);
        if (mode != Mode.Auto) return new(mode == Mode.On, Reason.Manual);
        if (Trial.Testing && _trialCameras.Has(camera)) return new(false, Reason.Trial);
        if (_alone && settings.AloneOff(camera)) return new(false, Reason.Alone);
        return new(true, Reason.Normal);
    }

    private (int Percent, FanReason Reason) Fan(Snapshot s, Settings settings, double now)
    {
        UpdateMuted(s, now);
        if (settings.FanMode == FanMode.Manual) return ((int)settings.FanManual, FanReason.Manual);
        var micUnused =
            (settings.FanMuteEnabled && _muted)
            || (settings.FanMovingEnabled && s.Loading)
            || (settings.FanAfkEnabled && s.VrchatRunning && s.Afk is true)
            || (settings.FanClosedEnabled && !s.VrchatRunning);
        // Unlike the cameras, forget being alone while moving: people may be on the other side.
        var (fan, reason) =
            settings.FanAloneEnabled && _alone && !s.Loading ? ((int)settings.FanAlone, FanReason.Alone)
            : micUnused ? ((int)settings.FanBoost, FanReason.MicUnused)
            : ((int)settings.FanNormal, FanReason.Normal);
        if (_heatingSince is not null && settings.FanForecast > fan)
            return ((int)settings.FanForecast, FanReason.Forecast);
        return (fan, reason);
    }

    private void UpdateMuted(Snapshot s, double now)
    {
        var muted = s.VrchatRunning && s.Muted is true;
        if (muted == _muted) _muteChangedAt = null;
        else if (_muteChangedAt is null) _muteChangedAt = now;
        else if (now - _muteChangedAt.Value >= MuteHoldS)
        {
            _muted = muted;
            _muteChangedAt = null;
        }
    }

    private void UpdateAlone(Snapshot s, Settings settings, double now)
    {
        if (s.Loading && s.VrchatRunning)
        {
            _aloneSince = null; // keep the current state, restart the timer on arrival
            return;
        }
        if (!s.VrchatRunning || s.Others != 0)
        {
            _alone = false;
            _aloneSince = null;
            return;
        }
        _aloneSince ??= now;
        if (now - _aloneSince.Value >= settings.AloneDelayS) _alone = true;
    }

    private void UpdateHeating(Snapshot s, Settings settings, double now)
    {
        if (!settings.FanForecastEnabled || s.BoardTemp is not { } board)
        {
            _heatingSince = null;
            return;
        }
        var near = board > settings.TempLimitC - ForecastMarginC;
        if (_heatingSince is null)
        {
            if (near && Reached(Math.Max(board, s.ForecastTemp ?? 0), settings.TempLimitC))
                _heatingSince = now;
        }
        else if (!near && now - _heatingSince.Value >= ForecastHoldS)
        {
            _heatingSince = null;
        }
    }

    private void UpdateTrial(Snapshot s, Settings settings, double now)
    {
        if (s.Loading) Trial.NewWorld();
        var auto = CameraSet.None;
        if (settings.ModeOf(Camera.Face) == Mode.Auto && settings.ProtectOff(Camera.Face)) auto |= CameraSet.Face;
        if (settings.ModeOf(Camera.Eye) == Mode.Auto && settings.ProtectOff(Camera.Eye)) auto |= CameraSet.Eye;
        var possible = settings.DropEnabled && s.VrchatRunning && !s.Loading
                       && s.FrameDrop is not null && _cause is null;
        if (Trial.Testing)
        {
            if (!possible || (_trialCameras & ~auto) != CameraSet.None)
            {
                Trial.Cancel();
            }
            else
            {
                Trial.Update(s.FrameDrop!.Value, (_trialCameras & CameraSets.Running(s)) != CameraSet.None, now);
            }
            if (Trial.Cause == DropCause.Camera) StartProtection(Reason.FrameDrop, settings, now);
            else if (!Trial.Testing) _releasedAt = now;
        }
        else if (possible && Reached(s.FrameDrop, settings.DropLimit)
                 && (auto & CameraSets.Running(s)) != CameraSet.None
                 && Settled(now) && !IsProven(now) && Trial.CanStart(now))
        {
            _trialCameras = auto & CameraSets.Running(s);
            Trial.Start(s.FrameDrop!.Value, now);
        }
    }

    private bool Settled(double now)
    {
        return _releasedAt is not { } released || now - released >= SettleS;
    }

    /// <summary>The cameras were the cause a short time ago: no need for another trial.</summary>
    private bool IsProven(double now)
    {
        return Trial.Cause == DropCause.Camera && _releasedAt is { } released
               && now - released < RetriggerWindowS;
    }

    private void UpdateProtection(Snapshot s, Settings settings, double now)
    {
        if (_cause is null)
        {
            if (FindCause(s, settings, now) is { } cause) StartProtection(cause, settings, now);
        }
        else if (!Enabled(_cause.Value, settings))
        {
            _cause = null;
            _releasedAt = now;
        }
        else if (_cause == Reason.FrameDrop && now - _protectedAt >= DropTrial.TrialS
                 && Reached(s.FrameDrop, settings.DropLimit))
        {
            Trial.Refute(now);
            _cause = null;
            _releasedAt = now;
        }
        else if (now - _protectedAt >= _waitS && Cooled(s, settings))
        {
            _cause = null;
            _releasedAt = now;
        }
    }

    private Reason? FindCause(Snapshot s, Settings settings, double now)
    {
        if (settings.TempEnabled && Reached(s.BoardTemp, settings.TempLimitC)) return Reason.Temperature;
        if (!Settled(now)) return null;
        if (settings.LossEnabled && Reached(s.ImuLoss, settings.LossLimit)) return Reason.ImuLoss;
        if (settings.DropEnabled && IsProven(now) && Reached(s.FrameDrop, settings.DropLimit)) return Reason.FrameDrop;
        return null;
    }

    private void StartProtection(Reason cause, Settings settings, double now)
    {
        var bas = settings.ProtectWaitMin * 60;
        var again = _releasedAt is { } released && now - released < RetriggerWindowS;
        _waitS = again ? Math.Max(bas, Math.Min(_waitS * 2, MaxWaitS)) : bas;
        _cause = cause;
        _protectedAt = now;
    }

    private static bool Reached(double? value, double limit) => value is not null && value.Value >= limit;

    private static bool Cooled(Snapshot s, Settings settings)
    {
        if (!settings.TempEnabled || s.BoardTemp is not { } board) return true;
        return board <= settings.TempLimitC - ReleaseMarginC;
    }

    private static bool Enabled(Reason cause, Settings settings) => cause switch
    {
        Reason.Temperature => settings.TempEnabled,
        Reason.ImuLoss => settings.LossEnabled,
        Reason.FrameDrop => settings.DropEnabled,
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, null),
    };
}
