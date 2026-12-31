using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UsbSaverForBeyond;

/// <summary>Reads lines appended to a growing log file, following rotation and replacement.</summary>
internal sealed class Tail(Func<string?> find, bool fromEnd = false)
{
    private readonly record struct FileIdentity(string Path, uint Volume, ulong Index);

    private FileIdentity? _file;
    private long _offset;
    private byte[] _partial = [];
    private bool _fromEnd = fromEnd;

    /// <summary>
    /// Returns (restarted, new complete lines). restarted = lines belong to a new file.
    /// find() returns the file to read now (it may change), or null while there is none.
    /// fromEnd skips what the first file already contains. A file that appears or is
    /// replaced later is always read from its beginning.
    /// </summary>
    public (bool Restarted, List<string> Lines) Poll()
    {
        var path = find();
        if (path is null)
        {
            _fromEnd = false;
            return (false, []);
        }
        byte[] chunk;
        bool restarted;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(file.SafeFileHandle, out var info)) return (false, []);
            var identity = new FileIdentity(path, info.VolumeSerialNumber,
                ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
            var size = file.Length;
            restarted = identity != _file || size < _offset;
            if (restarted)
            {
                _file = identity;
                _offset = _fromEnd ? size : 0;
                _fromEnd = false;
                _partial = [];
            }
            file.Seek(_offset, SeekOrigin.Begin);
            using var rest = new MemoryStream();
            file.CopyTo(rest);
            chunk = rest.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, []);
        }
        _offset += chunk.Length;
        var buffer = _partial.Length == 0 ? chunk : Concat(_partial, chunk);
        var lines = new List<string>();
        var start = 0;
        for (var newline = Array.IndexOf(buffer, (byte)'\n', start); newline >= 0;
             newline = Array.IndexOf(buffer, (byte)'\n', start))
        {
            lines.Add(Encoding.UTF8.GetString(buffer, start, newline - start).TrimEnd('\r'));
            start = newline + 1;
        }
        _partial = buffer[start..];
        return (restarted, lines);
    }

    private static byte[] Concat(byte[] first, byte[] second)
    {
        var joined = new byte[first.Length + second.Length];
        Buffer.BlockCopy(first, 0, joined, 0, first.Length);
        Buffer.BlockCopy(second, 0, joined, first.Length, second.Length);
        return joined;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle fileHandle,
        out ByHandleFileInformation fileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
