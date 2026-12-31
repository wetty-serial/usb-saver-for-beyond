using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsbSaverForBeyond;

internal sealed record EngineParts(
    Settings Settings,
    IFan Fan,
    IVrClient VrClient,
    IUsbSwitch UsbSwitch,
    IEyeCamera EyeCamera,
    IVrchatParams VrchatParams,
    Func<IReadOnlyDictionary<string, int>> Processes,
    Func<IReadOnlyList<UsbCamera>> ListCameras,
    Func<bool> HasSranipatchDriver,
    Action<bool> SetAutostart,
    string BeyondFolder,
    string VrServerLog,
    string VrchatLogFolder);

/// <summary>Collects the monitors into a snapshot, runs the rules on it and drives the devices.</summary>
internal sealed class Engine : IEngine, IDisposable
{
    private const string VrchatExe = "vrchat.exe";
    private const string VrserverExe = "vrserver.exe";
    private const string EyeMarkerExe = "beyondeye.exe";
    private const int DefaultFan = 50;
    private const double SlowPollS = 3; // process and USB lists
    private const double UsbBackS = 15; // longer than the helper needs to start

    private readonly EngineParts _parts;
    private readonly Rules _rules = new();
    private readonly VrchatLogReader _vrchatLog;
    private readonly BoardTemp _temp = new();
    private readonly Tail _tempTail;
    private readonly Tail _lossTail;
    private readonly FanController _fan;
    private readonly FaceCamera _face;
    private readonly ConcurrentQueue<VrEvent> _events = new();
    private readonly string _utilityLog;

    private volatile IReadOnlyDictionary<string, int> _processes = new Dictionary<string, int>();
    private IReadOnlyList<UsbCamera> _cameras = [];
    private double? _slowAt;
    private ImuLoss? _loss;
    private double? _frameDrop;
    private DropCause _dropCause = DropCause.Unknown;
    private volatile int _quittingServer; // process ID, 0 = none
    private volatile bool _usbInstalling;
    private volatile bool _usbInstalled;
    private volatile bool _usbChecked; // false = not checked yet
    private bool _pastLoaded;
    private bool _disposed;

    public Settings Settings { get; }

    public Engine(EngineParts parts)
    {
        _parts = parts;
        Settings = parts.Settings;
        _vrchatLog = new VrchatLogReader(parts.VrchatLogFolder);
        _utilityLog = Path.Combine(parts.BeyondFolder, "utility.log");
        _tempTail = new Tail(() => File.Exists(_utilityLog) ? _utilityLog : null, fromEnd: true);
        _lossTail = new Tail(() => File.Exists(parts.VrServerLog) ? parts.VrServerLog : null, fromEnd: true);
        _fan = new FanController(parts.Fan);
        _face = new FaceCamera(parts.VrClient, parts.UsbSwitch)
        {
            Sranipatch = parts.HasSranipatchDriver() ? null : false,
        };
        parts.VrClient.EventReceived += OnVrEvent;
    }

    public void Start()
    {
        _parts.EyeCamera.Refresh();
        _ = Task.Run(CheckRegistrations);
    }

    private void CheckRegistrations()
    {
        try
        {
            if (_parts.EyeCamera.Registered) _parts.EyeCamera.UpdateLogonEntry(); // the app may have moved
            var installed = _parts.UsbSwitch.Installed();
            _usbInstalled = installed;
            _usbChecked = true;
            RecoverUsb();
        }
        catch (Exception e)
        {
            Trace.TraceError($"registration check failed: {e}");
        }
    }

    /// <summary>A killed helper leaves a camera off. A new one enables it when it starts.</summary>
    private void RecoverUsb()
    {
        if (_usbInstalled && _parts.UsbSwitch.HasLeftovers()) _parts.UsbSwitch.Request(Settings.FaceCamera, true);
    }

    private void OnVrEvent(VrEvent vrEvent)
    {
        // Runs on the reader thread. The end of SteamVR must be known before the next tick.
        if (vrEvent is VrEvent.Quit)
            _quittingServer = _processes.TryGetValue(VrserverExe, out var id) ? id : 0;
        _events.Enqueue(vrEvent);
    }

