using System.IO;
using UsbSaverForBeyond;
using Valve.VR;

namespace UsbSaverForBeyond.Tests;

internal sealed record FakeDevice(ETrackedDeviceClass Class, string Serial, string Model, bool Connected, int Role);

internal sealed class FakeSystem(List<FakeDevice> devices) : IVrSystem
{
    public List<FakeDevice> Devices { get; } = devices;
    public Queue<EVREventType> EventTypes { get; } = new();
    public int AckCalls { get; private set; }
    public int AdapterIndex { get; set; }

    private FakeDevice? DeviceAt(uint index) => index < (uint)Devices.Count ? Devices[(int)index] : null;

    public ETrackedDeviceClass GetTrackedDeviceClass(uint deviceIndex) =>
        DeviceAt(deviceIndex)?.Class ?? ETrackedDeviceClass.Invalid;

    public string? GetStringTrackedDeviceProperty(uint deviceIndex, ETrackedDeviceProperty property)
    {
        var device = DeviceAt(deviceIndex) ?? throw new InvalidOperationException("no such device");
        return property switch
        {
            ETrackedDeviceProperty.Prop_SerialNumber_String => device.Serial,
            ETrackedDeviceProperty.Prop_ModelNumber_String => device.Model,
            _ => throw new InvalidOperationException("unknown property"),
        };
    }

    public bool PollNextEvent(ref VREvent_t evt, uint size)
    {
        if (EventTypes.Count == 0) return false;
        evt.eventType = (uint)EventTypes.Dequeue();
        return true;
    }

    public void AcknowledgeQuit_Exiting() => AckCalls++;

    public void GetDxgiOutputInfo(out int adapterIndex) => adapterIndex = AdapterIndex;
}

internal sealed class FakeOverlay(bool visible = false) : IVrOverlay
{
    public List<(string Key, string Name)> Created { get; } = [];
    public (ulong Handle, float Meters)? WidthMeters { get; private set; }
    public (ulong Handle, VROverlayInputMethod Method)? InputMethod { get; private set; }
    public List<(ulong Handle, float X, float Y)> MouseScales { get; } = [];
    public (ulong Handle, float UMin, float VMin, float UMax, float VMax)? Bounds { get; private set; }
    public List<(ulong Handle, IntPtr Texture, ETextureType Type, EColorSpace ColorSpace)> Textures { get; } = [];
    public List<(ulong Handle, string Path)> Icons { get; } = [];
    public List<ulong> Destroyed { get; } = [];
    public bool Visible { get; set; } = visible;
    public Queue<(EVREventType Type, float X, float Y)> Events { get; } = new();

    public void Push(EVREventType type, float x = 0, float y = 0) => Events.Enqueue((type, x, y));

    public (ulong Main, ulong Thumbnail) CreateDashboardOverlay(string key, string name)
    {
        Created.Add((key, name));
        return (101, 202);
    }

    public void DestroyOverlay(ulong handle) => Destroyed.Add(handle);

    public void SetOverlayWidthInMeters(ulong handle, float meters) => WidthMeters = (handle, meters);

    public void SetOverlayInputMethod(ulong handle, VROverlayInputMethod method) => InputMethod = (handle, method);

    public void SetOverlayTextureBounds(ulong handle, ref VRTextureBounds_t bounds) =>
        Bounds = (handle, bounds.uMin, bounds.vMin, bounds.uMax, bounds.vMax);

    public void SetOverlayMouseScale(ulong handle, ref HmdVector2_t scale) => MouseScales.Add((handle, scale.v0, scale.v1));

    public void SetOverlayTexture(ulong handle, ref Texture_t texture) =>
        Textures.Add((handle, texture.handle, texture.eType, texture.eColorSpace));

    public void SetOverlayFromFile(ulong handle, string path) => Icons.Add((handle, path));

    public bool IsOverlayVisible(ulong handle) => Visible;

    public bool PollNextOverlayEvent(ulong handle, ref VREvent_t evt, uint size)
    {
        if (Events.Count == 0) return false;
        var item = Events.Dequeue();
        evt.eventType = (uint)item.Type;
        evt.data.mouse.x = item.X;
        evt.data.mouse.y = item.Y;
        return true;
    }
}

internal sealed class FakeSettings(bool runServer, bool readable = true) : IVrSettings
{
    public bool RunServer { get; set; } = runServer;
    public bool Readable { get; set; } = readable;
    public List<bool> Writes { get; } = [];

    public bool GetBool(string section, string key)
    {
        Assert.Equal((Worker.FaceSection, Worker.FaceKey), (section, key));
        if (!Readable) throw new InvalidOperationException("no default for the setting");
        return RunServer;
    }

    public void SetBool(string section, string key, bool value)
    {
        Assert.Equal((Worker.FaceSection, Worker.FaceKey), (section, key));
        Writes.Add(value);
        RunServer = value;
    }
}

internal sealed class FakeCompositor : IVrCompositor
{
    public uint Presents { get; set; }
    public uint Reprojected { get; set; }
    public int Calls { get; private set; }

    public void GetCumulativeStats(ref Compositor_CumulativeStats stats, uint size)
    {
        Calls++;
        stats = default;
        stats.m_nNumFramePresents = Presents;
        stats.m_nNumDroppedFrames = 0;
        stats.m_nNumReprojectedFrames = Reprojected;
    }
}

internal sealed class FakeRenderer : IOverlayRenderer
{
    public List<(int Width, int Height, byte[] Data)> Uploads { get; } = [];
    public int FlushCalls { get; private set; }
    public bool Closed { get; private set; }

    public IntPtr Upload(int width, int height, ReadOnlySpan<byte> pixels)
    {
        Uploads.Add((width, height, pixels.ToArray()));
        return new IntPtr(4242);
    }

    public void Flush() => FlushCalls++;

    public void Dispose() => Closed = true;
}

internal sealed class FakeOpenVr : IOpenVr
{
    public FakeOpenVr(bool runServer = true, bool readable = true, bool visible = false, List<FakeDevice>? devices = null)
    {
        System = new FakeSystem(devices ?? DefaultDevices());
        Overlay = new FakeOverlay(visible);
        Settings = new FakeSettings(runServer, readable);
        Compositor = new FakeCompositor();
    }

    public FakeSystem System { get; }
    public FakeOverlay Overlay { get; }
    public FakeSettings Settings { get; }
    public FakeCompositor Compositor { get; }
    public Exception? InitError { get; set; }
    public List<EVRApplicationType> InitCalls { get; } = [];
    public int ShutdownCalls { get; private set; }

    public IVrSystem? Init(EVRApplicationType applicationType)
    {
        InitCalls.Add(applicationType);
        if (InitError is not null) throw InitError;
        return System;
    }

    public void Shutdown() => ShutdownCalls++;

    public IVrOverlay VROverlay() => Overlay;

    public IVrSettings VRSettings() => Settings;

    public IVrCompositor VRCompositor() => Compositor;

    public static List<FakeDevice> DefaultDevices() =>
    [
        new(ETrackedDeviceClass.HMD, "LHR-HMD", "Beyond 2e", true, 0),
        new(ETrackedDeviceClass.Controller, "LHR-LEFT", "Knuckles Left", true, 1),
        new(ETrackedDeviceClass.Controller, "LHR-RIGHT", "Knuckles Right", false, 2),
        new(ETrackedDeviceClass.GenericTracker, "LHR-TRACK", "Tracker", true, 0),
        new(ETrackedDeviceClass.TrackingReference, "LHB-BASE", "Base Station", true, 0),
    ];
}

internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"bc-vr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of test files.
        }
    }
}
