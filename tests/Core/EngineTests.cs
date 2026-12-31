using System.IO;

namespace UsbSaverForBeyond.Tests;

public sealed class EngineTests : IDisposable
{
    private const string Vft = UsbIds.ViveFacialTracker;
    private const string Other = "1234:5678";

    private readonly string _dir = Directory.CreateTempSubdirectory("bc-engine-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeVr : IVrClient
    {
        public readonly List<bool> SetFaceCalls = new();
        public readonly List<bool> EnsureCalls = new();
        public Action? OnDispose;
        public event Action<VrEvent>? EventReceived;

        public void Emit(VrEvent vrEvent) => EventReceived?.Invoke(vrEvent);
        public void EnsureRunning(bool steamVrRunning, double now) => EnsureCalls.Add(steamVrRunning);
        public void SetFace(bool on) => SetFaceCalls.Add(on);
        public void SetIcon(string pngPath) { }
        public void SendFrame(ReadOnlySpan<byte> pixels, int width, int height) { }
        public void Dispose() => OnDispose?.Invoke();
    }

    private sealed class FakeUsb : IUsbSwitch
    {
        public readonly List<(string UsbId, bool On)> Calls = new();
        public CameraState DefaultState = CameraState.On;
        public bool InstalledResult = true;
        public bool Leftovers;
        public int InstallCalls;
        public int UninstallCalls;
        public Action? OnInstall;
        public Action? OnDispose;
        private readonly Dictionary<string, CameraState> _states = new();

        public bool Installed() => InstalledResult;
        public bool Install()
        {
            InstallCalls++;
            OnInstall?.Invoke();
            return true;
        }

        public bool Uninstall()
        {
            UninstallCalls++;
            return true;
        }

        public void Request(string usbId, bool on)
        {
            Calls.Add((usbId, on));
            _states[usbId] = on ? CameraState.On : CameraState.Off;
        }

        public CameraState State(string usbId) => _states.TryGetValue(usbId, out var state) ? state : DefaultState;
        public bool HasLeftovers() => Leftovers;
        public void Dispose() => OnDispose?.Invoke();
    }

    private sealed class FakeEye : IEyeCamera
    {
        public bool RegisteredValue;
        public Registration RegistrationValue = Registration.Unregistered;
        public CameraState StateValue = CameraState.Missing;
        public readonly List<bool> Applied = new();
        public readonly List<bool> RegisterCalls = new();
        public int RefreshCalls;
        public int UpdateLogonCalls;
        public Action? OnDispose;

        public bool Registered => RegisteredValue;
        public Registration Registration => RegistrationValue;
        public void Refresh() => RefreshCalls++;
        public void UpdateLogonEntry() => UpdateLogonCalls++;

        public void Register(bool on)
        {
            RegisterCalls.Add(on);
            
        }

        public void Apply(bool on) => Applied.Add(on);
        public CameraState State(bool connected, bool markerRunning) => StateValue;
        public void Dispose() => OnDispose?.Invoke();
    }

    private sealed class FakeParams : IVrchatParams
    {
        public bool? MutedValue { get; set; }
        public bool? AfkValue { get; set; }
        public readonly List<int?> Follows = new();
        public Action? OnDispose;

        public bool? Muted => MutedValue;
        public bool? Afk => AfkValue;
        public void Follow(int? processId) => Follows.Add(processId);
        public void Dispose() => OnDispose?.Invoke();
    }

    private sealed class FakeFan : IFan
    {
        public readonly List<int> Sent = new();
        public Action<int>? OnSend;
        public int? Read() => null;

        public bool Send(int percent)
        {
            Sent.Add(percent);
            OnSend?.Invoke(percent);
            return true;
        }
    }

    private static void WaitUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not reached in time");
            Thread.Sleep(10);
        }
    }

    private Engine CreateEngine(FakeVr vr, FakeUsb usb, FakeFan? fan = null, FakeEye? eye = null,
        FakeParams? parameters = null, Func<IReadOnlyDictionary<string, int>>? processes = null,
        Func<IReadOnlyList<UsbCamera>>? cameras = null, bool hasSranipatchDriver = false,
        Action<bool>? setAutostart = null, Settings? settings = null, string? beyondFolder = null)
    {
        return new Engine(new EngineParts(
            settings ?? new Settings(),
            fan ?? new FakeFan(),
            vr,
            usb,
            eye ?? new FakeEye(),
            parameters ?? new FakeParams(),
            processes ?? (() => new Dictionary<string, int>()),
            cameras ?? (() => Array.Empty<UsbCamera>()),
            () => hasSranipatchDriver,
            setAutostart ?? (_ => { }),
            beyondFolder ?? _dir,
            Path.Combine(_dir, "vrserver.txt"),
            Path.Combine(_dir, "vrchat")));
    }

    private static (FakeVr Vr, FakeUsb Usb, FaceCamera Face) MakeFace(bool? sranipatch = true)
    {
        var vr = new FakeVr();
        var usb = new FakeUsb();
        var face = new FaceCamera(vr, usb) { Sranipatch = sranipatch };
        return (vr, usb, face);
    }

    [Fact]
    public void Nothing_is_touched_until_a_camera_must_go_off()
    {
        var (vr, usb, face) = MakeFace();
        face.Apply(Vft, true);
        face.Apply(Other, true);
        face.Apply("", false);
        Assert.Empty(vr.SetFaceCalls);
        Assert.Empty(usb.Calls);
    }

    [Fact]
    public void Each_camera_uses_its_own_way_once()
    {
        var (vr, usb, face) = MakeFace();
        foreach (var on in new[] { false, false, true, true }) face.Apply(Vft, on);
        Assert.Equal(new[] { false, true }, vr.SetFaceCalls);
        Assert.Empty(usb.Calls);
        face.Apply(Other, false);
        Assert.Equal(new[] { (Other, false) }, usb.Calls);
    }

    [Fact]
    public void Selecting_another_camera_gives_the_first_one_back()
    {
        var (vr, usb, face) = MakeFace();
        face.Apply(Vft, false);
        face.Apply(Other, false);
        Assert.Equal(new[] { false, true }, vr.SetFaceCalls);
        Assert.Equal(new[] { (Other, false) }, usb.Calls);
    }

    [Fact]
    public void Decision_is_applied_again_after_the_vr_process_restarts()
    {
        var (vr, _, face) = MakeFace();
        face.Apply(Vft, false);
        face.VrRestarted();
        face.Apply(Vft, false);
        Assert.Equal(new[] { false, false }, vr.SetFaceCalls);
    }

    [Fact]
    public void States()
    {
        var (_, _, face) = MakeFace();
        Assert.Equal(CameraState.Missing, face.State(Vft, connected: false));
        face.SranipatchOn = false;
        Assert.Equal(CameraState.Off, face.State(Vft, connected: true));
        Assert.Equal(CameraState.Missing, face.State(Other, connected: false));
        face.Apply(Other, false);
        Assert.Equal(CameraState.Off, face.State(Other, connected: false)); // a disabled camera leaves the list
    }

    [Fact]
    public void Without_sranipatch_the_facial_tracker_uses_usb()
    {
        var (vr, usb, face) = MakeFace(false);
        foreach (var on in new[] { true, false, false, true }) face.Apply(Vft, on);
        Assert.Empty(vr.SetFaceCalls);
        Assert.Equal(new[] { (Vft, false), (Vft, true) }, usb.Calls);
        Assert.Equal(CameraState.On, face.State(Vft, connected: true));
    }

    [Fact]
    public void The_facial_tracker_is_left_alone_until_steamvr_answers()
    {
        var (vr, usb, face) = MakeFace(null);
        face.Apply(Vft, false);
        Assert.Empty(vr.SetFaceCalls);
        Assert.Empty(usb.Calls);
        face.Sranipatch = false;
        face.Apply(Vft, false);
        face.Sranipatch = null; // SteamVR ended
        face.Apply(Vft, false);
        Assert.Equal(new[] { (Vft, false) }, usb.Calls);
        face.Apply(Vft, true);
        Assert.Equal((Vft, true), usb.Calls[^1]);
    }

    [Fact]
    public void A_quick_steamvr_restart_connects_again()
    {
        var servers = new Dictionary<string, int> { ["vrserver.exe"] = 1 };
        var vr = new FakeVr();
        using var engine = CreateEngine(vr, new FakeUsb(), processes: () => new Dictionary<string, int>(servers));
        engine.Tick(0);
        vr.Emit(new VrEvent.Quit());
        engine.Tick(3);
        servers["vrserver.exe"] = 2; // never seen without a server
        engine.Tick(6);
        Assert.Equal(new[] { true, false, true }, vr.EnsureCalls);
    }

    [Fact]
    public void Processes_and_cameras_are_read_every_three_seconds()
    {
        var calls = new List<string>();
        var processes = new Dictionary<string, int> { ["vrserver.exe"] = 1, ["vrchat.exe"] = 7 };
        var cameras = new List<UsbCamera> { new("Face", Vft), new("Eye", UsbIds.Eye) };
        var parameters = new FakeParams();
        using var engine = CreateEngine(new FakeVr(), new FakeUsb(), parameters: parameters,
            processes: () => { calls.Add("processes"); return new Dictionary<string, int>(processes); },
            cameras: () => { calls.Add("cameras"); return cameras; });
        var state = engine.Tick(0);
        engine.Tick(1);
        engine.Tick(2);
        Assert.Equal(1, calls.Count(call => call == "processes"));
        Assert.Equal(1, calls.Count(call => call == "cameras"));
        Assert.Equal(new int?[] { 7 }, parameters.Follows);
        Assert.Equal(cameras, state.Cameras);
        state = engine.Tick(3);
        Assert.Equal(2, calls.Count(call => call == "processes"));
        Assert.Equal(2, calls.Count(call => call == "cameras"));
        Assert.Equal(new int?[] { 7, 7 }, parameters.Follows);
        processes.Remove("vrchat.exe");
        engine.Tick(6);
        Assert.Equal(new int?[] { 7, 7, null }, parameters.Follows);
        Assert.Equal(2, state.Cameras.Count);
    }

    [Fact]
    public void Mute_and_afk_are_read_only_while_vrchat_runs()
    {
        var parameters = new FakeParams { MutedValue = true, AfkValue = true };
        var processes = new Dictionary<string, int> { ["vrchat.exe"] = 7 };
        using var engine = CreateEngine(new FakeVr(), new FakeUsb(), parameters: parameters,
            processes: () => new Dictionary<string, int>(processes));
        var state = engine.Tick(0);
        Assert.Equal(true, state.Snapshot.Muted);
        Assert.Equal(true, state.Snapshot.Afk);
        processes.Clear();
        state = engine.Tick(3);
        Assert.Null(state.Snapshot.Muted);
        Assert.Null(state.Snapshot.Afk);
    }

    [Fact]
    public void Gone_followed_by_hello_in_one_tick_is_handled_in_order()
    {
        var vr = new FakeVr();
        var usb = new FakeUsb { DefaultState = CameraState.Off };
        var eye = new FakeEye();
        using var engine = CreateEngine(vr, usb, eye: eye, cameras: () => new[] { new UsbCamera("Face", Vft) },
            hasSranipatchDriver: true);
        engine.Start();
        WaitUntil(() => engine.Tick(0).Usb == Registration.On);
        vr.Emit(new VrEvent.Gone());
        vr.Emit(new VrEvent.Hello("LHR-00000001", Sranipatch: false));
        var state = engine.Tick(0.5);
        Assert.Equal(CameraState.Off, state.Face);
    }

    [Fact]
    public void Stats_and_gone_are_applied_and_hello_registers_autostart()
    {
        using var autostart = new ManualResetEventSlim(false);
        var values = new List<bool>();
        var vr = new FakeVr();
        using var engine = CreateEngine(vr, new FakeUsb(),
            setAutostart: on => { values.Add(on); autostart.Set(); });
        engine.Tick(0);
        vr.Emit(new VrEvent.Hello("LHR-00000001", Sranipatch: true));
        vr.Emit(new VrEvent.Stats(12.5, FaceOn: true));
        var state = engine.Tick(0.5);
        Assert.Equal(12.5, state.Snapshot.FrameDrop);
        Assert.True(autostart.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { true }, values);
        vr.Emit(new VrEvent.Gone());
        state = engine.Tick(1);
        Assert.Null(state.Snapshot.FrameDrop);
    }

    [Fact]
    public void Tick_switches_the_face_camera()
    {
        var vr = new FakeVr();
        var settings = new Settings { FaceMode = Mode.Off };
        var processes = new Dictionary<string, int> { ["vrserver.exe"] = 1 };
        using var engine = CreateEngine(vr, new FakeUsb(), settings: settings,
            cameras: () => new[] { new UsbCamera("Face", Vft) }, hasSranipatchDriver: true,
            processes: () => new Dictionary<string, int>(processes));
        engine.Tick(0);
        vr.Emit(new VrEvent.Hello("LHR-00000001", Sranipatch: true));
        engine.Tick(1);
        Assert.Equal(new[] { false }, vr.SetFaceCalls);
        settings.FaceMode = Mode.On;
        engine.Tick(2);
        Assert.Equal(new[] { false, true }, vr.SetFaceCalls);
    }

    [Fact]
    public void Tick_runs_the_fan_and_gives_it_back_when_steamvr_ends()
    {
        var fan = new FakeFan();
        var vr = new FakeVr();
        File.WriteAllText(Path.Combine(_dir, "beyond_settings.json"), """{"fan_speed": 55}""");
        var processes = new Dictionary<string, int> { ["vrserver.exe"] = 1 };
        using var engine = CreateEngine(vr, new FakeUsb(), fan: fan,
            processes: () => new Dictionary<string, int>(processes));
        engine.Tick(0);
        Assert.Equal(new[] { 100 }, fan.Sent); // VRChat is closed, so the microphone is not needed
        processes.Remove("vrserver.exe");
        engine.Tick(3);
        Assert.Equal(new[] { 100, 55 }, fan.Sent);
        Assert.Equal(new[] { true, false }, vr.EnsureCalls);
    }

    [Fact]
    public void Start_repairs_registrations_and_returns_a_left_camera()
    {
        var usb = new FakeUsb { InstalledResult = true, Leftovers = true };
        var eye = new FakeEye { RegisteredValue = true };
        using var engine = CreateEngine(new FakeVr(), usb, eye: eye);
        engine.Start();
        WaitUntil(() => usb.Calls.Count == 1 && engine.Tick(0).Usb == Registration.On);
        Assert.True(eye.RefreshCalls >= 1);
        Assert.Equal(1, eye.UpdateLogonCalls);
        Assert.Equal(new[] { (Vft, true) }, usb.Calls);
    }

    [Fact]
    public void Dispose_gives_devices_back_in_order()
    {
        var events = new List<string>();
        var fan = new FakeFan { OnSend = percent => events.Add($"fan:{percent}") };
        var vr = new FakeVr { OnDispose = () => events.Add("vr") };
        var usb = new FakeUsb { OnDispose = () => events.Add("usb") };
        var eye = new FakeEye { OnDispose = () => events.Add("eye") };
        var parameters = new FakeParams { OnDispose = () => events.Add("params") };
        File.WriteAllText(Path.Combine(_dir, "beyond_settings.json"), """{"fan_speed": 51}""");
        var processes = new Dictionary<string, int> { ["vrserver.exe"] = 1 };
        var engine = CreateEngine(vr, usb, fan: fan, eye: eye, parameters: parameters,
            processes: () => new Dictionary<string, int>(processes));
        engine.Tick(0);
        events.Clear();
        engine.Dispose();
        Assert.Equal(new[] { "fan:51", "usb", "eye", "vr", "params" }, events);
    }

    [Fact]
    public void Register_usb_runs_aside_and_reports_pending()
    {
        using var gate = new ManualResetEventSlim(false);
        using var started = new ManualResetEventSlim(false);
        var usb = new FakeUsb
        {
            InstalledResult = true,
            OnInstall = () => { started.Set(); gate.Wait(TimeSpan.FromSeconds(2)); },
        };
        using var engine = CreateEngine(new FakeVr(), usb);
        engine.RegisterUsb(true);
        Assert.True(started.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(Registration.Pending, engine.Tick(0).Usb); // returns while the helper is being installed
        gate.Set();
        WaitUntil(() => engine.Tick(1).Usb == Registration.On);
        Assert.Equal(1, usb.InstallCalls);
    }

    [Fact]
    public void Apply_autostart_passes_the_setting_aside()
    {
        using var done = new ManualResetEventSlim(false);
        var values = new List<bool>();
        var settings = new Settings { SteamVrAutostart = false };
        using var engine = CreateEngine(new FakeVr(), new FakeUsb(), settings: settings,
            setAutostart: on => { values.Add(on); done.Set(); });
        engine.ApplyAutostart();
        Assert.True(done.Wait(TimeSpan.FromSeconds(2)));
        Assert.Equal(new[] { false }, values);
    }
}
