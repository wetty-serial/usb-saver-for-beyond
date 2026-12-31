using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsbSaverForBeyond;

/// <summary>User settings, kept as JSON.</summary>
public sealed class Settings
{
    public FanMode FanMode { get; set; } = FanMode.Auto;
    public double FanManual { get; set; } = 60;
    public double FanNormal { get; set; } = 60;
    /// <summary>While the microphone is not needed, for any of the four reasons below.</summary>
    public double FanBoost { get; set; } = 100;
    public bool FanMuteEnabled { get; set; } = true;
    public bool FanMovingEnabled { get; set; } = true;
    public bool FanAfkEnabled { get; set; } = true;
    public bool FanClosedEnabled { get; set; } = true;
    public bool FanAloneEnabled { get; set; } = true;
    public double FanAlone { get; set; } = 100;
    /// <summary>Before the board reaches TempLimitC.</summary>
    public bool FanForecastEnabled { get; set; } = true;
    /// <summary>May run while talking, so not at full speed.</summary>
    public double FanForecast { get; set; } = 80;

    public double AloneDelayS { get; set; } = 30;
    public bool AloneFace { get; set; } = true;
    public bool AloneEye { get; set; } = true;

    public bool TempEnabled { get; set; } = true;
    public double TempLimitC { get; set; } = 75;
    public bool LossEnabled { get; set; } = true;
    /// <summary>Everyday use reaches 3 to 5 %.</summary>
    public double LossLimit { get; set; } = 8;
    /// <summary>Only when a trial shows that the cameras are the cause.</summary>
    public bool DropEnabled { get; set; } = true;
    public double DropLimit { get; set; } = 20;
    public double ProtectWaitMin { get; set; } = 5;
    public bool ProtectFace { get; set; } = true;
    public bool ProtectEye { get; set; }

    public Mode FaceMode { get; set; } = Mode.Auto;
    public Mode EyeMode { get; set; } = Mode.Auto;
    public bool SteamVrAutostart { get; set; } = true;
    public bool StartInTray { get; set; }
    /// <summary>USB VID:PID.</summary>
    public string FaceCamera { get; set; } = UsbIds.ViveFacialTracker;

    public Mode ModeOf(Camera camera) => camera == Camera.Face ? FaceMode : EyeMode;
    public bool ProtectOff(Camera camera) => camera == Camera.Face ? ProtectFace : ProtectEye;
    public bool AloneOff(Camera camera) => camera == Camera.Face ? AloneFace : AloneEye;

    /// <summary>The screen uses the same ranges for its sliders.</summary>
    public static readonly IReadOnlyDictionary<string, (double Low, double High)> Ranges =
        new Dictionary<string, (double, double)>
        {
            [nameof(FanManual)] = (40, 100), [nameof(FanBoost)] = (40, 100), [nameof(FanNormal)] = (40, 100),
            [nameof(FanAlone)] = (40, 100), [nameof(FanForecast)] = (40, 100), [nameof(AloneDelayS)] = (0, 600),
            [nameof(TempLimitC)] = (60, 90), [nameof(LossLimit)] = (1, 20), [nameof(DropLimit)] = (5, 80),
            [nameof(ProtectWaitMin)] = (1, 40),
        };

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UsbSaverForBeyond");

    public static string DefaultPath => Path.Combine(Folder, "config.json");

    /// <summary>Accepts any file. A value that does not fit keeps its default.</summary>
    public static Settings Load(string path)
    {
        var settings = new Settings();
        JsonObject? data = null;
        try
        {
            data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        if (data is null) return settings;
        foreach (var property in typeof(Settings).GetProperties().Where(p => p.CanWrite))
        {
            if (Cameras(property.Name) is not null || !data.TryGetPropertyValue(Key(property.Name), out var node)
                || node is not JsonValue raw) continue;
            if (property.PropertyType == typeof(bool) && raw.TryGetValue(out bool flag)) property.SetValue(settings, flag);
            else if (property.PropertyType == typeof(string) && raw.TryGetValue(out string? text)) property.SetValue(settings, text);
            else if (property.PropertyType == typeof(double) && raw.TryGetValue(out double number) && double.IsFinite(number))
            {
                var (low, high) = Ranges[property.Name];
                property.SetValue(settings, Math.Clamp(number, low, high));
            }
            else if (property.PropertyType.IsEnum && raw.TryGetValue(out string? name)
                     && Enum.GetNames(property.PropertyType).FirstOrDefault(n => n.ToLowerInvariant() == name) is { } match)
                property.SetValue(settings, Enum.Parse(property.PropertyType, match));
        }
        if (Set(data, "alone_cameras") is { } alone) (settings.AloneFace, settings.AloneEye) = alone;
        if (Set(data, "protect_cameras") is { } protect) (settings.ProtectFace, settings.ProtectEye) = protect;
        return settings;
    }

    public void Save(string path)
    {
        var data = new JsonObject();
        foreach (var property in typeof(Settings).GetProperties().Where(p => p.CanWrite && Cameras(p.Name) is null))
            data[Key(property.Name)] = property.GetValue(this) switch
            {
                bool flag => flag, double number => number, string text => text,
                var value => value!.ToString()!.ToLowerInvariant(),
            };
        data["alone_cameras"] = Names(AloneFace, AloneEye);
        data["protect_cameras"] = Names(ProtectFace, ProtectEye);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Back to the defaults, in place: the engine and the screen hold the same object.</summary>
    public void Reset()
    {
        var defaults = new Settings();
        foreach (var property in typeof(Settings).GetProperties().Where(p => p.CanWrite))
            property.SetValue(this, property.GetValue(defaults));
    }

    private static string? Cameras(string name) => name switch
    {
        nameof(AloneFace) or nameof(AloneEye) => "alone_cameras",
        nameof(ProtectFace) or nameof(ProtectEye) => "protect_cameras",
        _ => null,
    };

    private static (bool Face, bool Eye)? Set(JsonObject data, string key)
    {
        if (data[key] is not JsonArray array) return null;
        var names = array.Select(n => n?.ToString()).ToHashSet();
        return (names.Contains("face"), names.Contains("eye"));
    }

    private static JsonArray Names(bool face, bool eye)
    {
        var names = new JsonArray();
        if (eye) names.Add("eye");
        if (face) names.Add("face");
        return names;
    }

    /// <summary>FanMuteEnabled to fan_mute_enabled. SteamVr is one word.</summary>
    private static string Key(string name) =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(name.Replace("SteamVr", "Steamvr"));
}
