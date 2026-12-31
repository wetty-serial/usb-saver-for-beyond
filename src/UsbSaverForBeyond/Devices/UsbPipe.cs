using System.IO;

namespace UsbSaverForBeyond.Devices;

/// <summary>One JSON line per request in both directions.</summary>
internal static class UsbPipe
{
    private static readonly byte[] Newline = [(byte)'\n'];

    public static byte[]? ReadLine(Stream stream)
    {
        var line = new MemoryStream();
        var one = new byte[1];
        while (stream.Read(one, 0, 1) > 0)
        {
            if (one[0] == (byte)'\n') return line.ToArray();
            if (one[0] != (byte)'\r') line.WriteByte(one[0]);
        }
        return line.Length > 0 ? line.ToArray() : null;
    }

    public static async Task<byte[]?> ReadLineAsync(Stream stream, CancellationToken token)
    {
        var line = new MemoryStream();
        var one = new byte[1];
        while (await stream.ReadAsync(one.AsMemory(0, 1), token).ConfigureAwait(false) > 0)
        {
            if (one[0] == (byte)'\n') return line.ToArray();
            if (one[0] != (byte)'\r') line.WriteByte(one[0]);
        }
        return line.Length > 0 ? line.ToArray() : null;
    }

    public static void WriteLine(Stream stream, byte[] line)
    {
        stream.Write(line, 0, line.Length);
        stream.WriteByte((byte)'\n');
        stream.Flush();
    }

    public static async Task WriteLineAsync(Stream stream, byte[] line, CancellationToken token)
    {
        await stream.WriteAsync(line.AsMemory(), token).ConfigureAwait(false);
        await stream.WriteAsync(Newline.AsMemory(), token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
}
