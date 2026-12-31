using System.Text.Encodings.Web;
using System.Text.Json;

namespace UsbSaverForBeyond;

/// <summary>Commands the app sends to the SteamVR child, one JSON object per line.</summary>
internal abstract record VrCommand
{
    public sealed record Face(bool? On) : VrCommand;
    public sealed record Frame(string? Name, int? Width, int? Height, int? Slot) : VrCommand;
    public sealed record Icon(string? Path) : VrCommand;
    public sealed record Quit : VrCommand;
    public sealed record Unknown(string? Name) : VrCommand;
}

/// <summary>The JSON lines between the app and the SteamVR child, defined once for both sides.</summary>
internal static class VrProtocol
{
    private static readonly JsonSerializerOptions Options = new()
    {
        // Events are UTF-8 lines and may hold Japanese text.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Encode(VrEvent ev) => ev switch
    {
        VrEvent.Hello e => Json(new { ev = "hello", hmd_serial = e.HmdSerial, sranipatch = e.Sranipatch }),
        VrEvent.Stats e => Json(new { ev = "stats", frame_drop = e.FrameDrop, face_on = e.FaceOn }),
        VrEvent.Visible e => Json(new { ev = "visible", on = e.On }),
        VrEvent.Laser e => Json(new { ev = "mouse", type = LaserName(e.Kind), x = e.X, y = e.Y }),
        VrEvent.Quit => Json(new { ev = "quit" }),
        VrEvent.Gone => Json(new { ev = "gone" }),
        _ => throw new InvalidOperationException($"unknown VR event {ev.GetType().Name}"),
    };

    public static string Encode(VrCommand command) => command switch
    {
        VrCommand.Face c => Json(new { cmd = "face", on = c.On }),
        VrCommand.Frame c => Json(new { cmd = "frame", name = c.Name, width = c.Width, height = c.Height, slot = c.Slot }),
        VrCommand.Icon c => Json(new { cmd = "icon", path = c.Path }),
        VrCommand.Quit => Json(new { cmd = "quit" }),
        _ => throw new InvalidOperationException($"unknown VR command {command.GetType().Name}"),
    };

    /// <summary>One event object, or false for blank, malformed or unknown lines.</summary>
    public static bool TryParseEvent(string line, out VrEvent? ev)
    {
        ev = null;
        if (!TryObject(line, out var document)) return false;
        using (document)
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("ev", out var name) || name.ValueKind != JsonValueKind.String) return false;
            switch (name.GetString())
            {
                case "hello":
                    if (!TryStringOrNull(root, "hmd_serial", out var serial)
                        || !TryBool(root, "sranipatch", out var sranipatch))
                        return false;
                    ev = new VrEvent.Hello(serial, sranipatch);
                    return true;
                case "stats":
                    if (!TryDoubleOrNull(root, "frame_drop", out var frameDrop)
                        || !TryBoolOrNull(root, "face_on", out var faceOn))
                        return false;
                    ev = new VrEvent.Stats(frameDrop, faceOn);
                    return true;
                case "visible":
                    if (!TryBool(root, "on", out var on)) return false;
                    ev = new VrEvent.Visible(on);
                    return true;
                case "mouse":
                    if (!root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String
                        || LaserKindOf(type.GetString()) is not { } laser
                        || !TryDouble(root, "x", out var x) || !TryDouble(root, "y", out var y))
                        return false;
                    ev = new VrEvent.Laser(laser, x, y);
                    return true;
                case "quit":
                    ev = new VrEvent.Quit();
                    return true;
                case "gone":
                    ev = new VrEvent.Gone();
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>One command object. False only when the line is not a JSON object; a known command with
    /// wrong fields is returned with those fields null so the worker can log the specific problem.</summary>
    public static bool TryParseCommand(string line, out VrCommand? command)
    {
        command = null;
        if (!TryObject(line, out var document)) return false;
        using (document)
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("cmd", out var name) || name.ValueKind != JsonValueKind.String)
            {
                command = new VrCommand.Unknown(null);
                return true;
            }
            switch (name.GetString())
            {
                case "face":
                    bool? on = root.TryGetProperty("on", out var onValue)
                        && onValue.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? onValue.GetBoolean()
                        : null;
                    command = new VrCommand.Face(on);
                    return true;
                case "frame":
                    command = new VrCommand.Frame(
                        StringOrNull(root, "name"), IntOrNull(root, "width"), IntOrNull(root, "height"), IntOrNull(root, "slot"));
                    return true;
                case "icon":
                    command = new VrCommand.Icon(StringOrNull(root, "path"));
                    return true;
                case "quit":
                    command = new VrCommand.Quit();
                    return true;
                default:
                    command = new VrCommand.Unknown(name.GetString());
                    return true;
            }
        }
    }

    private static string Json(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);

    private static bool TryObject(string line, out JsonDocument document)
    {
        document = null!;
        var text = line.Trim();
        if (text.Length == 0) return false;
        try
        {
            var parsed = JsonDocument.Parse(text);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                parsed.Dispose();
                return false;
            }
            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string LaserName(LaserKind kind) => kind switch
    {
        LaserKind.Move => "move",
        LaserKind.Down => "down",
        LaserKind.Up => "up",
        LaserKind.Leave => "leave",
        _ => throw new InvalidOperationException($"unknown laser kind {kind}"),
    };

    private static LaserKind? LaserKindOf(string? name) => name switch
    {
        "move" => LaserKind.Move,
        "down" => LaserKind.Down,
        "up" => LaserKind.Up,
        "leave" => LaserKind.Leave,
        _ => null,
    };

    private static bool TryBool(JsonElement root, string key, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(key, out var property) || property.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        value = property.GetBoolean();
        return true;
    }

    private static bool TryBoolOrNull(JsonElement root, string key, out bool? value)
    {
        value = null;
        if (!root.TryGetProperty(key, out var property)) return false;
        if (property.ValueKind == JsonValueKind.Null) return true;
        if (property.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        value = property.GetBoolean();
        return true;
    }

    private static bool TryDouble(JsonElement root, string key, out double value)
    {
        value = 0;
        if (!root.TryGetProperty(key, out var property) || property.ValueKind != JsonValueKind.Number) return false;
        return property.TryGetDouble(out value);
    }

    private static bool TryDoubleOrNull(JsonElement root, string key, out double? value)
    {
        value = null;
        if (!root.TryGetProperty(key, out var property)) return false;
        if (property.ValueKind == JsonValueKind.Null) return true;
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetDouble(out var number)) return false;
        value = number;
        return true;
    }

    private static bool TryStringOrNull(JsonElement root, string key, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(key, out var property)) return false;
        if (property.ValueKind == JsonValueKind.Null) return true;
        if (property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString();
        return true;
    }

    private static string? StringOrNull(JsonElement root, string key) =>
        root.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static int? IntOrNull(JsonElement root, string key) =>
        root.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.Number
        && property.TryGetInt32(out var number) ? number : null;
}
