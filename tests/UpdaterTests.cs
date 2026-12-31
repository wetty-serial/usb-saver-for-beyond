using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace UsbSaverForBeyond.Tests;

public sealed class UpdaterTests
{
    private static readonly byte[] Setup = [1, 2, 3];

    private sealed class Server(string? json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith(".exe")
                ? new HttpResponseMessage { Content = new ByteArrayContent(Setup) }
                : json is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage { Content = new StringContent(json) });
    }

    private static Updater Create(string? json) => new(new HttpClient(new Server(json)), new Version(1, 0, 0));

    private static string Release(string tag, string name, string sha256) => $$"""
        {"tag_name": "{{tag}}", "assets": [{"name": "{{name}}", "digest": "sha256:{{sha256}}",
         "browser_download_url": "https://example.invalid/setup.exe"}]}
        """;

    [Fact]
    public async Task A_newer_release_is_found_and_downloaded()
    {
        var updater = Create(Release("v1.2.0", "UsbSaverForBeyond-Setup-1.2.0.exe", Convert.ToHexString(SHA256.HashData(Setup))));
        var release = await updater.FindAsync();
        Assert.Equal(new Version(1, 2, 0), release!.Version);
        var path = await updater.DownloadAsync(release);
        Assert.Equal(Setup, File.ReadAllBytes(path));
        File.Delete(path);
    }

    [Fact]
    public async Task A_damaged_download_is_refused()
    {
        var updater = Create(Release("v1.2.0", "UsbSaverForBeyond-Setup-1.2.0.exe", new string('0', 64)));
        var release = await updater.FindAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(release!));
    }

    [Fact]
    public async Task Nothing_is_offered_without_a_newer_complete_release()
    {
        string?[] answers =
        [
            null, "", "[]", "{}", Release("v1.0.0", "UsbSaverForBeyond-Setup-1.0.0.exe", "00"),
            Release("v1.2.0", "source.zip", "00"), Release("next", "UsbSaverForBeyond-Setup-1.2.0.exe", "00"),
        ];
        foreach (var answer in answers) Assert.Null(await Create(answer).FindAsync());
    }
}
