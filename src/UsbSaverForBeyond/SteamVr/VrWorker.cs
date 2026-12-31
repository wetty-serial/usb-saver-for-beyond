using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Valve.VR;

namespace UsbSaverForBeyond;

/// <summary>Owns OpenVR and the dashboard overlay. Every method runs on one thread.</summary>
internal sealed class Worker
{
    public const string AppKey = "serial.UsbSaverForBeyond";
    public const string OverlayName = "USB Saver for Beyond";
    public const string FaceSection = "driver_sranipatch";
    public const string FaceKey = "runServer";
    public const double StatsS = 2.0;
    public const double VisibleHz = 60.0;
    public const double HiddenHz = 10.0;

    private const int MaxTrackedDeviceCount = 64;

    private readonly IOpenVr _ovr;
    private readonly Action<VrEvent> _emit;
    private readonly string _marker;
    private readonly FrameDropWindow _drop = new();
    private IVrSystem? _system;
    private IVrOverlay? _overlay;
    private IVrSettings? _settings;
    private IVrCompositor? _compositor;
    private ulong _handle;
    private ulong _thumbnail;
    private bool _initialized;
    private FaceGuard? _guard;
    private bool _visible;
    private PendingFrame? _frame;
    private int _width;
    private int _height;
    private (double X, double Y) _mouse;
    private double? _nextStats;
    private IOverlayRenderer? _renderer;

    public Worker(IOpenVr ovr, Action<VrEvent> emit, string? marker = null, IOverlayRenderer? renderer = null)
    {
        _ovr = ovr;
        _emit = emit;
        _marker = marker ?? DefaultMarkerPath();
        _renderer = renderer;
    }

    public bool Visible => _visible;

    /// <summary>Where a face camera turned off by this app is remembered across a crash.</summary>
    public static string DefaultMarkerPath()
    {
        var baseFolder = Environment.GetEnvironmentVariable("APPDATA");
        if (string.IsNullOrEmpty(baseFolder))
            baseFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Roaming");
        return Path.Combine(baseFolder, "UsbSaverForBeyond", "sranipatch_off.flag");
    }

    /// <summary>Connect to SteamVR and create the overlay. Returns 0 on success, or the exit code.</summary>
    public int Connect()
    {
        IVrSystem? system;
        try
        {
            system = _ovr.Init(EVRApplicationType.VRApplication_Overlay);
        }
        catch (Exception e)
        {
            Trace.TraceError("openvr init failed: {0}: {1}", e.GetType().Name, e.Message);
            return 2;
        }
        if (system is null)
        {
            Trace.TraceError("openvr init failed: no system interface");
            return 2;
        }
        _system = system;
        _initialized = true;
        try
        {
            var overlay = _ovr.VROverlay();
            _overlay = overlay;
            _settings = Optional(() => _ovr.VRSettings(), "VRSettings");
            _compositor = Optional(() => _ovr.VRCompositor(), "VRCompositor");
            var (handle, thumbnail) = overlay.CreateDashboardOverlay(AppKey, OverlayName);
            _handle = handle;
            _thumbnail = thumbnail;
            overlay.SetOverlayWidthInMeters(handle, 2.0f);
            overlay.SetOverlayInputMethod(handle, VROverlayInputMethod.Mouse);
            var bounds = new VRTextureBounds_t { uMin = 0, vMin = 0, uMax = 1, vMax = 1 };
            overlay.SetOverlayTextureBounds(handle, ref bounds);
        }
        catch (Exception e)
        {
            Trace.TraceError("dashboard overlay setup failed: {0}: {1}", e.GetType().Name, e.Message);
            return 1;
        }
        _guard = new FaceGuard(_marker, ReadFace, WriteFace);
        _guard.Recover();
        _emit(new VrEvent.Hello(HmdSerial(system), _guard.Value is not null));
        return 0;
    }

    /// <summary>Apply one decoded stdin command. Returns true when the worker should stop.</summary>
    public bool HandleCommand(VrCommand command)
    {
        switch (command)
        {
            case VrCommand.Face face:
                CommandFace(face.On);
                break;
            case VrCommand.Frame frame:
                CommandFrame(frame);
                break;
            case VrCommand.Icon icon:
                CommandIcon(icon.Path);
                break;
            case VrCommand.Quit:
                return true;
            case VrCommand.Unknown unknown:
                Trace.TraceWarning("ignoring unknown command {0}", unknown.Name);
                break;
            default:
                throw new InvalidOperationException($"unknown command {command.GetType().Name}");
        }
        return false;
    }

