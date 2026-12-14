using System.Net;
using System.Text;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class AppControlClientTests
{
    [Fact]
    public async Task GetStateAsync_ParsesLockedDocument()
    {
        using var http = new HttpClient(new FakeHandler(Json("""
            {
              "name": "projects/control-app-a4535/databases/(default)/documents/lumeed_app_control/pcount",
              "fields": {
                "locked": { "booleanValue": true },
                "message": { "stringValue": "Scheduled maintenance" },
                "pollSeconds": { "integerValue": "15" },
                "updatedAt": { "timestampValue": "2026-12-14T02:24:19Z" },
                "updatedBy": { "stringValue": "admin@lumeed.test" }
              }
            }
            """)));

        using var client = new AppControlClient(httpClient: http);
        var result = await client.GetStateAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(AppControlFetchStatus.Success, result.Status);
        Assert.True(result.State.Locked);
        Assert.Equal("Scheduled maintenance", result.State.Message);
        Assert.Equal(15, result.State.PollSeconds);
        Assert.Equal("admin@lumeed.test", result.State.UpdatedBy);
        Assert.Equal(DateTimeOffset.Parse("2026-12-14T02:24:19Z"), result.State.UpdatedAtUtc);
    }

    [Fact]
    public async Task GetStateAsync_ParsesUnlockedDocumentWithMissingOptionalFields()
    {
        using var http = new HttpClient(new FakeHandler(Json("""
            {
              "fields": {
                "locked": { "booleanValue": false }
              }
            }
            """)));

        using var client = new AppControlClient(httpClient: http);
        var result = await client.GetStateAsync();

        Assert.True(result.IsSuccess);
        Assert.False(result.State.Locked);
        Assert.Equal(string.Empty, result.State.Message);
        Assert.Null(result.State.PollSeconds);
        Assert.Null(result.State.UpdatedAtUtc);
    }

    [Fact]
    public async Task GetStateAsync_TreatsMissingDocumentAsUnlockedSuccess()
    {
        using var http = new HttpClient(new FakeHandler(
            new HttpResponseMessage(HttpStatusCode.NotFound)));

        using var client = new AppControlClient(httpClient: http);
        var result = await client.GetStateAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(AppControlFetchStatus.NotFound, result.Status);
        Assert.False(result.State.Locked);
    }

    [Fact]
    public async Task GetStateAsync_ReturnsFailureWhenAccessIsDenied()
    {
        using var http = new HttpClient(new FakeHandler(
            new HttpResponseMessage(HttpStatusCode.Forbidden)));

        using var client = new AppControlClient(httpClient: http);
        var result = await client.GetStateAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(AppControlFetchStatus.Failed, result.Status);
        Assert.Contains("403", result.Error);
    }

    [Fact]
    public async Task GetStateAsync_ReturnsFailureForInvalidJson()
    {
        using var http = new HttpClient(new FakeHandler(Json("not-json")));

        using var client = new AppControlClient(httpClient: http);
        var result = await client.GetStateAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(AppControlFetchStatus.Failed, result.Status);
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
