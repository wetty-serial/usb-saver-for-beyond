using System.Text;
using Valve.VR;

namespace UsbSaverForBeyond;

/// <summary>The OpenVR entry points the worker uses. Fakes replace it in tests.</summary>
internal interface IOpenVr
{
    IVrSystem? Init(EVRApplicationType applicationType);
    void Shutdown();
    IVrOverlay VROverlay();
    IVrSettings VRSettings();
    IVrCompositor VRCompositor();
}

internal interface IVrSystem
{
    ETrackedDeviceClass GetTrackedDeviceClass(uint deviceIndex);
    string? GetStringTrackedDeviceProperty(uint deviceIndex, ETrackedDeviceProperty property);
    bool PollNextEvent(ref VREvent_t evt, uint size);
    void AcknowledgeQuit_Exiting();
    void GetDxgiOutputInfo(out int adapterIndex);
}

internal interface IVrOverlay
{
    (ulong Main, ulong Thumbnail) CreateDashboardOverlay(string key, string name);
    void DestroyOverlay(ulong handle);
    void SetOverlayWidthInMeters(ulong handle, float meters);
    void SetOverlayInputMethod(ulong handle, VROverlayInputMethod method);
    void SetOverlayTextureBounds(ulong handle, ref VRTextureBounds_t bounds);
    void SetOverlayMouseScale(ulong handle, ref HmdVector2_t scale);
    void SetOverlayTexture(ulong handle, ref Texture_t texture);
    void SetOverlayFromFile(ulong handle, string path);
    bool IsOverlayVisible(ulong handle);
    bool PollNextOverlayEvent(ulong handle, ref VREvent_t evt, uint size);
}

internal interface IVrSettings
{
    bool GetBool(string section, string key);
    void SetBool(string section, string key, bool value);
}

internal interface IVrCompositor
{
    void GetCumulativeStats(ref Compositor_CumulativeStats stats, uint size);
}

/// <summary>An overlay texture uploader. The real one is D3D11; tests pass a fake.</summary>
internal interface IOverlayRenderer : IDisposable
{
    IntPtr Upload(int width, int height, ReadOnlySpan<byte> pixels);
    void Flush();
}

/// <summary>The real OpenVR binding. Only VrWorker.Run() creates it; tests never touch it.</summary>
internal sealed class OpenVr : IOpenVr
{
    public IVrSystem? Init(EVRApplicationType applicationType)
    {
        var error = EVRInitError.None;
        var system = Valve.VR.OpenVR.Init(ref error, applicationType);
        if (error != EVRInitError.None) throw new InvalidOperationException($"OpenVR init failed: {error}");
        return system is null ? null : new OpenVrSystem(system);
    }

    public void Shutdown() => Valve.VR.OpenVR.Shutdown();

    public IVrOverlay VROverlay() =>
        new OpenVrOverlay(Valve.VR.OpenVR.Overlay ?? throw new InvalidOperationException("VROverlay unavailable"));

    public IVrSettings VRSettings() =>
        new OpenVrSettings(Valve.VR.OpenVR.Settings ?? throw new InvalidOperationException("VRSettings unavailable"));

    public IVrCompositor VRCompositor() =>
        new OpenVrCompositor(Valve.VR.OpenVR.Compositor ?? throw new InvalidOperationException("VRCompositor unavailable"));
}

internal sealed class OpenVrSystem(CVRSystem system) : IVrSystem
{
    public ETrackedDeviceClass GetTrackedDeviceClass(uint deviceIndex) => system.GetTrackedDeviceClass(deviceIndex);

    public string? GetStringTrackedDeviceProperty(uint deviceIndex, ETrackedDeviceProperty property)
    {
        var error = ETrackedPropertyError.TrackedProp_Success;
        var buffer = new StringBuilder(1024);
        system.GetStringTrackedDeviceProperty(deviceIndex, property, buffer, (uint)buffer.Capacity, ref error);
        return error == ETrackedPropertyError.TrackedProp_Success ? buffer.ToString() : null;
    }

    public bool PollNextEvent(ref VREvent_t evt, uint size) => system.PollNextEvent(ref evt, size);

    public void AcknowledgeQuit_Exiting() => system.AcknowledgeQuit_Exiting();

    public void GetDxgiOutputInfo(out int adapterIndex)
    {
        var index = -1;
        system.GetDXGIOutputInfo(ref index);
        adapterIndex = index;
    }
}

internal sealed class OpenVrOverlay(CVROverlay overlay) : IVrOverlay
{
    public (ulong Main, ulong Thumbnail) CreateDashboardOverlay(string key, string name)
    {
        ulong main = 0, thumbnail = 0;
        Check(overlay.CreateDashboardOverlay(key, name, ref main, ref thumbnail), "CreateDashboardOverlay");
        return (main, thumbnail);
    }

    public void DestroyOverlay(ulong handle) => Check(overlay.DestroyOverlay(handle), "DestroyOverlay");

    public void SetOverlayWidthInMeters(ulong handle, float meters) =>
        Check(overlay.SetOverlayWidthInMeters(handle, meters), "SetOverlayWidthInMeters");

    public void SetOverlayInputMethod(ulong handle, VROverlayInputMethod method) =>
        Check(overlay.SetOverlayInputMethod(handle, method), "SetOverlayInputMethod");

    public void SetOverlayTextureBounds(ulong handle, ref VRTextureBounds_t bounds) =>
        Check(overlay.SetOverlayTextureBounds(handle, ref bounds), "SetOverlayTextureBounds");

    public void SetOverlayMouseScale(ulong handle, ref HmdVector2_t scale) =>
        Check(overlay.SetOverlayMouseScale(handle, ref scale), "SetOverlayMouseScale");

    public void SetOverlayTexture(ulong handle, ref Texture_t texture) =>
        Check(overlay.SetOverlayTexture(handle, ref texture), "SetOverlayTexture");

    public void SetOverlayFromFile(ulong handle, string path) =>
        Check(overlay.SetOverlayFromFile(handle, path), "SetOverlayFromFile");

    public bool IsOverlayVisible(ulong handle) => overlay.IsOverlayVisible(handle);

    public bool PollNextOverlayEvent(ulong handle, ref VREvent_t evt, uint size) =>
        overlay.PollNextOverlayEvent(handle, ref evt, size);

    private static void Check(EVROverlayError error, string operation)
    {
        if (error != EVROverlayError.None) throw new InvalidOperationException($"{operation} failed: {error}");
    }
}

internal sealed class OpenVrSettings(CVRSettings settings) : IVrSettings
{
    public bool GetBool(string section, string key)
    {
        var error = EVRSettingsError.None;
        var value = settings.GetBool(section, key, ref error);
        return error == EVRSettingsError.None ? value : throw new InvalidOperationException($"cannot read {section}.{key}: {error}");
    }

    public void SetBool(string section, string key, bool value)
    {
        var error = EVRSettingsError.None;
        settings.SetBool(section, key, value, ref error);
        if (error != EVRSettingsError.None) throw new InvalidOperationException($"cannot set {section}.{key}: {error}");
    }
}

internal sealed class OpenVrCompositor(CVRCompositor compositor) : IVrCompositor
{
    public void GetCumulativeStats(ref Compositor_CumulativeStats stats, uint size) =>
        compositor.GetCumulativeStats(ref stats, size);
}
