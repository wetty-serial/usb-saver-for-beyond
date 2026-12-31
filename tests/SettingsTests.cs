using System.IO;

namespace UsbSaverForBeyond.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"bc-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Reads_a_settings_file()
    {
        File.WriteAllText(_path, """
            {"fan_mode": "manual", "fan_manual": 45, "alone_delay_s": 60, "alone_cameras": ["eye"], "temp_limit_c": 70,
             "loss_limit": 8.0, "drop_enabled": false, "protect_cameras": ["face", "eye"], "face_mode": "off",
             "steamvr_autostart": false, "face_camera": "1234:5678", "fan_yield_to_oyasumi": true}
            """);
        var s = Settings.Load(_path);
        Assert.Equal((FanMode.Manual, 45, 60, 70, 8), (s.FanMode, s.FanManual, s.AloneDelayS, s.TempLimitC, s.LossLimit));
        Assert.Equal((false, true, true, true), (s.AloneFace, s.AloneEye, s.ProtectFace, s.ProtectEye));
        Assert.Equal((false, Mode.Off, false, "1234:5678"), (s.DropEnabled, s.FaceMode, s.SteamVrAutostart, s.FaceCamera));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"fan_mode": "x", "fan_manual": "60", "loss_enabled": 1, "alone_cameras": 3, "face_camera": null}""")]
    public void Broken_values_keep_their_defaults(string text)
    {
        File.WriteAllText(_path, text);
        Assert.Equivalent(new Settings(), Settings.Load(_path), strict: true);
        Assert.Equivalent(new Settings(), Settings.Load(_path + ".missing"), strict: true);
    }

    [Fact]
    public void Numbers_are_clamped_and_everything_survives_saving()
    {
        File.WriteAllText(_path, """{"fan_normal": 5, "fan_boost": 500}""");
        var s = Settings.Load(_path);
        Assert.Equal((40, 100), (s.FanNormal, s.FanBoost));
        s.EyeMode = Mode.On;
        s.AloneFace = false;
        s.StartInTray = true;
        s.Save(_path);
        Assert.Equivalent(s, Settings.Load(_path), strict: true);
        s.Reset();
        Assert.Equivalent(new Settings(), s, strict: true);
    }
}
