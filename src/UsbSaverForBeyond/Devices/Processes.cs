using System.Runtime.InteropServices;

namespace UsbSaverForBeyond.Devices;

/// <summary>The running processes through a Toolhelp32 snapshot, without a third-party dependency.</summary>
internal static unsafe partial class Processes
{
    public static IReadOnlyDictionary<string, int> Running()
    {
        var snapshot = CreateToolhelp32Snapshot(0x2, 0); // TH32CS_SNAPPROCESS
        if (snapshot == -1) return new Dictionary<string, int>();
        var names = new Dictionary<string, int>();
        try
        {
            var entry = new ProcessEntry32W { dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            for (var more = Process32FirstW(snapshot, &entry); more != 0; more = Process32NextW(snapshot, &entry))
                names[new string(entry.szExeFile).ToLowerInvariant()] = (int)entry.th32ProcessID;
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return names;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateToolhelp32Snapshot")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW")]
    private static partial int Process32FirstW(nint snapshot, ProcessEntry32W* entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW")]
    private static partial int Process32NextW(nint snapshot, ProcessEntry32W* entry);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
    private static partial int CloseHandle(nint handle);
}
