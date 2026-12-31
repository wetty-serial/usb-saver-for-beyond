using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond;

/// <summary>One executable, several roles. Only the app itself has a window.</summary>
internal static class Program
{
    private const double QuitS = 30; // giving the devices back takes a few seconds
    private const int AnyProcess = -1; // ASFW_ANY

    [STAThread]
    private static int Main(string[] args)
    {
        switch (args)
        {
            case ["--vr-worker"]:
                return VrWorker.Run(); // logs through the app that started it
            case ["--steamvr", var state]:
                AppLog.Start();
                return SteamVrAddon.Run(state == "on");
            case ["--eye-guard"]:
                AppLog.Start();
                return EyeCamera.RunGuard();
            case ["--uninstall"]:
                AppLog.Start();
                return Uninstall.Run(RemoveFromSteamVr, Settings.Load(Settings.DefaultPath).FaceCamera);
            case ["--quit"]:
                return Quit();
        }
        var bySteamVr = args is ["--tray"];
        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
        {
            if (bySteamVr) return 0;
            AllowSetForegroundWindow(AnyProcess); // the running app may come to the front
            return SingleInstance.Send(SingleInstance.Show) ? 0 : 1;
        }
        AppLog.Start();
        return new AppHost(instance).Run(bySteamVr);
    }

    /// <summary>For the installer: returns after the running app has given the devices back.</summary>
    private static int Quit()
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < QuitS; Thread.Sleep(200))
        {
            using var instance = SingleInstance.TryAcquire();
            if (instance is not null && !OthersRun()) return 0;
            SingleInstance.Send(SingleInstance.Quit); // again: an app that has just started does not listen yet
        }
        return 1;
    }

    /// <summary>The children hold the files a while longer than the app.</summary>
    private static bool OthersRun()
    {
        using var self = Process.GetCurrentProcess();
        var others = false;
        foreach (var process in Process.GetProcessesByName(self.ProcessName))
        {
            using (process) others |= process.Id != self.Id && process.SessionId == self.SessionId;
        }
        return others;
    }

    private static void RemoveFromSteamVr(bool _)
    {
        SteamVrAddon.Run(false);
        File.Delete(SteamVrAddon.ManifestPath); // SteamVR forgets an app without one
        File.Delete(SteamVrAddon.IconPath);
        Directory.Delete(SteamVrAddon.Folder);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