    private void HandleEvent(VrEvent vrEvent)
    {
        switch (vrEvent)
        {
            case VrEvent.Hello hello:
                _face.Sranipatch = hello.Sranipatch && _parts.HasSranipatchDriver();
                _loss = string.IsNullOrEmpty(hello.HmdSerial) ? null : new ImuLoss(hello.HmdSerial);
                ApplyAutostart();
                break;
            case VrEvent.Stats stats:
                _frameDrop = stats.FrameDrop;
                _face.SranipatchOn = stats.FaceOn;
                break;
            case VrEvent.Gone:
                _frameDrop = null;
                _loss = null;
                _face.SranipatchOn = null;
                _face.Sranipatch = _parts.HasSranipatchDriver() ? null : false;
                _face.VrRestarted();
                break;
        }
        // Visible and Laser belong to the screen; Quit was recorded on arrival.
    }

    public AppState Tick(double now)
    {
        while (_events.TryDequeue(out var vrEvent)) HandleEvent(vrEvent);
        if (!_pastLoaded)
        {
            _pastLoaded = true;
            foreach (var (line, at) in PastLines.Read(_utilityLog, now)) _temp.Feed(line, at);
        }
        if (_slowAt is not { } slowAt || now - slowAt >= SlowPollS)
        {
            _slowAt = now;
            _processes = _parts.Processes();
            _parts.VrchatParams.Follow(_processes.TryGetValue(VrchatExe, out var vrchatId) ? vrchatId : null);
            _cameras = _parts.ListCameras();
            _parts.EyeCamera.Refresh();
        }
        int? server = _processes.TryGetValue(VrserverExe, out var serverId) ? serverId : null;
        var steamvr = server is not null;
        // Connecting an overlay starts SteamVR, so stay away from the one that is ending.
        _parts.VrClient.EnsureRunning(steamvr && server != _quittingServer, now);
        var usbId = Settings.FaceCamera;
        var usbIds = _cameras.Select(camera => camera.UsbId).ToHashSet();
        var connected = usbIds.Contains(usbId);
        var eyeConnected = usbIds.Contains(UsbIds.Eye);
        var usb = UsbRegistration();
        var usable = usb == Registration.On || !_face.UsesUsb(usbId);
        var markerRunning = _processes.ContainsKey(EyeMarkerExe);

        var camerasOn = CameraSet.None;
        if (usable && _face.State(usbId, connected) == CameraState.On) camerasOn |= CameraSet.Face;
        if (_parts.EyeCamera.State(eyeConnected, markerRunning) == CameraState.On) camerasOn |= CameraSet.Eye;
        var snapshot = Snapshot(now, camerasOn);
        var decision = _rules.Next(snapshot, Settings, now);
        if (decision.DropCause != _dropCause)
        {
            _dropCause = decision.DropCause;
            var trial = _rules.Trial;
            Trace.TraceInformation(
                "frame drop cause: {0} (before {1:F0}%, cameras off {2:F0}%, imu loss {3})",
                trial.Cause.ToString().ToLowerInvariant(), trial.Before, trial.After,
                snapshot.ImuLoss is { } loss ? loss.ToString(CultureInfo.InvariantCulture) : "unknown");
        }

        if (steamvr) _fan.Update(decision.FanPercent, now);
        else _fan.Release(SavedFanSpeed);
        if (usable) _face.Apply(usbId, decision.Face.On);
        _parts.EyeCamera.Apply(decision.Eye.On);
        var face = usable || !connected ? _face.State(usbId, connected)
            : usb == Registration.Pending ? CameraState.Pending : CameraState.Unregistered;
        return new AppState(snapshot, decision, steamvr, _cameras, face,
            _parts.EyeCamera.State(eyeConnected, markerRunning), _fan.Overridden,
            _temp.History(now), usb, _parts.EyeCamera.Registration);
    }

