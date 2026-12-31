using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

internal sealed class FakeEyeHost : IEyeHost
{
    private readonly object _lock = new();
    private readonly List<string> _log = [];
    private readonly HashSet<string> _running = new(StringComparer.Ordinal) { "beyondhid.exe" };
    private bool _guardAlive;

    public bool StopDoesNothing { get; set; }
    public bool StopThrows { get; set; }
    public Action? BeforeStartUtility { get; set; }
    public bool LogonEntrySet { get; private set; }
    public int LogonSets { get; private set; }
    public int LogonDeletes { get; private set; }

    public IReadOnlyList<string> Log
    {
        get
        {
            lock (_lock) return [.. _log];
        }
    }

    public IReadOnlySet<string> Running()
    {
        lock (_lock) return new HashSet<string>(_running, StringComparer.Ordinal);
    }

    public void StartMarker()
    {
        lock (_lock)
        {
            _log.Add("start beyondeye.exe");
            _running.Add("beyondeye.exe");
        }
    }

    public void StartUtility(string folder)
    {
        BeforeStartUtility?.Invoke();
        lock (_lock)
        {
            _log.Add("start beyondhid.exe");
            _running.Add("beyondhid.exe");
        }
    }

    public void StartGuard()
    {
        lock (_lock)
        {
            _log.Add("start guard.exe");
            _guardAlive = true;
        }
    }

    public bool GuardRunning
    {
        get
        {
            lock (_lock) return _guardAlive;
        }
    }

    public void KillGuard()
    {
        lock (_lock)
        {
            _log.Add("guard killed");
            _guardAlive = false;
        }
    }

    public void Stop(string executable)
    {
        lock (_lock)
        {
            if (StopThrows) throw new TimeoutException("stop failed");
            if (StopDoesNothing) return;
            var name = executable.ToLowerInvariant();
            _log.Add("stop " + name);
            _running.Remove(name);
        }
    }

    public void SetLogonEntry()
    {
        lock (_lock)
        {
            LogonSets++;
            LogonEntrySet = true;
        }
    }

    public void DeleteLogonEntry()
    {
        lock (_lock)
        {
            LogonDeletes++;
            LogonEntrySet = false;
        }
    }

    public void Sleep(int milliseconds)
    {
    }
}

public sealed class EyeTests : IDisposable
{
    private const string Marker = "beyondeye.exe";
    private const string Utility = "beyondhid.exe";
    private const string Original = """{"brightness": 5, "eyetracking": {"et_enabled": true, "et_selected_apps": []}}""";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bc-eye-{Guid.NewGuid():N}");
    private readonly string _settings;

