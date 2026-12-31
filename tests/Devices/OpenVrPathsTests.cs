using System.IO;
using System.Text.Json;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

public sealed class OpenVrPathsTests : IDisposable
{
    private readonly string _localAppData = Path.Combine(Path.GetTempPath(), $"bc-paths-{Guid.NewGuid():N}");

    public OpenVrPathsTests() => Directory.CreateDirectory(_localAppData);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_localAppData, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort for a temporary folder.
        }
    }

    [Fact]
    public void Sranipatch_counts_only_when_its_driver_is_registered()
    {
        Assert.False(OpenVrPaths.HasDriver("sranipatch", _localAppData));
        var driver = Path.Combine(_localAppData, "driver");
        Directory.CreateDirectory(driver);
        Directory.CreateDirectory(Path.Combine(_localAppData, "openvr"));
        File.WriteAllText(Path.Combine(_localAppData, "openvr", "openvrpaths.vrpath"),
            JsonSerializer.Serialize(new { external_drivers = new[] { driver } }));
        Assert.False(OpenVrPaths.HasDriver("sranipatch", _localAppData));
        File.WriteAllText(Path.Combine(driver, "driver.vrdrivermanifest"), "{\"name\": \"sranipatch\"}");
        Assert.True(OpenVrPaths.HasDriver("sranipatch", _localAppData));
    }

    [Fact]
    public void Steamvr_folders_come_from_its_registration()
    {
        var defaultLog = OpenVrPaths.VrServerLog(_localAppData);
        Assert.Equal(new[] { "logs", "vrserver.txt" },
            defaultLog.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[^2..]);
        Assert.EndsWith(Path.Combine("Bigscreen Beyond Driver", "bin"), OpenVrPaths.BeyondFolder(_localAppData));

        var utility = Path.Combine(_localAppData, "library", "Bigscreen Beyond Driver", "bin", "BeyondHID.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(utility)!);
        File.WriteAllText(utility, "");
        var driver = Path.GetDirectoryName(Path.GetDirectoryName(utility)!)!;
        Directory.CreateDirectory(Path.Combine(_localAppData, "openvr"));
        File.WriteAllText(Path.Combine(_localAppData, "openvr", "openvrpaths.vrpath"),
            JsonSerializer.Serialize(new
            {
                log = new[] { _localAppData },
                external_drivers = new[] { _localAppData, driver },
            }));
        Assert.Equal(Path.Combine(_localAppData, "vrserver.txt"), OpenVrPaths.VrServerLog(_localAppData));
        Assert.Equal(Path.GetDirectoryName(utility), OpenVrPaths.BeyondFolder(_localAppData));
    }

    [Fact]
    public void A_broken_registration_falls_back_to_the_defaults()
    {
        Directory.CreateDirectory(Path.Combine(_localAppData, "openvr"));
        foreach (var text in new[] { "{", "[]", "{\"log\": 1, \"external_drivers\": [7]}" })
        {
            File.WriteAllText(Path.Combine(_localAppData, "openvr", "openvrpaths.vrpath"), text);
            Assert.Equal(new[] { "logs", "vrserver.txt" },
                OpenVrPaths.VrServerLog(_localAppData).Split(Path.DirectorySeparatorChar)[^2..]);
            Assert.False(OpenVrPaths.HasDriver("sranipatch", _localAppData));
        }
    }
}
