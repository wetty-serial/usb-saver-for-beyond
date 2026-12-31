using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

public sealed class UninstallTests : IDisposable
{
    private readonly string _localAppData = Path.Combine(Path.GetTempPath(), $"bc-uninstall-{Guid.NewGuid():N}");
    private readonly string _bin;
    private readonly string _settings;

    public UninstallTests()
    {
        var driver = Path.Combine(_localAppData, "library", "Bigscreen Beyond Driver");
        _bin = Path.Combine(driver, "bin");
        Directory.CreateDirectory(_bin);
        File.WriteAllText(Path.Combine(_bin, "BeyondHID.exe"), "");
        Directory.CreateDirectory(Path.Combine(_localAppData, "openvr"));
        File.WriteAllText(Path.Combine(_localAppData, "openvr", "openvrpaths.vrpath"),
            JsonSerializer.Serialize(new { external_drivers = new[] { driver } }));
        _settings = Path.Combine(_bin, "beyond_settings.json");
        File.WriteAllText(_settings, """{"eyetracking":{"et_selected_apps":[]}}""");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_localAppData, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort for a temporary folder.
        }
    }

    private sealed class FakeUsbSwitch : IUsbSwitch
    {
        public bool InstalledResult { get; init; }
        public bool UninstallResult { get; init; }
        public bool Disposed { get; private set; }
        public int UninstallCalls { get; private set; }

        public bool Installed() => InstalledResult;

        public bool Install() => throw new NotSupportedException();

        public bool Uninstall()
        {
            UninstallCalls++;
            return UninstallResult;
        }

        public void Request(string usbId, bool on)
        {
        }

        public CameraState State(string usbId) => CameraState.On;

        public bool HasLeftovers() => false;

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Removes_everything_and_returns_zero()
    {
        File.WriteAllText(_settings,
            """{"eyetracking":{"et_selected_apps":[{"processName":"BeyondEye.exe","windowTitle":"USB Saver for Beyond"}]}}""");
        var fake = new FakeEyeHost();
        fake.StartMarker(); // the marker is already running before the uninstall
        var usb = new FakeUsbSwitch { InstalledResult = true, UninstallResult = true };
        var autostart = new List<bool>();
        var result = Uninstall.Run(autostart.Add, UsbIds.ViveFacialTracker, _localAppData, usb, fake);

        Assert.Equal(0, result);
        Assert.Equal(new[] { false }, autostart);
        Assert.True(usb.Disposed);
        Assert.Equal(1, usb.UninstallCalls);
        Assert.False(fake.LogonEntrySet);
        Assert.DoesNotContain("beyondeye.exe", fake.Running());
        Assert.Equal(new[] { "start beyondeye.exe", "stop beyondhid.exe", "start beyondhid.exe", "stop beyondeye.exe" },
            fake.Log);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"eyetracking":{"et_selected_apps":[]}}"""),
            JsonNode.Parse(File.ReadAllText(_settings))));
    }

    [Fact]
    public void Changes_nothing_when_the_task_cannot_be_removed()
    {
        var fake = new FakeEyeHost();
        var usb = new FakeUsbSwitch { InstalledResult = true, UninstallResult = false };
        var autostart = new List<bool>();
        var result = Uninstall.Run(autostart.Add, UsbIds.ViveFacialTracker, _localAppData, usb, fake);

        Assert.Equal(1, result);
        Assert.Empty(autostart);
        Assert.True(usb.Disposed);
        Assert.Empty(fake.Log);
    }

    [Fact]
    public void Returns_zero_when_the_task_was_not_installed()
    {
        var fake = new FakeEyeHost();
        var usb = new FakeUsbSwitch { InstalledResult = false };
        var autostart = new List<bool>();
        var result = Uninstall.Run(autostart.Add, UsbIds.ViveFacialTracker, _localAppData, usb, fake);

        Assert.Equal(0, result);
        Assert.Equal(0, usb.UninstallCalls);
        Assert.Equal(new[] { false }, autostart);
        Assert.True(usb.Disposed);
    }
}
