using System.Runtime.InteropServices;

namespace UsbSaverForBeyond.Devices;

/// <summary>The cfgmgr32 calls behind the device code. Tests pass a subclass to WindowsPnp to see the calls.</summary>
internal unsafe partial class Cm
{
    internal static Cm Instance { get; } = new();

    private const uint PresentUsb = 0x1 | 0x100; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT

    public virtual uint? Locate(string deviceId, uint flags)
    {
        uint node = 0;
        return CM_Locate_DevNodeW(&node, deviceId, flags) == 0 ? node : null;
    }

    public virtual string Property(uint node, uint code)
    {
        const int length = 256;
        char* buffer = stackalloc char[length];
        uint size = length * sizeof(char);
        return CM_Get_DevNode_Registry_PropertyW(node, code, null, buffer, &size, 0) == 0
            ? new string(buffer)
            : "";
    }

    public virtual int Disable(uint node) => (int)CM_Disable_DevNode(node, 0);

    public virtual int Enable(uint node) => (int)CM_Enable_DevNode(node, 0);

    public virtual IReadOnlyList<string> UsbDeviceIds()
    {
        uint size = 0;
        if (CM_Get_Device_ID_List_SizeW(&size, "USB", PresentUsb) != 0) return [];
        var buffer = new char[Math.Max(size, 1)];
        fixed (char* text = buffer)
        {
            if (CM_Get_Device_ID_ListW("USB", text, size, PresentUsb) != 0) return [];
        }
        return [.. new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    public virtual IReadOnlyList<string> DeviceInterfaces(Guid interfaceClass)
    {
        var guid = interfaceClass;
        uint size = 0;
        if (CM_Get_Device_Interface_List_SizeW(&size, &guid, nint.Zero, 0) != 0) return [];
        var buffer = new char[Math.Max(size, 1)];
        fixed (char* text = buffer)
        {
            if (CM_Get_Device_Interface_ListW(&guid, nint.Zero, text, size, 0) != 0) return [];
        }
        return [.. new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint CM_Get_Device_ID_List_SizeW(uint* size, string? filter, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint CM_Get_Device_ID_ListW(string? filter, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint CM_Locate_DevNodeW(uint* node, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Registry_PropertyW")]
    private static unsafe partial uint CM_Get_DevNode_Registry_PropertyW(
        uint node, uint property, uint* registryType, char* buffer, uint* length, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Disable_DevNode")]
    private static partial uint CM_Disable_DevNode(uint node, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Enable_DevNode")]
    private static partial uint CM_Enable_DevNode(uint node, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    private static unsafe partial uint CM_Get_Device_Interface_List_SizeW(
        uint* size, Guid* interfaceClass, nint deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW")]
    private static unsafe partial uint CM_Get_Device_Interface_ListW(
        Guid* interfaceClass, nint deviceId, char* buffer, uint length, uint flags);
}
