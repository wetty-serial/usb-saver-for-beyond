using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond;

/// <summary>The only part that runs as administrator. The scheduled task starts it without arguments;
/// the app starts it with one of the others, which shows the administrator prompt.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args switch
            {
                [] => UsbHelper.Run(),
                ["--install", var user] => Install(new SecurityIdentifier(user)),
                ["--uninstall"] => Uninstall(),
                _ => 2,
            };
        }
        catch (Exception e)
        {
            Trace.TraceError($"usb helper: {e}");
            return 1;
        }
    }

    private static int Install(SecurityIdentifier user)
    {
        EndInstalled();
        Directory.CreateDirectory(UsbTask.Folder);
        File.Copy(Environment.ProcessPath!, UsbTask.ExePath, overwrite: true);
        var xml = Path.Combine(UsbTask.Folder, "task.xml");
        File.WriteAllText(xml, UsbTask.Xml(UsbTask.ExePath, user.Value), new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        var code = SchTasks("/create", "/tn", UsbTask.Name, "/xml", xml, "/f");
        File.Delete(xml);
        return code;
    }

    private static int Uninstall()
    {
        var code = SchTasks("/delete", "/tn", UsbTask.Name, "/f");
        if (code != 0) return code;
        EndInstalled();
        UsbHelper.Recover(new WindowsPnp(), UsbHelper.JournalPath);
        if (Directory.Exists(UsbTask.Folder)) Directory.Delete(UsbTask.Folder, recursive: true);
        return 0;
    }

    /// <summary>A running helper holds its file. Cameras that it leaves off are in the journal.</summary>
    private static void EndInstalled()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(UsbTask.ExeName)))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                if (!UsbTask.ExePath.Equals(process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                process.Kill();
                process.WaitForExit();
            }
        }
    }

    private static int SchTasks(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(UsbTask.SchTasks, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
