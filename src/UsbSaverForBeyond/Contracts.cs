// The types that the parts share. `now` is always monotonic seconds and always an argument.
namespace UsbSaverForBeyond;

public enum Camera { Face, Eye }

public enum Mode { Auto, On, Off }

public enum FanMode { Auto, Manual }

public enum Reason { Normal, Alone, Manual, Temperature, ImuLoss, FrameDrop, Trial }

public enum FanReason { Normal, MicUnused, Forecast, Alone, Manual }

/// <summary>What makes frames drop. Suspected: turning the cameras off helped once.</summary>
public enum DropCause { Unknown, Testing, Suspected, Camera, Other }

public enum CameraState { On, Off, Pending, Error, Missing, Unregistered }

/// <summary>Something set up once outside of the app. Unused: not needed with the current settings.</summary>
public enum Registration { Unused, On, Pending, Unregistered }

/// <summary>One monitoring result. null means unknown. ImuLoss and FrameDrop are percentages.</summary>
public sealed record Snapshot
{
    public bool VrchatRunning { get; init; }
    public bool? Muted { get; init; }
    public bool? Afk { get; init; }
    public int? Others { get; init; }
    public bool Loading { get; init; }
    public double? BoardTemp { get; init; }
    /// <summary>In five minutes, if the trend goes on.</summary>
    public double? ForecastTemp { get; init; }
    public double? ImuLoss { get; init; }
    public double? FrameDrop { get; init; }
    public bool FaceRunning { get; init; }
    public bool EyeRunning { get; init; }

    public bool IsRunning(Camera camera) => camera == Camera.Face ? FaceRunning : EyeRunning;
}

public readonly record struct CameraDecision(bool On, Reason Reason);

public sealed record Decision(
    int FanPercent, FanReason FanReason, CameraDecision Face, CameraDecision Eye, DropCause DropCause);

public sealed record UsbCamera(string Name, string UsbId);

/// <summary>Age in seconds before now.</summary>
public readonly record struct TempSample(double Age, double Celsius);

/// <summary>Everything the screen shows.</summary>
public sealed record AppState(
    Snapshot Snapshot, Decision Decision, bool SteamVrRunning, IReadOnlyList<UsbCamera> Cameras,
    CameraState Face, CameraState Eye, int? FanOverridden, IReadOnlyList<TempSample> Temps,
    Registration Usb, Registration EyeRegistration);

public static class UsbIds
{
    public const string Eye = "35BD:0202";
    public const string ViveFacialTracker = "0BB4:0321";
}

public interface IFan
{
    /// <summary>The last fan command the headset received from any app, or null.</summary>
    int? Read();
    bool Send(int percent);
}

public interface IVrchatParams : IDisposable
{
    bool? Muted { get; }
    bool? Afk { get; }
    /// <summary>processId is null while VRChat does not run; then both values are null.</summary>
    void Follow(int? processId);
}

/// <summary>Turns USB cameras off and on through an elevated helper. No method blocks except Installed, Install and Uninstall.</summary>
public interface IUsbSwitch : IDisposable
{
    bool Installed();
    bool Install();
    bool Uninstall();
    void Request(string usbId, bool on);
    /// <summary>On, Off, Pending or Error.</summary>
    CameraState State(string usbId);
    /// <summary>True when a helper that was killed has left a camera off.</summary>
    bool HasLeftovers();
}

public interface IEyeCamera : IDisposable
{
    bool Registered { get; }
    Registration Registration { get; }
    /// <summary>Read the registration again.</summary>
    void Refresh();
    /// <summary>Repair the start entry after the app has moved. Does nothing while unregistered.</summary>
    void UpdateLogonEntry();
    void Register(bool on);
    void Apply(bool on);
    CameraState State(bool connected, bool markerRunning);
}

public enum LaserKind { Move, Down, Up, Leave }

/// <summary>What the SteamVR child process reports.</summary>
public abstract record VrEvent
{
    public sealed record Hello(string? HmdSerial, bool Sranipatch) : VrEvent;
    public sealed record Stats(double? FrameDrop, bool? FaceOn) : VrEvent;
    public sealed record Visible(bool On) : VrEvent;
    /// <summary>Pixels of the frame, y from the top.</summary>
    public sealed record Laser(LaserKind Kind, double X, double Y) : VrEvent;
    /// <summary>SteamVR is ending: do not connect to this instance again.</summary>
    public sealed record Quit : VrEvent;
    /// <summary>The child process has ended.</summary>
    public sealed record Gone : VrEvent;
}

public interface IVrClient : IDisposable
{
    /// <summary>Raised on a background thread.</summary>
    event Action<VrEvent>? EventReceived;
    /// <summary>Call every second. Starts the child when SteamVR runs and no child is alive.</summary>
    void EnsureRunning(bool steamVrRunning, double now);
    void SetFace(bool on);
    void SetIcon(string pngPath);
    /// <summary>BGRA with premultiplied alpha, 4 bytes per pixel, top row first, no padding.</summary>
    void SendFrame(ReadOnlySpan<byte> pixels, int width, int height);
}

/// <summary>What the screen needs from the engine. Call from one thread only.</summary>
public interface IEngine
{
    Settings Settings { get; }
    AppState Tick(double now);
    void RegisterUsb(bool on);
    void RegisterEye(bool on);
    void ApplyAutostart();
}