    /// <summary>Poll SteamVR once, show a pending frame while visible and emit stats every 2 s.</summary>
    public bool Tick(double now)
    {
        if (PollEvents()) return true;
        PollVisible();
        if (_visible && _frame is { } frame)
        {
            _frame = null;
            Show(frame);
        }
        if (_nextStats is null || now >= _nextStats)
        {
            EmitStats(now);
            _nextStats = now + StatsS;
        }
        return false;
    }

    /// <summary>Give the face camera back, remove the overlay and shut OpenVR down. Safe twice.</summary>
    public void Close()
    {
        _guard?.Restore();
        var overlay = _overlay;
        ulong[] handles = _handle != 0 ? [_handle] : [];  // its thumbnail goes with it
        _overlay = null;
        _handle = 0;
        _thumbnail = 0;
        if (overlay is not null)
        {
            foreach (var handle in handles)
            {
                try
                {
                    overlay.DestroyOverlay(handle);
                }
                catch (Exception e)
                {
                    Trace.TraceWarning("destroyOverlay failed: {0}: {1}", e.GetType().Name, e.Message);
                }
            }
        }
        var renderer = _renderer;
        _renderer = null;
        if (renderer is not null)
        {
            try
            {
                renderer.Dispose();
            }
            catch (Exception e)
            {
                Trace.TraceWarning("Direct3D cleanup failed: {0}: {1}", e.GetType().Name, e.Message);
            }
        }
        if (_initialized)
        {
            _initialized = false;
            try
            {
                _ovr.Shutdown();
            }
            catch (Exception e)
            {
                Trace.TraceWarning("openvr shutdown failed: {0}: {1}", e.GetType().Name, e.Message);
            }
        }
    }

    private static T? Optional<T>(Func<T> getter, string name) where T : class
    {
        try
        {
            return getter();
        }
        catch (Exception e)
        {
            Trace.TraceWarning("{0} unavailable: {1}: {2}", name, e.GetType().Name, e.Message);
            return null;
        }
    }

    private void CommandFace(bool? on)
    {
        if (on is null)
        {
            Trace.TraceWarning("ignoring face command without a bool 'on'");
            return;
        }
        if (_guard is null) return;
        if (on.Value) _guard.On();
        else _guard.Off();
    }

