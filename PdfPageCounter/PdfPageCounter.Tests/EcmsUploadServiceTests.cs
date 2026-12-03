using System.Net;
using System.Text;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsUploadServiceTests : IDisposable
{
    private readonly string _folder;
    private readonly EcmsUploadLedger _ledger;

    public EcmsUploadServiceTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "ppc-ecms-service-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _ledger = new EcmsUploadLedger(Path.Combine(_folder, "uploads.db"));
    }

    [Fact]
    public async Task PrepareAsync_SkipsFileAlreadyPresentInEcmsBeforeUpload()
    {
        var file = Path.Combine(_folder, "A.pdf");
        await File.WriteAllTextAsync(file, "%PDF-1.4 test content");
        using var http = new HttpClient(new FakeHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath.Contains("TokenApi", StringComparison.OrdinalIgnoreCase) == true)
            {
                return Json("[{\"token\":\"T1\",\"expires_in\":86400,\"status\":\"Success\"}]");
            }

            return Json("""
                {
                  "status": "Success",
                  "Folder And Document List": [
                    {"Rank":2,"LIST_TYPE":"Document","ID":1,"NAME":"A.pdf","SIZE":"1 KB","PAGE_COUNT":"1"}
                  ]
                }
                """);
        }));

        var options = new EcmsConnectionOptions
        {
            BaseUrl = "https://example.test",
            ApiKey = "key",
            ServiceName = "service",
            Password = "password",
            ClientId = "1",
            Use24HourToken = true,
            Concurrency = 1,
        };

        using var api = new EcmsApiClient(options, http);
        var service = new EcmsUploadService(api, _ledger, options);
        var run = await service.PrepareAsync([file], "Records / Division");

        var item = Assert.Single(run.Items);
        Assert.Equal(EcmsUploadDecision.AlreadyInEcms, item.Decision);
        Assert.Equal(EcmsUploadStatus.AlreadyInEcms, item.Status);
        Assert.Equal(0, run.UploadCount);

        var record = await _ledger.FindByTargetAsync("Records / Division", "A.pdf");
        Assert.NotNull(record);
        Assert.Equal(EcmsUploadStatus.AlreadyInEcms, record!.Status);
        Assert.Equal("Found", record.Verification);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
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
