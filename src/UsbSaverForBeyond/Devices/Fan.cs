using System.Runtime.InteropServices;

namespace UsbSaverForBeyond.Devices;

/// <summary>The real fan over HID. Unplugged means null or false, never an exception.</summary>
internal sealed unsafe partial class BeyondFan : IFan
{
    private const byte Fan = 0x46;
    private const int Low = 40;
    private const int High = 100;
    private const int ReportSize = 65;
    private const nint InvalidHandle = -1;
    private static readonly Guid HidGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030");

    private string? _path;

    public int? Read()
    {
        var report = new byte[ReportSize];
        return Transfer(read: true, report) && report[1] == Fan ? report[2] : null;
    }

    public bool Send(int percent)
    {
        var report = new byte[ReportSize];
        report[1] = Fan;
        report[2] = (byte)Math.Clamp(percent, Low, High);
        return Transfer(read: false, report);
    }

    private bool Transfer(bool read, byte[] report)
    {
        _path ??= FindPath();
        if (_path is null) return false;
        var handle = CreateFileW(_path, 0xC0000000, 3, 0, 3, 0, 0); // GENERIC_READ | GENERIC_WRITE, OPEN_EXISTING
        var done = false;
        if (handle != InvalidHandle)
        {
            fixed (byte* data = report)
            {
                done = (read
                    ? HidD_GetFeature(handle, data, (uint)report.Length)
                    : HidD_SetFeature(handle, data, (uint)report.Length)) != 0;
            }
            CloseHandle(handle);
        }
        if (!done) _path = null; // look it up again: it changes with the USB port
        return done;
    }

    private static string? FindPath() =>
        Cm.Instance.DeviceInterfaces(HidGuid)
            .Where(path => path.Contains("vid_35bd&pid_0101", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(path => FeatureSize(path) == ReportSize);

    private static int FeatureSize(string path)
    {
        var handle = CreateFileW(path, 0, 3, 0, 3, 0, 0);
        if (handle == InvalidHandle) return 0;
        try
        {
            nint data;
            if (HidD_GetPreparsedData(handle, &data) == 0) return 0;
            try
            {
                HidpCaps caps = default;
                HidP_GetCaps(data, &caps);
                return caps.FeatureReportByteLength;
            }
            finally
            {
                HidD_FreePreparsedData(data);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        public fixed ushort Reserved[27];
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
    private static partial int CloseHandle(nint handle);

    [LibraryImport("hid.dll", EntryPoint = "HidD_GetPreparsedData")]
    private static partial byte HidD_GetPreparsedData(nint handle, nint* data);

    [LibraryImport("hid.dll", EntryPoint = "HidD_FreePreparsedData")]
    private static partial byte HidD_FreePreparsedData(nint data);

    [LibraryImport("hid.dll", EntryPoint = "HidP_GetCaps")]
    private static partial int HidP_GetCaps(nint data, HidpCaps* caps);

    [LibraryImport("hid.dll", EntryPoint = "HidD_SetFeature")]
    private static partial byte HidD_SetFeature(nint handle, byte* report, uint length);

    [LibraryImport("hid.dll", EntryPoint = "HidD_GetFeature")]
    private static partial byte HidD_GetFeature(nint handle, byte* report, uint length);
}