    public EyeTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = Path.Combine(_folder, "beyond_settings.json");
        File.WriteAllText(_settings, Original);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort for a temporary folder.
        }
    }

    private static void AssertJson(string expected, string path) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(File.ReadAllText(path))),
            File.ReadAllText(path));

    [Fact]
    public void Register_changes_the_file_while_the_utility_is_closed()
    {
        var fake = new FakeEyeHost();
        fake.BeforeStartUtility = () =>
        {
            Assert.DoesNotContain(Utility, fake.Running());
            Assert.True(EyeCamera.IsRegistered(_settings));
        };
        EyeCamera.RegisterUtility(_folder, true, fake);
        fake.BeforeStartUtility = null;
        Assert.Equal(new[] { "start beyondeye.exe", "stop beyondhid.exe", "start beyondhid.exe" }, fake.Log);
        Assert.True(EyeCamera.IsRegistered(_settings));
        Assert.True(fake.LogonEntrySet);

        EyeCamera.RegisterUtility(_folder, false, fake);
        AssertJson(Original, _settings);
        Assert.DoesNotContain(Marker, fake.Running());
        Assert.False(fake.LogonEntrySet);
    }

    [Fact]
    public void Apps_selected_before_come_back()
    {
        var mine = """{"eyetracking": {"et_selected_apps": [{"processName": "VRChat.exe", "windowTitle": "VRChat"}]}}""";
        File.WriteAllText(_settings, mine);
        foreach (var on in new[] { true, true, false }) EyeCamera.SelectMarker(_settings, on);
        AssertJson(mine, _settings);
        Assert.False(File.Exists(Path.Combine(_folder, "et_selected_apps.usbsaverforbeyond.json")));
    }

    [Fact]
    public void Nothing_is_written_when_the_utility_does_not_end()
    {
        var fake = new FakeEyeHost { StopDoesNothing = true };
        Assert.Throws<IOException>(() => EyeCamera.RegisterUtility(_folder, true, fake));
        Assert.False(EyeCamera.IsRegistered(_settings));
        Assert.DoesNotContain("start beyondhid.exe", fake.Log);
        AssertJson(Original, _settings);
    }

    [Fact]
    public void Utility_comes_back_when_the_file_is_broken()
    {
        File.WriteAllText(_settings, "{");
        var fake = new FakeEyeHost();
        Assert.ThrowsAny<JsonException>(() => EyeCamera.RegisterUtility(_folder, true, fake));
        Assert.Contains(Utility, fake.Running());
        Assert.Equal("{", File.ReadAllText(_settings));
    }

    [Fact]
    public void Saved_list_survives_a_failed_write_and_a_broken_one_does_not_block()
    {
        EyeCamera.SelectMarker(_settings, true);
        using (File.Open(_settings, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => EyeCamera.SelectMarker(_settings, false));
        EyeCamera.SelectMarker(_settings, false);
        AssertJson(Original, _settings);

        EyeCamera.SelectMarker(_settings, true);
        File.WriteAllText(Path.Combine(_folder, EyeCamera.SideFile), "{");
        EyeCamera.SelectMarker(_settings, false);
        Assert.False(EyeCamera.IsRegistered(_settings));
    }

    [Fact]
    public void Nothing_is_touched_before_registration()
    {
        var fake = new FakeEyeHost();
        using var eye = new EyeCamera(_folder, fake);
        eye.Refresh();
        eye.Apply(false);
        eye.WaitIdle();
        eye.Dispose();
        Assert.Empty(fake.Log);
        Assert.Equal(CameraState.Unregistered, eye.State(connected: true, markerRunning: false));
        Assert.Equal(CameraState.Missing, eye.State(connected: false, markerRunning: false));
    }

    [Fact]
    public void Camera_follows_the_marker_and_is_given_back()
    {
        var fake = new FakeEyeHost();
        EyeCamera.SelectMarker(_settings, true);
        using var eye = new EyeCamera(_folder, fake);
        eye.Refresh();
        eye.Apply(true);
        eye.WaitIdle();
        Assert.Equal(CameraState.On, eye.State(true, fake.Running().Contains(Marker)));
        for (var i = 0; i < 2; i++)
        {
            eye.Apply(false);
            eye.WaitIdle();
        }
        Assert.Equal(new[] { "start beyondeye.exe", "start guard.exe", "stop beyondeye.exe" }, fake.Log); // guarded first
        Assert.Equal(CameraState.Off, eye.State(true, fake.Running().Contains(Marker)));
        Assert.Equal(CameraState.Missing, eye.State(false, fake.Running().Contains(Marker)));
        eye.Dispose();
        Assert.Equal(new[] { "start beyondeye.exe", "guard killed" }, fake.Log.Skip(3));
        Assert.Contains(Marker, fake.Running());
    }

    [Fact]
    public void Failed_switch_is_tried_again()
    {
        var fake = new FakeEyeHost();
        EyeCamera.SelectMarker(_settings, true);
        using var eye = new EyeCamera(_folder, fake);
        eye.Refresh();
        fake.StopThrows = true;
        eye.Apply(false);
        eye.WaitIdle();
        Assert.Null(eye.Wanted);
        fake.StopThrows = false;
        eye.Apply(false);
        eye.WaitIdle();
        Assert.Equal(new[] { "start guard.exe", "stop beyondeye.exe" }, fake.Log);
    }

    [Fact]
    public void Unreadable_settings_mean_unregistered()
    {
        Assert.False(EyeCamera.IsRegistered(Path.Combine(_folder, "none.json")));
        var path = Path.Combine(_folder, "s.json");
        foreach (var text in new[] { "{", "[]", "{\"eyetracking\": {\"et_selected_apps\": [1]}}" })
        {
            File.WriteAllText(path, text);
            Assert.False(EyeCamera.IsRegistered(path));
        }
    }

    [Fact]
    public void Register_in_the_background_updates_registration_and_logon()
    {
        var fake = new FakeEyeHost();
        using var eye = new EyeCamera(_folder, fake);
        eye.Refresh();
        Assert.Equal(Registration.Unregistered, eye.Registration);
        Assert.False(eye.Registered);
        eye.Register(true);
        eye.WaitIdle();
        Assert.Equal(Registration.On, eye.Registration);
        Assert.True(eye.Registered);
        Assert.Equal(new[] { "start beyondeye.exe", "stop beyondhid.exe", "start beyondhid.exe" }, fake.Log);
        Assert.True(fake.LogonEntrySet);
        Assert.Equal(1, fake.LogonSets);
    }

    [Fact]
    public void Update_logon_entry_does_nothing_while_unregistered()
    {
        var fake = new FakeEyeHost();
        using var eye = new EyeCamera(_folder, fake);
        eye.Refresh();
        eye.UpdateLogonEntry();
        Assert.Equal(0, fake.LogonSets);
        EyeCamera.SelectMarker(_settings, true);
        eye.Refresh();
        eye.UpdateLogonEntry();
        Assert.Equal(1, fake.LogonSets);
        Assert.True(fake.LogonEntrySet);
    }

    [Fact]
    public void State_is_pending_while_the_marker_follows_a_switch()
    {
        var fake = new FakeEyeHost();
        EyeCamera.SelectMarker(_settings, true);
        using var eye = new EyeCamera(_folder, fake);
        eye.Refresh();
        eye.Apply(true);
        Assert.Equal(CameraState.Pending, eye.State(connected: true, markerRunning: false));
        eye.WaitIdle();
        Assert.Equal(CameraState.On, eye.State(true, fake.Running().Contains(Marker)));
    }
}
