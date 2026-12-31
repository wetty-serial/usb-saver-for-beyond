using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsbSaverForBeyond;

/// <summary>Finds a newer release on GitHub and installs it with its own installer.</summary>
internal sealed class Updater(HttpClient http, Version current, string latestUrl = Updater.LatestUrl)
{
    public const string LatestUrl = "https://api.github.com/repos/wetty-serial/usb-saver-for-beyond/releases/latest";

    public sealed record Release(Version Version, string Url, string Sha256);

    public static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("UsbSaverForBeyond");  // GitHub refuses requests without one
        return http;
    }

    /// <summary>null when this is the newest version, or when GitHub cannot be reached.</summary>
    public async Task<Release?> FindAsync(CancellationToken stop = default)
    {
        try
        {
            var release = JsonNode.Parse(await http.GetStringAsync(latestUrl, stop).ConfigureAwait(false));
            if (!Version.TryParse(release?["tag_name"]?.GetValue<string>().TrimStart('v'), out var version) || version <= current)
                return null;
            var setup = release["assets"]?.AsArray().FirstOrDefault(
                a => a?["name"]?.GetValue<string>() == $"UsbSaverForBeyond-Setup-{version}.exe");
            var digest = setup?["digest"]?.GetValue<string>();
            return setup?["browser_download_url"]?.GetValue<string>() is { } url && digest?.StartsWith("sha256:") == true
                ? new Release(version, url, digest["sha256:".Length..])
                : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            Trace.TraceWarning("update check: {0}", e.Message);
            return null;
        }
    }

    /// <summary>Downloads the installer into the temporary folder. Throws when the file is not the published one.</summary>
    public async Task<string> DownloadAsync(Release release, CancellationToken stop = default)
    {
        var data = await http.GetByteArrayAsync(release.Url, stop).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(data)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("the downloaded installer is damaged");
        var path = Path.Combine(Path.GetTempPath(), $"UsbSaverForBeyond-Setup-{release.Version}.exe");
        await File.WriteAllBytesAsync(path, data, stop).ConfigureAwait(false);
        return path;
    }

    /// <summary>The installer ends this app, replaces it and starts it again in the tray. Returns only when it failed.</summary>
    public static async Task InstallAsync(string setup)
    {
        using var process = Process.Start(setup, "/SILENT /SUPPRESSMSGBOXES");
        await process.WaitForExitAsync().ConfigureAwait(false);
        Trace.TraceWarning("update: the installer ended with {0}", process.ExitCode);
    }

    /// <summary>Deletes the installers of earlier updates. The one that has just started this app is still in use.</summary>
    public static void DeleteOldSetups()
    {
        foreach (var path in Directory.EnumerateFiles(Path.GetTempPath(), "UsbSaverForBeyond-Setup-*.exe"))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("old installer: {0}", e.Message);
            }
        }
    }
}
