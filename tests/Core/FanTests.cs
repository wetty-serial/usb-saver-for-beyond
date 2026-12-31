namespace UsbSaverForBeyond.Tests;

public sealed class FanControllerTests
{
    private sealed class FakeFan : IFan
    {
        public int? Value; // null = the last command was not about the fan
        public readonly List<int> Sent = new();
        public bool Working = true;

        public int? Read() => Value;

        public bool Send(int percent)
        {
            Sent.Add(percent);
            if (Working) Value = percent;
            return Working;
        }
    }

    [Fact]
    public void Sends_only_when_the_target_changes()
    {
        var fan = new FakeFan();
        var control = new FanController(fan);
        var targets = new[] { 60, 60, 100, 100, 60 };
        for (var now = 0; now < targets.Length; now++) control.Update(targets[now], now);
        Assert.Equal(new[] { 60, 100, 60 }, fan.Sent);
    }

    [Fact]
    public void Failure_is_retried_after_five_seconds()
    {
        var fan = new FakeFan { Working = false };
        var control = new FanController(fan);
        foreach (var now in new[] { 0.0, 1, 4.9, 5, 9.9 }) control.Update(60, now);
        Assert.Equal(new[] { 60, 60 }, fan.Sent);
        fan.Working = true;
        control.Update(60, 10);
        control.Update(60, 20);
        Assert.Equal(new[] { 60, 60, 60 }, fan.Sent);
    }

    [Fact]
    public void Manual_change_is_respected_until_the_target_changes()
    {
        var fan = new FakeFan();
        var control = new FanController(fan);
        control.Update(60, 0);
        fan.Value = 85;
        control.Update(60, 1);
        control.Update(60, 60);
        Assert.Equal(new[] { 60 }, fan.Sent);
        Assert.Equal(85, control.Overridden);
        fan.Value = null; // a brightness command hides the fan value
        control.Update(60, 61);
        Assert.Equal(85, control.Overridden);
        control.Update(100, 62);
        Assert.Equal(new[] { 60, 100 }, fan.Sent);
        Assert.Null(control.Overridden);
    }

    [Fact]
    public void Override_ends_when_set_back()
    {
        var fan = new FakeFan();
        var control = new FanController(fan);
        control.Update(60, 0);
        fan.Value = 85;
        control.Update(60, 1);
        fan.Value = 60;
        control.Update(60, 2);
        Assert.Null(control.Overridden);
    }

    [Fact]
    public void Release_goes_back_to_the_usual_speed_once_and_can_start_again()
    {
        var fan = new FakeFan();
        var control = new FanController(fan);
        control.Update(100, 0);
        control.Release(() => 51);
        control.Release(() => 51);
        control.Update(100, 1);
        Assert.Equal(new[] { 100, 51, 100 }, fan.Sent);
    }

    [Fact]
    public void Release_does_not_touch_a_fan_owned_by_others()
    {
        var fan = new FakeFan();
        var control = new FanController(fan);
        control.Release(() => 51);
        control.Update(60, 0);
        fan.Value = 85;
        control.Update(60, 1);
        control.Release(() => 51);
        Assert.Equal(new[] { 60 }, fan.Sent);
    }
}