    /// <summary>The button in the dashboard bar; without an image it is blank.</summary>
    private void CommandIcon(string? path)
    {
        if (path is null)
        {
            Trace.TraceWarning("ignoring icon command without a path");
            return;
        }
        try
        {
            _overlay!.SetOverlayFromFile(_thumbnail, path);
        }
        catch (Exception e)
        {
            Trace.TraceWarning("dashboard icon failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }

    private void CommandFrame(VrCommand.Frame command)
    {
        if (command.Name is null || command.Width is not > 0 || command.Height is not > 0
            || command.Slot is not (0 or 1))
        {
            Trace.TraceWarning("ignoring malformed frame command");
            return;
        }
        var name = command.Name;
        var width = command.Width.Value;
        var height = command.Height.Value;
        var slot = command.Slot.Value;
        var size = (long)width * height * 4;
        MemoryMappedFile mapping;
        try
        {
            mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or System.Security.SecurityException)
        {
            Trace.TraceWarning("frame shared memory '{0}' unavailable: {1}", name, e.Message);
            return;
        }
        byte[] data;
        try
        {
            using (mapping)
            {
                using var view = mapping.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
                var offset = (long)slot * size;
                if (view.Length < offset + size)
                {
                    Trace.TraceWarning("frame shared memory '{0}' is too small", name);
                    return;
                }
                view.Seek(offset, SeekOrigin.Begin);
                data = new byte[size];
                view.ReadExactly(data);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace.TraceWarning("cannot read frame shared memory '{0}': {1}: {2}", name, e.GetType().Name, e.Message);
            return;
        }
        _frame = new PendingFrame(data, width, height);
        if (width != _width || height != _height)
        {
            _width = width;
            _height = height;
            SetMouseScale(width, height);
        }
    }

    private bool? ReadFace()
    {
        if (_settings is null) return null;
        try
        {
            return _settings.GetBool(FaceSection, FaceKey);
        }
        catch (Exception)
        {
            // The setting has no default until SteamVR has seen it.
            return null;
        }
    }

    private bool WriteFace(bool on)
    {
        if (_settings is null)
        {
            Trace.TraceWarning("cannot write runServer: VRSettings unavailable");
            return false;
        }
        try
        {
            _settings.SetBool(FaceSection, FaceKey, on);
            return true;
        }
        catch (Exception e)
        {
            Trace.TraceWarning("cannot set runServer={0}: {1}: {2}", on, e.GetType().Name, e.Message);
            return false;
        }
    }

    private void SetMouseScale(int width, int height)
    {
        try
        {
            var scale = new HmdVector2_t { v0 = width, v1 = height };
            _overlay!.SetOverlayMouseScale(_handle, ref scale);
        }
        catch (Exception e)
        {
            Trace.TraceWarning("setOverlayMouseScale failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }

    private bool PollEvents()
    {
        var size = (uint)Marshal.SizeOf<VREvent_t>();
        while (true)
        {
            var evt = new VREvent_t();
            if (!_overlay!.PollNextOverlayEvent(_handle, ref evt, size)) break;
            var kind = (EVREventType)evt.eventType;
            if (kind is EVREventType.VREvent_MouseMove or EVREventType.VREvent_MouseButtonDown or EVREventType.VREvent_MouseButtonUp)
            {
                MouseEvent(kind, evt);
            }
            else if (kind == EVREventType.VREvent_MouseLeave && _height > 0)
            {
                _emit(new VrEvent.Laser(LaserKind.Leave, _mouse.X, _mouse.Y));
            }
            else if (kind == EVREventType.VREvent_Quit)
            {
                AckQuit();
                return true;
            }
        }
        while (true)
        {
            var evt = new VREvent_t();
            if (!_system!.PollNextEvent(ref evt, size)) break;
            if ((EVREventType)evt.eventType == EVREventType.VREvent_Quit)
            {
                AckQuit();
                return true;
            }
        }
        return false;
    }

    private void MouseEvent(EVREventType kind, in VREvent_t evt)
    {
        if (_height <= 0) return;
        var x = (double)evt.data.mouse.x;
        var y = LaserY(evt.data.mouse.y, _height);
        _mouse = (x, y);
        var name = kind switch
        {
            EVREventType.VREvent_MouseMove => LaserKind.Move,
            EVREventType.VREvent_MouseButtonDown => LaserKind.Down,
            EVREventType.VREvent_MouseButtonUp => LaserKind.Up,
            _ => throw new InvalidOperationException($"not a mouse event: {kind}"),
        };
        _emit(new VrEvent.Laser(name, x, y));
    }

    /// <summary>With a DirectX texture the overlay origin is at the bottom left, while the app counts y from the top.</summary>
    private static double LaserY(double y, int height) => height - y;

    private void AckQuit()
    {
        _emit(new VrEvent.Quit());  // the app must not reconnect until SteamVR has ended
        try
        {
            _system!.AcknowledgeQuit_Exiting();
        }
        catch (Exception e)
        {
            Trace.TraceWarning("acknowledgeQuit_Exiting failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }

    private void PollVisible()
    {
        bool visible;
        try
        {
            visible = _overlay!.IsOverlayVisible(_handle);
        }
        catch (Exception e)
        {
            Trace.TraceWarning("isOverlayVisible failed: {0}: {1}", e.GetType().Name, e.Message);
            return;
        }
        if (visible == _visible) return;
        _visible = visible;
        _emit(new VrEvent.Visible(visible));
    }

    private void Show(PendingFrame frame)
    {
        try
        {
            if (_renderer is null)
            {
                _system!.GetDxgiOutputInfo(out var adapterIndex);
                _renderer = D3D11OverlayRenderer.Create(adapterIndex);
            }
            var handle = _renderer.Upload(frame.Width, frame.Height, frame.Data);
            var texture = new Texture_t { handle = handle, eType = ETextureType.DirectX, eColorSpace = EColorSpace.Auto };
            _renderer.Flush(); // SteamVR reads the texture on its own device
            _overlay!.SetOverlayTexture(_handle, ref texture);
        }
        catch (Exception e)
        {
            Trace.TraceWarning("overlay texture update failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }

    private void EmitStats(double now)
    {
        double? frameDrop = null;
        if (_compositor is not null)
        {
            try
            {
                var stats = new Compositor_CumulativeStats();
                _compositor.GetCumulativeStats(ref stats, (uint)Marshal.SizeOf<Compositor_CumulativeStats>());
                // When the game is late, SteamVR shows its last frame again: usually moved to the new
                // head pose ("reprojected"), rarely as it was ("dropped"). Both are a lost frame.
                var dropped = stats.m_nNumDroppedFrames;
                frameDrop = _drop.Update(now, stats.m_nNumFramePresents + dropped, stats.m_nNumReprojectedFrames + dropped);
            }
            catch (Exception e)
            {
                Trace.TraceWarning("compositor stats failed: {0}: {1}", e.GetType().Name, e.Message);
            }
        }
        var faceOn = _guard?.Refresh();
        _emit(new VrEvent.Stats(frameDrop, faceOn));
    }

    private string? HmdSerial(IVrSystem system)
    {
        for (uint index = 0; index < MaxTrackedDeviceCount; index++)
        {
            try
            {
                if (system.GetTrackedDeviceClass(index) == ETrackedDeviceClass.HMD)
                {
                    var serial = system.GetStringTrackedDeviceProperty(index, ETrackedDeviceProperty.Prop_SerialNumber_String);
                    if (!string.IsNullOrEmpty(serial)) return serial;
                }
            }
            catch (Exception)
            {
                // An empty device slot or a fake that throws for it; another index can still be the HMD.
            }
        }
        return null;
    }

    internal readonly record struct PendingFrame(byte[] Data, int Width, int Height);
}

/// <summary>The --vr-worker role: JSON lines on the standard streams around a Worker.</summary>
internal static class VrWorker
{
    private sealed record StdinLine(string? Text);

    /// <summary>Production entry: real OpenVR and the process's standard streams.</summary>
    public static int Run()
    {
        var utf8 = new UTF8Encoding(false, false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        using var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
        Console.SetError(error);
        // Warnings go to stderr for the parent to log; a file logger already set up stays.
        if (Trace.Listeners.Count == 1 && Trace.Listeners[0] is DefaultTraceListener)
        {
            Trace.Listeners.Clear();
            Trace.Listeners.Add(new TextWriterTraceListener(error));
            Trace.AutoFlush = true;
        }
        return Run(new OpenVr(), null, input, ev => output.WriteLine(VrProtocol.Encode(ev)));
    }

    /// <summary>The loop with anything replaceable passed in.</summary>
    internal static int Run(IOpenVr ovr, string? marker, TextReader stdin, Action<VrEvent> emit,
        IOverlayRenderer? renderer = null, Func<double>? clock = null)
    {
        clock ??= () => Monotonic.Now;
        var worker = new Worker(ovr, emit, marker, renderer);
        int code;
        try
        {
            code = worker.Connect();
        }
        catch (Exception e)
        {
            Trace.TraceError("worker start failed: {0}: {1}", e.GetType().Name, e.Message);
            worker.Close();
            return 1;
        }
        if (code != 0)
        {
            worker.Close();
            return code;
        }

        var commands = new BlockingCollection<StdinLine>();
        var reader = new Thread(() => ReadCommands(stdin, commands)) { IsBackground = true, Name = "vr-worker-stdin" };
        reader.Start();
        var nextTick = clock();
        code = 0;
        try
        {
            while (true)
            {
                if (Drain(worker, commands)) break;
                var now = clock();
                if (now >= nextTick)
                {
                    if (worker.Tick(now)) break;
                    nextTick = now + (worker.Visible ? 1.0 / Worker.VisibleHz : 1.0 / Worker.HiddenHz);
                }
                var timeout = Math.Max(0.0, nextTick - clock());
                if (timeout > 0)
                {
                    if (!commands.TryTake(out var item, TimeSpan.FromSeconds(timeout))) continue;
                    if (HandleItem(worker, item.Text)) break;
                }
                else
                {
                    if (!commands.TryTake(out var item, 0)) continue;
                    if (HandleItem(worker, item.Text)) break;
                }
            }
        }
        catch (Exception e)
        {
            Trace.TraceError("worker loop failed: {0}: {1}", e.GetType().Name, e.Message);
            code = 1;
        }
        finally
        {
            worker.Close();
        }
        return code;
    }

    private static void ReadCommands(TextReader stream, BlockingCollection<StdinLine> commands)
    {
        try
        {
            string? line;
            while ((line = stream.ReadLine()) is not null) commands.Add(new StdinLine(line));
        }
        catch (Exception e)
        {
            Trace.TraceWarning("stdin read failed: {0}: {1}", e.GetType().Name, e.Message);
        }
        finally
        {
            commands.Add(new StdinLine(null));
        }
    }

    private static bool Drain(Worker worker, BlockingCollection<StdinLine> commands)
    {
        while (commands.TryTake(out var item, 0))
        {
            if (HandleItem(worker, item.Text)) return true;
        }
        return false;
    }

    private static bool HandleItem(Worker worker, string? item)
    {
        if (item is null) return true;  // end of stdin
        var text = item.Trim();
        if (text.Length == 0) return false;
        if (!VrProtocol.TryParseCommand(text, out var command))
        {
            Trace.TraceWarning("ignoring malformed command: {0}", text.Length > 160 ? text[..160] : text);
            return false;
        }
        return worker.HandleCommand(command!);
    }
}
