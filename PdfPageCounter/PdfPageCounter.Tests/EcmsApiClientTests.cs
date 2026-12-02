using System.Net;
using System.Text;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsApiClientTests : IDisposable
{
    private readonly string _tempFile;

    public EcmsApiClientTests()
    {
        _tempFile = Path.Combine(Path.GetTempPath(), "ppc-ecms-api-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllText(_tempFile, "%PDF-1.4 test");
    }

    [Fact]
    public async Task ListFolder_ParsesEntries()
    {
        var handler = new FakeHandler(request =>
        {
            if (IsTokenRequest(request))
            {
                return Json("[{\"token\":\"T1\",\"expires_in\":86400,\"status\":\"Success\"}]");
            }

            return Json("""
                {
                  "status": "Success",
                  "Folder And Document List": [
                    {"Rank":1,"LIST_TYPE":"Folder","ID":14,"NAME":"Division"},
                    {"Rank":2,"LIST_TYPE":"Document","ID":131,"NAME":"FINNAP0000001.pdf","SIZE":"125.68 KB","PAGE_COUNT":"3"}
                  ]
                }
                """);
        });

        using var client = CreateClient(handler);
        var entries = await client.ListFolderAsync("Records / Division");

        Assert.Equal(2, entries.Count);
        Assert.True(entries[0].IsFolder);
        Assert.Equal("Division", entries[0].Name);
        Assert.True(entries[1].IsDocument);
        Assert.Equal("FINNAP0000001.pdf", entries[1].Name);
    }

    [Fact]
    public async Task EnsureFolder_TreatsAlreadyExistsAsSuccess()
    {
        var handler = new FakeHandler(request =>
            IsTokenRequest(request)
                ? Json("[{\"token\":\"T1\",\"expires_in\":86400,\"status\":\"Success\"}]")
                : Json("{\"status\":\"Failed\",\"reason\":\"Folder already exists\"}"));

        using var client = CreateClient(handler);
        var result = await client.EnsureFolderAsync("Records / Division / Test");

        Assert.True(result.Success);
        Assert.True(result.AlreadyExisted);
    }

    [Fact]
    public async Task Upload_ReturnsSuccessAndWarning()
    {
        var handler = new FakeHandler(request =>
        {
            if (IsTokenRequest(request))
            {
                return Json("[{\"token\":\"T1\",\"expires_in\":86400,\"status\":\"Success\"}]");
            }

            return Json("""
                {"status":"Success","message":"File uploaded successfully",
                 "reason":"The uploaded document could not be classified. It does not match any trained document type."}
                """);
        });

        using var client = CreateClient(handler);
        var result = await client.UploadAsync("Records / Division", _tempFile);

        Assert.True(result.Success);
        Assert.False(result.AlreadyExists);
        Assert.Contains("could not be classified", result.Warning);
    }

    [Fact]
    public async Task Upload_DetectsDuplicateFileName()
    {
        var handler = new FakeHandler(request =>
            IsTokenRequest(request)
                ? Json("[{\"token\":\"T1\",\"expires_in\":86400,\"status\":\"Success\"}]")
                : Json("{\"status\":\"Failed\",\"reason\":\"File Already Exists In Records / Division\"}"));

        using var client = CreateClient(handler);
        var result = await client.UploadAsync("Records / Division", _tempFile);

        Assert.False(result.Success);
        Assert.True(result.AlreadyExists);
    }

    [Fact]
    public async Task TokenFailure_IsReported()
    {
        var handler = new FakeHandler(_ =>
            Json("[{\"status\":\"Failed\",\"reason\":\"API key and client id mismatch\"}]"));

        using var client = CreateClient(handler);
        var exception = await Assert.ThrowsAsync<EcmsApiException>(
            () => client.GetTokenAsync());
        Assert.Contains("mismatch", exception.Message);
    }

    [Fact]
    public async Task DeleteDocument_ParsesSuccessAndSendsUser()
    {
        string? deleteUri = null;
        var handler = new FakeHandler(request =>
        {
            if (IsTokenRequest(request))
            {
                return Json("[{\"token\":\"T1\",\"expires_in\":86400,\"status\":\"Success\"}]");
            }

            deleteUri = request.RequestUri?.AbsoluteUri;
            return Json("{\"status\":\"Success\",\"message\":\"File deleted successfully\"}");
        });

        using var client = CreateClient(handler);
        var result = await client.DeleteDocumentAsync("Records / Division", "A.pdf");

        Assert.True(result.Success);
        Assert.Contains("File deleted", result.Message);
        Assert.NotNull(deleteUri);
        Assert.Contains("DeleteApi/document", deleteUri, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("user_name", Uri.UnescapeDataString(deleteUri!));
    }

    [Fact]
    public void NormalizeBaseUrl_StripsPastedApiEndpoints()
    {
        Assert.Equal(
            "https://ecms.insurance.gov.ph",
            EcmsApiClient.NormalizeBaseUrl("https://ecms.insurance.gov.ph/TokenApi/generateTokenTwentyFourHours"));
        Assert.Equal(
            "https://ecms.insurance.gov.ph",
            EcmsApiClient.NormalizeBaseUrl("https://ecms.insurance.gov.ph/ViewDocumentApi/ListOfFolderDocumentsApi"));
        Assert.Equal(
            "https://ecms.insurance.gov.ph",
            EcmsApiClient.NormalizeBaseUrl("https://ecms.insurance.gov.ph/"));
    }

    [Fact]
    public async Task TokenEndpoint_FollowsConfiguredLifetime()
    {
        string? requestedPath = null;
        var handler = new FakeHandler(request =>
        {
            requestedPath = request.RequestUri?.AbsolutePath;
            return Json("[{\"token\":\"T1\",\"expires_in\":60,\"status\":\"Success\"}]");
        });

        var options = new EcmsConnectionOptions
        {
            BaseUrl = "https://example.test",
            ApiKey = "key",
            ServiceName = "service",
            Password = "password",
            ClientId = "1",
            Use24HourToken = false,
        };

        using (var shortClient = new EcmsApiClient(options, new HttpClient(handler, disposeHandler: false)))
        {
            await shortClient.GetTokenAsync();
        }

        Assert.Contains("genrateToken", requestedPath);

        requestedPath = null;
        options.Use24HourToken = true;
        using (var longClient = new EcmsApiClient(options, new HttpClient(handler, disposeHandler: false)))
        {
            await longClient.GetTokenAsync();
        }

        Assert.Contains("generateTokenTwentyFourHours", requestedPath);
    }

    private EcmsApiClient CreateClient(FakeHandler handler)
    {
        var options = new EcmsConnectionOptions
        {
            BaseUrl = "https://example.test",
            ApiKey = "key",
            ServiceName = "service",
            Password = "password",
            ClientId = "1",
            User = "Infosystem",
            RequestTimeoutSeconds = 30,
            UploadTimeoutSeconds = 30,
        };

        return new EcmsApiClient(options, new HttpClient(handler));
    }

    private static bool IsTokenRequest(HttpRequestMessage request) =>
        request.RequestUri?.AbsolutePath.Contains("TokenApi/generateTokenTwentyFourHours", StringComparison.OrdinalIgnoreCase) == true;

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    public void Dispose()
    {
        try
        {
            File.Delete(_tempFile);
        }
        catch
        {
        }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