    private Snapshot Snapshot(double now, CameraSet camerasOn)
    {
        var vrchatRunning = _processes.ContainsKey(VrchatExe);
        foreach (var line in _tempTail.Poll().Lines) _temp.Feed(line, now);
        var loss = _loss;
        foreach (var line in _lossTail.Poll().Lines)
            if (loss is not null) loss.Feed(line, now);
        var room = _vrchatLog.Poll();
        return new Snapshot
        {
            VrchatRunning = vrchatRunning,
            Muted = vrchatRunning ? _parts.VrchatParams.Muted : null,
            Afk = vrchatRunning ? _parts.VrchatParams.Afk : null,
            Others = vrchatRunning ? room.Others : null,
            Loading = room.Loading && vrchatRunning,
            BoardTemp = _temp.Value(now),
            ForecastTemp = _temp.Forecast(now),
            ImuLoss = loss?.Value(now),
            FrameDrop = _frameDrop,
            FaceRunning = camerasOn.Has(Camera.Face),
            EyeRunning = camerasOn.Has(Camera.Eye),
        };
    }

    private Registration UsbRegistration()
    {
        if (_usbInstalling || !_usbChecked) return Registration.Pending;
        if (_usbInstalled) return Registration.On;
        return _face.UsesUsb(Settings.FaceCamera) ? Registration.Unregistered : Registration.Unused;
    }

    /// <summary>The speed set in the official utility.</summary>
    private int SavedFanSpeed()
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(_parts.BeyondFolder, "beyond_settings.json")));
            if (root?["fan_speed"] is JsonValue value)
            {
                if (value.TryGetValue<double>(out var number) && double.IsFinite(number)) return (int)number;
                if (value.TryGetValue<string>(out var text)
                    && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                      or InvalidOperationException or ArgumentException)
        {
            // The utility's settings may be missing or unreadable: use the default speed.
        }
        return DefaultFan;
    }

    private bool UsbIsBack(string usbId)
    {
        var watch = Stopwatch.StartNew();
        while (_parts.UsbSwitch.State(usbId) == CameraState.Pending && watch.Elapsed.TotalSeconds < UsbBackS)
            Thread.Sleep(100);
        return _parts.UsbSwitch.State(usbId) == CameraState.On;
    }

    /// <summary>Add or remove the elevated helper. Asks for administrator rights, so it runs aside.</summary>
    public void RegisterUsb(bool on)
    {
        var usbId = Settings.FaceCamera;
        if (_usbInstalling) return;
        if (!on) _face.Apply(usbId, true); // not possible afterwards
        _usbInstalling = true;
        _ = Task.Run(() =>
        {
            try
            {
                if (on) _parts.UsbSwitch.Install();
                else if (UsbIsBack(usbId)) _parts.UsbSwitch.Uninstall();
                _usbInstalled = _parts.UsbSwitch.Installed();
                _usbChecked = true;
                if (on) RecoverUsb();
            }
            catch (Exception e)
            {
                Trace.TraceError($"USB registration failed: {e}");
            }
            finally
            {
                _usbInstalling = false;
            }
        });
    }

    public void RegisterEye(bool on) => _parts.EyeCamera.Register(on);

    /// <summary>Tell SteamVR whether to start this app. Repeated on every connection, because SteamVR
    /// forgets it now and then, and because the setting may change while SteamVR is closed.</summary>
    public void ApplyAutostart() => _ = Task.Run(() =>
    {
        try
        {
            _parts.SetAutostart(Settings.SteamVrAutostart);
        }
        catch (Exception e)
        {
            Trace.TraceError($"SteamVR registration failed: {e}");
        }
    });

    /// <summary>Give every device back.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _fan.Release(SavedFanSpeed);
        _parts.VrClient.EventReceived -= OnVrEvent;
        // Windows may cut a shutdown short, so what survives a restart comes first.
        _parts.UsbSwitch.Dispose();
        _parts.EyeCamera.Dispose();
        _parts.VrClient.Dispose();
        _parts.VrchatParams.Dispose();
    }
}
