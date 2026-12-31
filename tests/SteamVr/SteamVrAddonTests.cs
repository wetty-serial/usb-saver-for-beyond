using System.IO;
using System.Text.Json;
using UsbSaverForBeyond;

namespace UsbSaverForBeyond.Tests;

public sealed class SteamVrAddonTests
{
    [Fact]
    public void Manifest_describes_the_app()
    {
        const string executable = @"C:\Apps\UsbSaverForBeyond.exe";
        var text = SteamVrAddon.Manifest(executable);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal("builtin", root.GetProperty("source").GetString());
        var app = root.GetProperty("applications")[0];
        Assert.Equal("serial.UsbSaverForBeyond", app.GetProperty("app_key").GetString());
        Assert.Equal("binary", app.GetProperty("launch_type").GetString());
        Assert.Equal(executable, app.GetProperty("binary_path_windows").GetString());
        Assert.Equal("--tray", app.GetProperty("arguments").GetString());
        Assert.Equal(@"C:\Apps", app.GetProperty("working_directory").GetString());
        Assert.Equal(SteamVrAddon.IconPath, app.GetProperty("image_path").GetString());
        Assert.True(app.GetProperty("is_dashboard_overlay").GetBoolean());
        var strings = app.GetProperty("strings");
        Assert.Equal("USB Saver for Beyond", strings.GetProperty("en_us").GetProperty("name").GetString());
        Assert.Equal("Fan and camera control for Bigscreen Beyond",
            strings.GetProperty("en_us").GetProperty("description").GetString());
        Assert.Equal("USB Saver for Beyond", strings.GetProperty("ja_jp").GetProperty("name").GetString());
        Assert.Equal("Beyond のファンとカメラの自動制御", strings.GetProperty("ja_jp").GetProperty("description").GetString());
        Assert.Contains("USB Saver for Beyond", text);
        Assert.DoesNotContain("\\u", text);
    }

    [Fact]
    public void Icon_and_manifest_live_in_local_app_data()
    {
        Assert.EndsWith(Path.Combine("UsbSaverForBeyond", "icon.png"), SteamVrAddon.IconPath);
        Assert.EndsWith(Path.Combine("UsbSaverForBeyond", "app.vrmanifest"), SteamVrAddon.ManifestPath);
        Assert.Equal(Path.GetDirectoryName(SteamVrAddon.ManifestPath), SteamVrAddon.Folder);
        Assert.Equal(Path.GetDirectoryName(SteamVrAddon.IconPath), SteamVrAddon.Folder);
    }
}
