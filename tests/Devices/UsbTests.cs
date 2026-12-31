using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

public sealed class UsbTests : IDisposable
{
    private const string Camera = "0BB4:0321";
    private const string Eye = "35BD:0202";
    private const string DeniedVendor = "28DE:2300";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"bc-usb-{Guid.NewGuid():N}");

    public UsbTests() => Directory.CreateDirectory(_folder);

    public static TheoryData<string> DeniedIds => new() { "28DE:2300", "28DE:2102", "35BD:0101", "35BD:0105" };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: a helper may still be closing its journal.
        }
    }

    [Fact]
    public void State_is_on_before_any_request()
    {
        using var harness = new SwitchHarness(new FakePnp(), _folder);
        Assert.Equal(CameraState.On, harness.Switch.State(Camera));
        Assert.Equal("", harness.Switch.Error(Camera));
    }

    [Theory]
    [MemberData(nameof(DeniedIds))]
    public void Denied_devices_are_refused(string usbId)
    {
        var fake = new FakePnp();
        fake.AddDevice(usbId, "DENIED");
        using var session = new HelperSession(fake, TestUtil.NewJournal(_folder)).Open();
        var reply = session.Send(usbId, false);
        Assert.Equal(usbId, reply["usb_id"]!.GetValue<string>());
        Assert.True(reply["on"]!.GetValue<bool>());
        Assert.NotEmpty(reply["error"]!.GetValue<string>());
        Assert.Empty(fake.DisableCalls);
        Assert.Empty(fake.Disabled);
    }

    [Fact]
    public void Non_camera_device_is_refused()
    {
        var fake = new FakePnp();
        fake.AddDevice("1234:5678", "HID", topService: "HidUsb", interfaceService: "HidUsb");
        using var session = new HelperSession(fake, TestUtil.NewJournal(_folder)).Open();
        var reply = session.Send("1234:5678", false);
        Assert.True(reply["on"]!.GetValue<bool>());
        Assert.Equal("not a camera", reply["error"]!.GetValue<string>());
        Assert.Empty(fake.DisableCalls);
    }

    [Fact]
    public void Missing_and_ambiguous_devices_are_refused()
    {
        var fake = new FakePnp();
        fake.AddDevice(Camera, "A");
        fake.AddDevice(Camera, "B");
        using var session = new HelperSession(fake, TestUtil.NewJournal(_folder)).Open();
        var missing = session.Send("AAAA:BBBB", false);
        Assert.True(missing["on"]!.GetValue<bool>());
        Assert.Contains("found 0", missing["error"]!.GetValue<string>());
        var ambiguous = session.Send(Camera, false);
        Assert.True(ambiguous["on"]!.GetValue<bool>());
        Assert.Contains("found 2", ambiguous["error"]!.GetValue<string>());
        Assert.Empty(fake.DisableCalls);
        Assert.Empty(fake.Disabled);
    }

    [Fact]
    public void Malformed_requests_get_error_and_helper_survives()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        using var session = new HelperSession(fake, TestUtil.NewJournal(_folder)).Open();
        byte[][] bad =
        [
            "not json"u8.ToArray(),
            [0xff, 0xfe],
            "[]"u8.ToArray(),
            "{\"usb_id\": \"0BB4:0321\""u8.ToArray(),
            "{\"usb_id\": 7, \"on\": false}"u8.ToArray(),
            "{\"usb_id\": \"0BB4:0321\", \"on\": 0}"u8.ToArray(),
            "{\"usb_id\": \"0bb4:0321\", \"on\": false}"u8.ToArray(),
            "{\"usb_id\": \"0BB4:0321\"}"u8.ToArray(),
        ];
        foreach (var raw in bad)
        {
            var reply = session.SendRaw(raw);
            Assert.Equal(new HashSet<string> { "usb_id", "on", "error" }, reply.Select(pair => pair.Key).ToHashSet());
            Assert.NotEmpty(reply["error"]!.GetValue<string>());
            Assert.True(reply["on"]!.GetValue<bool>());
        }
        Assert.Empty(fake.DisableCalls);
        var ok = session.Send(Camera, false);
        Assert.False(ok["on"]!.GetValue<bool>());
        Assert.Equal("", ok["error"]!.GetValue<string>());
        Assert.Equal(new[] { top }, fake.Disabled);
    }

    [Fact]
    public void Top_level_usbvideo_driver_is_accepted()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Eye, "TOP", topService: "usbvideo", interfaceService: "HidUsb");
        using var session = new HelperSession(fake, TestUtil.NewJournal(_folder)).Open();
        var reply = session.Send(Eye, false);
        Assert.False(reply["on"]!.GetValue<bool>());
        Assert.Equal("", reply["error"]!.GetValue<string>());
        Assert.Equal(new[] { top }, fake.Disabled);
    }

    private sealed class FakeCm : Cm
    {
        private readonly List<(string, string, uint)> _calls = [];

        public IReadOnlyList<(string, string, uint)> Calls => _calls;

        public override uint? Locate(string deviceId, uint flags)
        {
            _calls.Add(("locate", deviceId, flags));
            return 7;
        }

        public override string Property(uint node, uint code) => code == 0x5 ? "usbvideo" : "";

        public override int Disable(uint node)
        {
            _calls.Add(("disable", node.ToString(), 0));
            return 0;
        }

        public override int Enable(uint node)
        {
            _calls.Add(("enable", node.ToString(), 0));
            return 0;
        }
    }

    [Fact]
    public void Windows_class_wires_cm_calls()
    {
        var cm = new FakeCm();
        var windows = new WindowsPnp(cm);
        var deviceId = @"USB\VID_0BB4&PID_0321\A";
        Assert.Equal("usbvideo", windows.Service(deviceId));
        Assert.Equal(0, windows.Disable(deviceId));
        Assert.Equal(0, windows.Enable(deviceId));
        (string, string, uint)[] expected =
        [
            ("locate", deviceId, 0),
            ("locate", deviceId, 0),
            ("disable", "7", 0),
            ("locate", deviceId, 1),
            ("enable", "7", 0),
        ];
        Assert.Equal(expected, cm.Calls);
    }

    [Fact]
    public void Switch_off_then_on()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        using var harness = new SwitchHarness(fake, _folder);
        harness.Switch.Request(Camera, false);
        harness.WaitState(Camera, CameraState.Off);
        Assert.Equal(new[] { top }, fake.Disabled);
        Assert.Equal(new[] { top }, JsonSerializer.Deserialize<string[]>(File.ReadAllText(harness.Journal)));
        Assert.Equal("", harness.Switch.Error(Camera));

        harness.Switch.Request(Camera, true);
        harness.WaitState(Camera, CameraState.On);
        Assert.Empty(fake.Disabled);
        Assert.False(File.Exists(harness.Journal));
        Assert.Equal("", harness.Switch.Error(Camera));
        Assert.Equal(new[] { top }, fake.DisableCalls);
        Assert.Equal(new[] { top }, fake.EnableCalls);
    }

    [Fact]
    public void Pipe_close_restores_disabled_camera()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        var journal = TestUtil.NewJournal(_folder);
        var session = new HelperSession(fake, journal).Open();
        var reply = session.Send(Camera, false);
        Assert.False(reply["on"]!.GetValue<bool>());
        Assert.Equal("", reply["error"]!.GetValue<string>());
        Assert.Equal(new[] { top }, fake.Disabled);
        Assert.True(File.Exists(journal));

        session.Close();
        Assert.True(fake.IsOn(top));
        Assert.Equal(new[] { top }, fake.EnableCalls);
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void Journal_is_recovered_at_startup()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        fake.ForceDisabled(top);
        var denied = TestUtil.CameraNodes(DeniedVendor, "DENIED").Top;
        var journal = Path.Combine(_folder, "usb_disabled.json");
        File.WriteAllText(journal, JsonSerializer.Serialize(new[] { top, denied, "not-an-instance-id" }));

        using var session = new HelperSession(fake, journal).Open();
        Assert.True(fake.IsOn(top));
        Assert.Equal(new[] { top }, fake.EnableCalls);
        Assert.False(File.Exists(journal));
        // The helper stays usable after recovery.
        var reply = session.Send(Camera, false);
        Assert.False(reply["on"]!.GetValue<bool>());
        Assert.Equal("", reply["error"]!.GetValue<string>());
    }

    [Fact]
    public void Failed_journal_restore_keeps_entry()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        fake.ForceDisabled(top);
        fake.SetEnableResult(top, 5);
        var journal = Path.Combine(_folder, "usb_disabled.json");
        File.WriteAllText(journal, JsonSerializer.Serialize(new[] { top }));

        var session = new HelperSession(fake, journal).Open();
        Assert.False(fake.IsOn(top));
        Assert.Equal(new[] { top }, JsonSerializer.Deserialize<string[]>(File.ReadAllText(journal)));

        session.Close();
        Assert.False(fake.IsOn(top));
        Assert.Equal(new[] { top }, JsonSerializer.Deserialize<string[]>(File.ReadAllText(journal)));
    }

    [Fact]
    public void Requests_coalesce_per_device()
    {
        var fake = new FakePnp();
        var face = fake.AddDevice(Camera, "FACE");
        var eye = fake.AddDevice(Eye, "EYE");
        using var gate = new ManualResetEventSlim(false);
        using var harness = new SwitchHarness(fake, _folder, gate: gate);
        harness.Switch.Request(Camera, false);
        Assert.True(harness.Host.Started.Wait(3000));
        harness.Switch.Request(Eye, false);
        harness.Switch.Request(Camera, true);
        Thread.Sleep(50);
        Assert.Equal((CameraState.Pending, CameraState.Pending),
            (harness.Switch.State(Camera), harness.Switch.State(Eye)));
        Assert.Empty(fake.DisableCalls);

        gate.Set();
        harness.WaitState(Camera, CameraState.On);
        harness.WaitState(Eye, CameraState.Off);
        Assert.Equal(new[] { eye }, fake.DisableCalls);
        Assert.Empty(fake.EnableCalls);
        Assert.Equal(new[] { eye }, fake.Disabled);
        Assert.Single(harness.Host.Starts);
    }

    [Fact]
    public void Veto_is_reported_as_error_and_camera_stays_on()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        fake.SetDisableResult(top, 0x17);
        using var harness = new SwitchHarness(fake, _folder);
        harness.Switch.Request(Camera, false);
        harness.WaitState(Camera, CameraState.Error);
        Assert.Contains("0x17", harness.Switch.Error(Camera));
        Assert.Contains("CR_REMOVE_VETOED", harness.Switch.Error(Camera));
        Assert.True(fake.IsOn(top));
        Assert.Empty(fake.Disabled);
        Assert.False(File.Exists(harness.Journal));

        harness.Switch.Dispose();
        Assert.Equal(CameraState.On, harness.Switch.State(Camera));
        Assert.Equal("", harness.Switch.Error(Camera));
        Assert.True(fake.IsOn(top));
    }

    [Fact]
    public void Close_with_connected_helper_is_quick_and_restores()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        using var harness = new SwitchHarness(fake, _folder);
        harness.Switch.Request(Camera, false);
        harness.WaitState(Camera, CameraState.Off);
        Assert.True(File.Exists(harness.Journal));

        var started = Stopwatch.GetTimestamp();
        harness.Switch.Dispose();
        var elapsed = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
        Assert.True(elapsed < 2.0, $"close took {elapsed:0.00}s");
        Assert.Equal(CameraState.On, harness.Switch.State(Camera));
        Assert.Equal("", harness.Switch.Error(Camera));
        Assert.True(fake.IsOn(top));
        Assert.False(File.Exists(harness.Journal));
        harness.Close();
        Assert.True(harness.Helper(0).IsCompleted);
    }

    [Fact]
    public void Close_without_connected_helper_is_quick()
    {
        var fake = new FakePnp();
        fake.AddDevice(Camera);
        using var harness = new SwitchHarness(fake, _folder, launch: false);
        harness.Switch.Request(Camera, false);
        Assert.True(harness.Host.Started.Wait(3000));
        Thread.Sleep(50);
        Assert.Equal(CameraState.Pending, harness.Switch.State(Camera));

        var started = Stopwatch.GetTimestamp();
        harness.Switch.Dispose();
        var elapsed = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
        Assert.True(elapsed < 2.0, $"close took {elapsed:0.00}s");
        Assert.Equal(CameraState.On, harness.Switch.State(Camera));
        Assert.Equal("", harness.Switch.Error(Camera));
        Assert.Empty(fake.DisableCalls);
        Assert.False(File.Exists(harness.Journal));
    }

    [Fact]
    public void Close_immediately_after_request_without_helper()
    {
        var fake = new FakePnp();
        fake.AddDevice(Camera);
        using var harness = new SwitchHarness(fake, _folder, launch: false);
        harness.Switch.Request(Camera, false);
        var started = Stopwatch.GetTimestamp();
        harness.Switch.Dispose();
        var elapsed = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
        Assert.True(elapsed < 2.0, $"close took {elapsed:0.00}s");
        Assert.Equal(CameraState.On, harness.Switch.State(Camera));
        Assert.Equal("", harness.Switch.Error(Camera));
        Assert.Empty(fake.DisableCalls);
        Assert.False(File.Exists(harness.Journal));
    }

    [Fact]
    public async Task Dead_helper_is_restarted_by_next_request()
    {
        var fake = new FakePnp();
        var top = fake.AddDevice(Camera);
        var connections = 0;
        using var harness = new SwitchHarness(fake, _folder);
        harness.Connector = pipe =>
        {
            var stream = Pipes.Connect(pipe);
            return ++connections == 1 ? new DyingStream(stream) : stream;
        };

        harness.Switch.Request(Camera, false);
        harness.WaitState(Camera, CameraState.Off);
        var first = harness.Helper(0);
        await Task.WhenAny(first, Task.Delay(3000));
        Assert.True(first.IsCompleted, "helper 1 did not stop");
        Assert.True(fake.IsOn(top));
        Assert.False(File.Exists(harness.Journal));
        Assert.Equal(1, connections);

        harness.Switch.Request(Camera, false);
        harness.WaitState(Camera, CameraState.Off);
        Assert.Equal(2, harness.Host.Starts.Count);
        Assert.Equal(2, connections);
        Assert.Equal(2, fake.DisableCalls.Count);
        Assert.Equal(new[] { top }, fake.Disabled);
    }

    [Theory]
    [InlineData("--usb-helper", "--usb-helper")]
    [InlineData("", "\"\"")]
    [InlineData(@"D:\My App\helper tool.txt", "\"D:\\My App\\helper tool.txt\"")]
    [InlineData(@"C:\My Dir\", "\"C:\\My Dir\\\\\"")]
    [InlineData("a \"b", "\"a \\\"b\"")]
    public void Arguments_are_quoted_like_windows_does(string argument, string expected) =>
        Assert.Equal(expected, UsbSwitch.Quote([argument]));

    [Fact]
    public void Task_xml_has_no_timeout_and_allows_battery()
    {
        const string exe = @"C:\Program Files\A & B\app.exe";
        var document = XDocument.Parse(UsbTask.Xml(exe, "S-1-5-21-1"));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        string? Text(params string[] path)
        {
            var element = document.Root;
            foreach (var name in path) element = element?.Element(ns + name);
            return element?.Value;
        }

        Assert.Equal("PT0S", Text("Settings", "ExecutionTimeLimit"));
        Assert.Equal("false", Text("Settings", "DisallowStartIfOnBatteries"));
        Assert.Equal("false", Text("Settings", "StopIfGoingOnBatteries"));
        Assert.Equal("IgnoreNew", Text("Settings", "MultipleInstancesPolicy"));
        Assert.Equal("S-1-5-21-1", Text("Principals", "Principal", "UserId"));
        Assert.Equal("InteractiveToken", Text("Principals", "Principal", "LogonType"));
        Assert.Equal("HighestAvailable", Text("Principals", "Principal", "RunLevel"));
        Assert.Equal("false", Text("Triggers", "TimeTrigger", "Enabled"));
        Assert.Equal(exe, Text("Actions", "Exec", "Command"));
    }

    [Fact]
    public void Install_and_uninstall_start_the_helper_as_administrator()
    {
        var calls = new List<string[]>();
        var results = new Queue<bool>([false, true, true]);
        using var harness = new SwitchHarness(new FakePnp(), _folder, launch: false, configure: host =>
        {
            host.InstalledResult = true;
            host.User = "S-1-5-21-1";
            host.Elevated = argv =>
            {
                calls.Add(argv);
                return results.Dequeue();
            };
        });
        Assert.True(harness.Switch.Installed());
        Assert.False(harness.Switch.Install()); // the prompt was declined
        Assert.True(harness.Switch.Install());
        Assert.True(harness.Switch.Uninstall());
        string[] install = [UsbSwitch.SetupPath, "--install", "S-1-5-21-1"];
        string[] uninstall = [UsbSwitch.SetupPath, "--uninstall"];
        Assert.Equal([install, install, uninstall], calls);
    }

    [Fact]
    public void The_elevated_helper_and_its_journal_are_in_a_protected_folder()
    {
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + Path.DirectorySeparatorChar;
        Assert.StartsWith(programs, UsbTask.ExePath);
        Assert.StartsWith(programs, UsbHelper.JournalPath);
    }

    [Fact]
    public void Leftovers_are_the_journal_file()
    {
        var journal = TestUtil.NewJournal(_folder);
        using var harness = new SwitchHarness(new FakePnp(), _folder, launch: false, journal: journal);
        Assert.False(harness.Switch.HasLeftovers());
        File.WriteAllText(journal, "[]");
        Assert.True(harness.Switch.HasLeftovers());
    }
}
