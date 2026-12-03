using System.Net;
using System.Text;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class GitHubUpdateClientTests
{
    [Fact]
    public async Task GetLatestAsync_ReturnsNewReleaseAndX64Asset()
    {
        using var http = new HttpClient(new FakeHandler(Json("""
            {
              "tag_name": "v1.8.0",
              "name": "Lumeed Pcount v1.8.0",
              "html_url": "https://github.com/Raymond0627/Page-Counter/releases/tag/v1.8.0",
              "body": "Release notes",
              "assets": [
                {"name":"Lumeed-Pcount-Setup-1.8.0-arm64.exe","browser_download_url":"https://example.test/arm64.exe","size":10,"digest":null},
                {"name":"Lumeed-Pcount-Setup-1.8.0-x64.exe","browser_download_url":"https://example.test/x64.exe","size":20,"digest":"sha256:abc"}
              ]
            }
            """)));

        using var client = new GitHubUpdateClient(httpClient: http);
        var update = await client.GetLatestAsync(new Version(1, 7, 9));

        Assert.NotNull(update);
        Assert.Equal(new Version(1, 8, 0), update!.Version);
        Assert.Equal("Lumeed-Pcount-Setup-1.8.0-x64.exe", update.AssetName);
        Assert.Equal("https://example.test/x64.exe", update.DownloadUrl);
        Assert.Equal(20, update.Size);
        Assert.Equal("sha256:abc", update.Digest);
    }

    [Fact]
    public async Task GetLatestAsync_ReturnsNullWhenCurrentVersionIsLatest()
    {
        using var http = new HttpClient(new FakeHandler(Json("""
            {
              "tag_name": "v1.8.0",
              "assets": [
                {"name":"Lumeed-Pcount-Setup-1.8.0-x64.exe","browser_download_url":"https://example.test/x64.exe","size":20}
              ]
            }
            """)));

        using var client = new GitHubUpdateClient(httpClient: http);
        var update = await client.GetLatestAsync(new Version(1, 8, 0));

        Assert.Null(update);
    }

    [Fact]
    public async Task GetLatestAsync_ReturnsNullWhenNoSetupAssetExists()
    {
        using var http = new HttpClient(new FakeHandler(Json("""
            {
              "tag_name": "v1.8.1",
              "assets": [
                {"name":"source.zip","browser_download_url":"https://example.test/source.zip","size":10}
              ]
            }
            """)));

        using var client = new GitHubUpdateClient(httpClient: http);
        var update = await client.GetLatestAsync(new Version(1, 8, 0));

        Assert.Null(update);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly HttpResponseMessage _response;

        public FakeHandler(HttpResponseMessage response) => _response = response;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(_response);
    }
}
