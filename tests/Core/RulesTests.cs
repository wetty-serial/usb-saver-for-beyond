namespace UsbSaverForBeyond.Tests;

public sealed class RulesTests
{
    private static readonly Snapshot InWorld = new()
    {
        VrchatRunning = true,
        Muted = false,
        Others = 1,
        BoardTemp = 70.0,
        ImuLoss = 0.0,
    };

    private static readonly Snapshot Alone = InWorld with { Others = 0 };
    private static readonly Snapshot Lossy = InWorld with { ImuLoss = 8.0 };
    private static readonly Snapshot Heating = InWorld with { BoardTemp = 72.0, ForecastTemp = 75.0 };

    [Theory]
    [InlineData(true, 100)]
    [InlineData(false, 60)]
    [InlineData(null, 60)]
    public void Fan_follows_mute(bool? muted, int fan)
    {
        var rules = new Rules();
        var s = InWorld with { Muted = muted };
        Assert.Equal(60, rules.Next(s, new Settings(), 0).FanPercent);
        Assert.Equal(fan, rules.Next(s, new Settings(), 1).FanPercent);
        var unmuted = InWorld with { Muted = false };
        Assert.Equal(fan, rules.Next(unmuted, new Settings(), 2).FanPercent); // both directions wait
        Assert.Equal(60, rules.Next(unmuted, new Settings(), 3).FanPercent);
    }

