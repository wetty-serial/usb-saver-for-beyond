using System.Text.RegularExpressions;

namespace UsbSaverForBeyond.Devices;

/// <summary>Connected USB devices that run on the Windows camera driver.</summary>
internal static class UsbCameras
{
    private const uint DeviceDesc = 0x1; // CM_DRP_DEVICEDESC
    private const uint Service = 0x5; // CM_DRP_SERVICE
    private const uint FriendlyName = 0xD; // CM_DRP_FRIENDLYNAME
    private static readonly Regex UsbIdPattern =
        new(@"\AUSB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static IReadOnlyList<UsbCamera> List()
    {
        var cm = Cm.Instance;
        var found = new Dictionary<string, UsbCamera>();
        foreach (var deviceId in cm.UsbDeviceIds())
        {
            if (cm.Locate(deviceId, 0) is not uint node) continue;
            if (!cm.Property(node, Service).Equals("usbvideo", StringComparison.OrdinalIgnoreCase)) continue;
            var match = UsbIdPattern.Match(deviceId);
            if (!match.Success) continue;
            var usbId = $"{match.Groups[1].Value}:{match.Groups[2].Value}".ToUpperInvariant();
            var name = cm.Property(node, FriendlyName);
            if (name.Length == 0) name = cm.Property(node, DeviceDesc);
            if (name.Length == 0) name = usbId;
            found[usbId] = new UsbCamera(name, usbId);
        }
        return [.. found.Values.OrderBy(camera => camera.Name, StringComparer.Ordinal)];
    }
}
