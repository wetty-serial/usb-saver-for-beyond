using System.Diagnostics;
using System.IO;

namespace UsbSaverForBeyond.Devices;

/// <summary>Takes back everything that was registered outside of the app's own folder.</summary>
internal static class Uninstall
{
    internal static int Run(Action<bool> setAutostart, string faceCamera) => Run(
        setAutostart,
        faceCamera,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        new UsbSwitch(),
        new EyeHost());

    internal static int Run(Action<bool> setAutostart, string faceCamera, string localAppData, IUsbSwitch usb, IEyeHost eyeHost)
    {
        var folder = OpenVrPaths.BeyondFolder(localAppData);
        // The administrator prompt comes first: when it is refused, nothing has changed yet.
        var usbDone = Step("USB helper", () => RemoveHelper(usb, faceCamera));
        usb.Dispose();
        if (!usbDone) return 1;
        var eyeDone = Step("eye camera", () =>
        {
            if (EyeCamera.IsRegistered(Path.Combine(folder, "beyond_settings.json")))
                EyeCamera.RegisterUtility(folder, false, eyeHost);
            else
                eyeHost.DeleteLogonEntry(); // the utility may have forgotten the marker on its own
            return true;
        });
        Step("SteamVR", () =>
        {
            setAutostart(false); // works only while SteamVR runs
            return true;
        });
        return eyeDone ? 0 : 1;
    }

    private static bool RemoveHelper(IUsbSwitch usb, string faceCamera)
    {
        if (!usb.Installed()) return true;
        if (usb.HasLeftovers())
        {
            usb.Request(faceCamera, true); // a helper that starts enables what a killed one has left off
            for (var i = 0; i < 150 && usb.State(faceCamera) == CameraState.Pending; i++) Thread.Sleep(100);
        }
        return usb.Uninstall();
    }

    private static bool Step(string name, Func<bool> action)
    {
        try
        {
            return action();
        }
        catch (Exception e)
        {
            Trace.TraceError($"uninstall, {name}: {e}");
            return false;
        }
    }
}
