using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UsbSaverForBeyond.Devices;
using Valve.VR;

namespace UsbSaverForBeyond;

/// <summary>Registers the app with SteamVR so that it starts together with it.</summary>
internal static class SteamVrAddon
{
    public const string AppKey = "serial.UsbSaverForBeyond";

    public static string Folder => Path.Combine(LocalAppData, "UsbSaverForBeyond");
    public static string ManifestPath => Path.Combine(Folder, "app.vrmanifest");
    public static string IconPath => Path.Combine(Folder, "icon.png");

    private static string LocalAppData =>
        Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } local
            ? local
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string Manifest(string executable)
    {
        var data = new
        {
            source = "builtin",
            applications = new[]
            {
                new
                {
                    app_key = AppKey,
                    launch_type = "binary",
                    binary_path_windows = executable,
                    arguments = "--tray",
                    working_directory = Path.GetDirectoryName(executable) ?? "",
                    image_path = IconPath,
                    is_dashboard_overlay = true,
                    strings = new
                    {
                        en_us = new
                        {
                            name = "USB Saver for Beyond",
                            description = "Fan and camera control for Bigscreen Beyond",
                        },
                        ja_jp = new
                        {
                            name = "USB Saver for Beyond",
                            description = "Beyond のファンとカメラの自動制御",
                        },
                    },
                },
            },
        };
        return JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>The --steamvr on|off command: start the app with SteamVR, or stop doing so.</summary>
    public static int Run(bool on)
    {
        if (!Processes.Running().ContainsKey("vrserver.exe")) return 1; // connecting would start SteamVR; the app repeats this when it runs
        try
        {
            var error = EVRInitError.None;
            // OpenVR.Init also asks for IVRSystem, which a utility may not get.
            Valve.VR.OpenVR.InitInternal(ref error, EVRApplicationType.VRApplication_Utility);
            if (error != EVRInitError.None)
            {
                Trace.TraceWarning("SteamVR registration: {0}", error);
                return 1;
            }
            try
            {
                var applications = Valve.VR.OpenVR.Applications ?? throw new InvalidOperationException("VRApplications unavailable");
                if (on)
                {
                    var executable = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
                    Directory.CreateDirectory(Folder);
                    File.WriteAllText(ManifestPath, Manifest(executable), new UTF8Encoding(false));
                    var added = applications.AddApplicationManifest(ManifestPath, false);
                    if (added != EVRApplicationError.None) throw new InvalidOperationException($"AddApplicationManifest failed: {added}");
                }
                if (on || applications.IsApplicationInstalled(AppKey))
                {
                    var autoLaunch = applications.SetApplicationAutoLaunch(AppKey, on);
                    if (autoLaunch != EVRApplicationError.None)
                        throw new InvalidOperationException($"SetApplicationAutoLaunch failed: {autoLaunch}");
                }
                return 0;
            }
            finally
            {
                Valve.VR.OpenVR.Shutdown();
            }
        }
        catch (Exception e)
        {
            Trace.TraceError("SteamVR registration failed: {0}", e.Message);
            return 1;
        }
    }
}