    [Fact]
    public void Fan_when_vrchat_is_closed()
    {
        var closed = new Snapshot { VrchatRunning = false, Muted = true };
        Assert.Equal(100, new Rules().Next(closed, new Settings(), 0).FanPercent);
        Assert.Equal(60, new Rules().Next(closed, new Settings { FanClosedEnabled = false }, 0).FanPercent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fan_is_boosted_when_the_microphone_is_not_needed(bool loading)
    {
        var s = loading ? InWorld with { Loading = true, Others = null } : InWorld with { Afk = true };
        var off = loading ? new Settings { FanMovingEnabled = false } : new Settings { FanAfkEnabled = false };
        Assert.Equal(100, new Rules().Next(s, new Settings(), 0).FanPercent);
        Assert.Equal(60, new Rules().Next(s, off, 0).FanPercent);
    }

    [Fact]
    public void Double_click_on_mute_is_ignored_while_muted()
    {
        var rules = new Rules();
        var muted = InWorld with { Muted = true };
        rules.Next(muted, new Settings(), 0);
        rules.Next(muted, new Settings(), 1);
        var fans = new (Snapshot S, double T)[] { (InWorld, 5), (muted, 5.3), (muted, 9) }
            .Select(step => rules.Next(step.S, new Settings(), step.T).FanPercent).ToArray();
        Assert.Equal(new[] { 100, 100, 100 }, fans);
    }

    [Fact]
    public void Manual_fan_wins_over_everything()
    {
        var st = new Settings { FanMode = FanMode.Manual, FanManual = 45 };
        var s = InWorld with { Muted = true };
        var rules = new Rules();
        Assert.Equal(new[] { 45, 45 }, new[] { 0.0, 5.0 }.Select(t => rules.Next(s, st, t).FanPercent).ToArray());
    }

    [Fact]
    public void Fan_is_boosted_while_alone_even_when_unmuted()
    {
        var rules = new Rules();
        var st = new Settings { FanAlone = 90, AloneFace = false, AloneEye = false };
        Assert.Equal(60, rules.Next(Alone, st, 0).FanPercent);
        var d = rules.Next(Alone, st, 30);
        Assert.Equal((90, true), (d.FanPercent, d.Face.On));
        Assert.Equal(60, rules.Next(InWorld, st, 31).FanPercent);
    }

    [Fact]
    public void Alone_boost_stops_while_loading()
    {
        var rules = new Rules();
        var st = new Settings { FanMovingEnabled = false };
        rules.Next(Alone, st, 0);
        Assert.Equal(100, rules.Next(Alone, st, 30).FanPercent);
        var d = rules.Next(Alone with { Others = null, Loading = true }, st, 31);
        Assert.Equal((60, false), (d.FanPercent, d.Face.On));
    }

    [Fact]
    public void Mute_and_alone_boosts_are_independent()
    {
        var mutedAlone = Alone with { Muted = true };
        var rules = new Rules();
        var st = new Settings { FanAloneEnabled = false, FanBoost = 80 };
        rules.Next(mutedAlone, st, 0);
        Assert.Equal(80, rules.Next(mutedAlone, st, 30).FanPercent);
        st = new Settings { FanMuteEnabled = false, FanAlone = 90 };
        Assert.Equal(90, rules.Next(mutedAlone, st, 31).FanPercent);
        Assert.Equal(60, rules.Next(InWorld with { Muted = true }, st, 32).FanPercent);
    }

    [Fact]
    public void Rapid_mute_toggle_does_not_reach_the_fan()
    {
        var rules = new Rules();
        var fans = new[] { true, false, true, false, true }
            .Select((muted, i) => rules.Next(InWorld with { Muted = muted }, new Settings(), i / 10.0).FanPercent)
            .ToArray();
        Assert.Equal(new[] { 60, 60, 60, 60, 60 }, fans);
        Assert.Equal(100, rules.Next(InWorld with { Muted = true }, new Settings(), 1.5).FanPercent);
    }

    [Fact]
    public void Alone_turns_cameras_off_after_delay_and_on_at_once()
    {
        var rules = new Rules();
        var st = new Settings();
        Assert.True(rules.Next(Alone, st, 0).Face.On);
        Assert.True(rules.Next(Alone, st, 29).Face.On);
        var off = rules.Next(Alone, st, 30);
        Assert.Equal((false, false, Reason.Alone), (off.Face.On, off.Eye.On, off.Face.Reason));
        Assert.True(rules.Next(InWorld, st, 30).Face.On);
    }

    [Fact]
    public void Alone_only_affects_selected_cameras()
    {
        var rules = new Rules();
        var st = new Settings { AloneFace = false, AloneEye = true };
        rules.Next(Alone, st, 0);
        var d = rules.Next(Alone, st, 30);
        Assert.True(d.Face.On);
        Assert.False(d.Eye.On);
    }

    [Fact]
    public void Someone_passing_by_restarts_the_delay()
    {
        var rules = new Rules();
        var st = new Settings();
        rules.Next(Alone, st, 0);
        rules.Next(InWorld, st, 20);
        rules.Next(Alone, st, 25);
        Assert.True(rules.Next(Alone, st, 54).Face.On);
        Assert.False(rules.Next(Alone, st, 55).Face.On);
    }

    [Fact]
    public void Unknown_count_or_closed_vrchat_keeps_cameras_on()
    {
        var rules = new Rules();
        var st = new Settings();
        rules.Next(Alone, st, 0);
        Assert.False(rules.Next(Alone, st, 30).Face.On);
        Assert.True(rules.Next(Alone with { Others = null }, st, 31).Face.On);
        rules.Next(Alone, st, 32);
        Assert.False(rules.Next(Alone, st, 62).Face.On);
        Assert.True(rules.Next(Alone with { VrchatRunning = false }, st, 63).Face.On);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Loading_keeps_previous_state(bool alone)
    {
        var before = alone ? Alone : InWorld;
        var rules = new Rules();
        var st = new Settings();
        rules.Next(before, st, 0);
        var held = rules.Next(before, st, 30).Face.On;
        var loading = before with { Others = null, Loading = true };
        Assert.Equal(held, rules.Next(loading, st, 31).Face.On);
        Assert.Equal(held, rules.Next(loading, st, 300).Face.On);
    }

    [Fact]
    public void Loading_time_does_not_count_as_alone()
    {
        var rules = new Rules();
        var st = new Settings();
        rules.Next(Alone, st, 0);
        rules.Next(Alone with { Others = null, Loading = true }, st, 10);
        Assert.True(rules.Next(Alone, st, 35).Face.On);
        Assert.False(rules.Next(Alone, st, 65).Face.On);
    }

    [Fact]
    public void Protection_waits_for_time_and_temperature()
    {
        var rules = new Rules();
        var st = new Settings { ProtectFace = true, ProtectEye = true };
        var off = rules.Next(Lossy, st, 0);
        Assert.Equal((false, false, Reason.ImuLoss), (off.Face.On, off.Eye.On, off.Face.Reason));
        var warm = InWorld with { BoardTemp = 73.1 };
        var cool = InWorld with { BoardTemp = 73.0 };
        Assert.False(rules.Next(cool, st, 299).Face.On);
        Assert.False(rules.Next(warm, st, 300).Face.On);
        Assert.True(rules.Next(cool, st, 301).Face.On);
    }

    [Fact]
    public void Temperature_triggers_at_limit_and_only_selected_camera()
    {
        var st = new Settings();
        Assert.True(new Rules().Next(InWorld with { BoardTemp = 74.9 }, st, 0).Face.On);
        var d = new Rules().Next(InWorld with { BoardTemp = 75.0 }, st, 0);
        Assert.Equal((false, Reason.Temperature, true), (d.Face.On, d.Face.Reason, d.Eye.On));
    }

    [Fact]
    public void Unknown_sensors_do_not_trigger_or_block_release()
    {
        var blind = new Snapshot { VrchatRunning = true, Others = 1 };
        var rules = new Rules();
        var st = new Settings();
        Assert.True(rules.Next(blind, st, 0).Face.On);
        rules.Next(Lossy, st, 1);
        Assert.False(rules.Next(blind, st, 300).Face.On);
        Assert.True(rules.Next(blind, st, 301).Face.On);
    }

    [Fact]
    public void Retrigger_doubles_the_wait_up_to_forty_minutes()
    {
        var rules = new Rules();
        var st = new Settings();
        var now = 0.0;
        foreach (var minutes in new[] { 5, 10, 20, 40, 40 })
        {
            Assert.False(rules.Next(Lossy, st, now).Face.On);
            Assert.False(rules.Next(InWorld, st, now + minutes * 60 - 1).Face.On);
            Assert.True(rules.Next(InWorld, st, now + minutes * 60).Face.On);
            now += minutes * 60 + 60;
        }
    }

    [Fact]
    public void Wait_returns_to_base_after_thirty_quiet_minutes()
    {
        var rules = new Rules();
        var st = new Settings();
        rules.Next(Lossy, st, 0);
        Assert.True(rules.Next(InWorld, st, 300).Face.On);
        Assert.False(rules.Next(Lossy, st, 300 + 1800).Face.On);
        Assert.True(rules.Next(InWorld, st, 300 + 1800 + 300).Face.On);
    }

    [Fact]
    public void Stale_average_right_after_release_is_ignored()
    {
        var rules = new Rules();
        var st = new Settings();
        rules.Next(Lossy, st, 0);
        Assert.True(rules.Next(Lossy, st, 300).Face.On);
        Assert.True(rules.Next(Lossy, st, 329).Face.On);
        Assert.False(rules.Next(Lossy, st, 330).Face.On);
    }

    /// <summary>Run every second with cameras that obey at once. offDrop and onDrop: the drops in each case.</summary>
    private static List<(bool On, DropCause Cause)> Drops(Rules rules, int start, int end, double offDrop,
        double onDrop = 60.0, Settings? st = null)
    {
        st ??= new Settings();
        var log = new List<(bool On, DropCause Cause)>();
        for (var now = start; now < end; now++)
        {
            var on = log.Count == 0 || log[^1].On
                ? rules.Next(InWorld with { FrameDrop = onDrop, FaceRunning = true, EyeRunning = true }, st, now).Face.On
                : rules.Next(InWorld with { FrameDrop = offDrop, EyeRunning = true }, st, now).Face.On;
            log.Add((on, rules.Trial.Cause));
        }
        return log;
    }

    [Fact]
    public void Drops_that_stop_twice_with_the_camera_off_are_caused_by_it()
    {
        var rules = new Rules();
        var log = Drops(rules, 0, 200, offDrop: 5.0);
        Assert.False(log[0].On);
        Assert.Equal(DropCause.Testing, log[0].Cause);
        Assert.Equal((true, DropCause.Suspected), log[45]); // back on after the first success
        Assert.Equal((true, DropCause.Suspected), log[60]); // the average still holds old frames
        Assert.Equal((false, DropCause.Camera), log[199]);
        var d = rules.Next(InWorld with { FrameDrop = 5.0 }, new Settings(), 200);
        Assert.Equal((Reason.FrameDrop, DropCause.Camera), (d.Face.Reason, d.DropCause));
    }

    [Fact]
    public void Drops_that_go_on_are_not_the_cameras_fault()
    {
        var rules = new Rules();
        var log = Drops(rules, 0, 1700, offDrop: 50.0);
        Assert.Equal((true, DropCause.Other), log[45]);
        Assert.All(log.Skip(45), entry => Assert.True(entry.On)); // no trial again for a while
        Assert.Contains(Drops(rules, 1700, (int)DropTrial.RetryS + 100, offDrop: 50.0), entry => !entry.On);
    }

    [Fact]
    public void A_proven_camera_goes_off_at_once_next_time_but_can_be_cleared()
    {
        var rules = new Rules();
        var st = new Settings();
        Drops(rules, 0, 200, offDrop: 5.0);
        Assert.True(rules.Next(InWorld with { FrameDrop = 5.0 }, st, 500).Face.On);
        var back = InWorld with { FrameDrop = 60.0, FaceRunning = true, EyeRunning = true };
        var d = rules.Next(back, st, 540);
        Assert.Equal((false, Reason.FrameDrop), (d.Face.On, d.Face.Reason));
        d = rules.Next(InWorld with { FrameDrop = 60.0 }, st, 580); // off, and still dropping
        Assert.Equal((true, DropCause.Other), (d.Face.On, d.DropCause));
    }

    [Fact]
    public void A_trial_ends_when_the_world_changes_or_the_camera_is_chosen_by_hand()
    {
        var dropping = InWorld with { FrameDrop = 60.0, FaceRunning = true, EyeRunning = true };
        var cases = new (Snapshot Change, Settings Settings)[]
        {
            (dropping with { Loading = true }, new Settings()),
            (dropping, new Settings { FaceMode = Mode.On }),
            (dropping, new Settings { DropEnabled = false }),
            (dropping with { FrameDrop = null }, new Settings()),
        };
        foreach (var (change, st) in cases)
        {
            var rules = new Rules();
            Assert.Equal(Reason.Trial, rules.Next(dropping, new Settings(), 0).Face.Reason);
            Assert.True(rules.Next(change, st, 5).Face.On);
            Assert.Equal(DropCause.Unknown, rules.Trial.Cause);
        }
    }

    [Fact]
    public void No_trial_without_a_running_camera_that_can_go_off()
    {
        var dropping = InWorld with { FrameDrop = 60.0, FaceRunning = true, EyeRunning = true };
        Assert.True(new Rules().Next(dropping with { FaceRunning = false, EyeRunning = false }, new Settings(), 0).Face.On);
        Assert.True(new Rules().Next(dropping, new Settings { FaceMode = Mode.On }, 0).Face.On);
        Assert.True(new Rules().Next(dropping, new Settings { ProtectFace = false }, 0).Face.On);
        var rules = new Rules();
        rules.Next(dropping, new Settings(), 0);
        Assert.True(rules.Next(dropping, new Settings(), 15).Face.On); // it ignores the command
        Assert.True(rules.Next(dropping, new Settings(), 100).Face.On);
    }

    [Fact]
    public void Unchecking_the_cause_releases_at_once()
    {
        var rules = new Rules();
        rules.Next(Lossy, new Settings(), 0);
        Assert.False(rules.Next(Lossy, new Settings { TempEnabled = false }, 1).Face.On);
        Assert.True(rules.Next(Lossy, new Settings { LossEnabled = false }, 2).Face.On);
    }

    [Fact]
    public void Priority_protection_over_manual_over_alone()
    {
        var manualOn = new Settings { FaceMode = Mode.On };
        var rules = new Rules();
        rules.Next(Alone, manualOn, 0);
        var d = rules.Next(Alone, manualOn, 30);
        Assert.Equal((true, Reason.Manual, false), (d.Face.On, d.Face.Reason, d.Eye.On));
        Assert.False(rules.Next(Lossy with { Others = 0 }, manualOn, 31).Face.On);
        Assert.False(new Rules().Next(InWorld, new Settings { EyeMode = Mode.Off }, 0).Eye.On);
    }

    [Fact]
    public void Protection_works_without_vrchat()
    {
        var hot = new Snapshot { VrchatRunning = false, BoardTemp = 80.0 };
        Assert.False(new Rules().Next(hot, new Settings(), 0).Face.On);
    }

    [Fact]
    public void Fan_is_raised_before_the_board_gets_hot()
    {
        var d = new Rules().Next(Heating, new Settings(), 0);
        Assert.Equal((80, FanReason.Forecast, true), (d.FanPercent, d.FanReason, d.Face.On));
        Assert.Equal(60, new Rules().Next(Heating with { ForecastTemp = 74.9 }, new Settings(), 0).FanPercent);
        var warmingUp = Heating with { BoardTemp = 50.0 };
        Assert.Equal(60, new Rules().Next(warmingUp, new Settings(), 0).FanPercent);
        Assert.Equal(60, new Rules().Next(Heating, new Settings { FanForecastEnabled = false }, 0).FanPercent);
    }

    [Fact]
    public void Forecast_never_lowers_the_fan_or_beats_manual()
    {
        var closed = Heating with { VrchatRunning = false };
        var d = new Rules().Next(closed, new Settings(), 0);
        Assert.Equal((100, FanReason.MicUnused), (d.FanPercent, d.FanReason));
        Assert.Equal(45, new Rules().Next(Heating, new Settings { FanMode = FanMode.Manual, FanManual = 45 }, 0).FanPercent);
    }

    [Fact]
    public void Forecast_boost_ends_after_five_minutes_and_four_degrees()
    {
        var rules = new Rules();
        var st = new Settings();
        rules.Next(Heating, st, 0);
        var warm = InWorld with { BoardTemp = 71.1 };
        var cool = InWorld with { BoardTemp = 71.0 };
        var fans = new (Snapshot S, double T)[] { (cool, 299), (warm, 300), (cool, 301) }
            .Select(step => rules.Next(step.S, st, step.T).FanPercent).ToArray();
        Assert.Equal(new[] { 80, 80, 60 }, fans);
    }

    [Fact]
    public void Forecast_boost_ends_when_the_temperature_is_unknown()
    {
        var rules = new Rules();
        rules.Next(Heating, new Settings(), 0);
        Assert.Equal(60, rules.Next(InWorld with { BoardTemp = null }, new Settings(), 1).FanPercent);
    }
}
