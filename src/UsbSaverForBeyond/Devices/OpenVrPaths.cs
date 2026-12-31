using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsbSaverForBeyond.Devices;

/// <summary>Where SteamVR keeps its logs and which drivers it knows, from its own registration file.</summary>
internal static class OpenVrPaths
{
    private const string DefaultLogs = @"C:\Program Files (x86)\Steam\logs";
    private const string DefaultBeyond = @"C:\Program Files (x86)\Steam\steamapps\common\Bigscreen Beyond Driver";

    public static string VrServerLog(string localAppData) =>
        Path.Combine(Registered(localAppData, "log").FirstOrDefault() ?? DefaultLogs, "vrserver.txt");

    /// <summary>The folder of the official utility.</summary>
    public static string BeyondFolder(string localAppData)
    {
        foreach (var driver in Registered(localAppData, "external_drivers"))
        {
            var bin = Path.Combine(driver, "bin");
            if (File.Exists(Path.Combine(bin, "BeyondHID.exe"))) return bin;
        }
        return Path.Combine(DefaultBeyond, "bin");
    }

    public static bool HasDriver(string name, string localAppData) =>
        Registered(localAppData, "external_drivers")
            .Any(folder => DriverName(folder).Equals(name, StringComparison.Ordinal));

    private static IReadOnlyList<string> Registered(string localAppData, string key)
    {
        try
        {
            var file = Path.Combine(localAppData, "openvr", "openvrpaths.vrpath");
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject data || data[key] is not JsonArray items) return [];
            var paths = new List<string>();
            foreach (var item in items)
            {
                if (item is not JsonValue value || !value.TryGetValue<string>(out var path)) return [];
                paths.Add(path);
            }
            return paths;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    private static string DriverName(string folder)
    {
        try
        {
            var manifest = Path.Combine(folder, "driver.vrdrivermanifest");
            return JsonNode.Parse(File.ReadAllText(manifest))?["name"] is JsonValue value
                   && value.TryGetValue<string>(out var name)
                ? name
                : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return "";
        }
    }
}
