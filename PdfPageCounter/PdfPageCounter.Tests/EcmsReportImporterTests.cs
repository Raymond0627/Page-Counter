using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsReportImporterTests : IDisposable
{
    private readonly string _folder;
    private readonly EcmsUploadLedger _ledger;
    private readonly EcmsReportImporter _importer;

    public EcmsReportImporterTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "ppc-ecms-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _ledger = new EcmsUploadLedger(Path.Combine(_folder, "uploads.db"));
        _importer = new EcmsReportImporter(_ledger);
    }

    [Fact]
    public async Task SimpleReport_MarksFailedFile()
    {
        await _ledger.UpsertAsync(NewRecord("A.pdf", EcmsUploadStatus.Failed));
        var report = WriteReport("files_exception_report_1.csv", """
            "Filename","Reason"
            "A.pdf","The PDF file is corrupted because it contains no pages."
            """);

        var result = await _importer.ImportFileAsync(report);

        Assert.Equal(1, result.Matched);
        Assert.Equal(0, result.Conflicts);
        var record = await _ledger.FindByTargetAsync("IC MANILA / DEPT", "A.pdf");
        Assert.NotNull(record);
        Assert.Equal(EcmsUploadStatus.Failed, record!.Status);
        Assert.Equal("ReportFailed", record.Verification);
        Assert.Contains("corrupted", record.EcmsRemarks);
    }

    [Fact]
    public async Task ReportFailure_AgainstVerifiedRecord_IsFlaggedAsConflict()
    {
        await _ledger.UpsertAsync(NewRecord("B.pdf", EcmsUploadStatus.Verified));
        var report = WriteReport("Documents_exception_report_2.csv", """
            Filename,Reason
            B.pdf,"File Already Exists In IC MANILA / DEPT"
            """);

        var result = await _importer.ImportFileAsync(report);

        Assert.Equal(1, result.Matched);
        Assert.Equal(1, result.Conflicts);
        var record = await _ledger.FindByTargetAsync("IC MANILA / DEPT", "B.pdf");
        Assert.NotNull(record);
        Assert.Equal(EcmsUploadStatus.Verified, record!.Status);
        Assert.Equal("ReportConflict", record.Verification);
        Assert.True(record.ReportConflict);
    }

    [Fact]
    public async Task BulkReport_MatchesByFilepathAndMarksSuccess()
    {
        await _ledger.UpsertAsync(NewRecord("C.pdf", EcmsUploadStatus.Failed));
        var report = WriteReport("KYC_DOCUMENT_Bulk_Data_Entry_Exception_Report_3.csv", """
            Filename,Filepath,DocumentType,Status,Reason
            C.pdf,"IC MANILA / DEPT",KYC DOCUMENT,success,
            """);

        var result = await _importer.ImportFileAsync(report);

        Assert.Equal(1, result.Matched);
        var record = await _ledger.FindByTargetAsync("IC MANILA / DEPT", "C.pdf");
        Assert.NotNull(record);
        Assert.Equal(EcmsUploadStatus.Uploaded, record!.Status);
        Assert.Equal("ReportSuccess", record.Verification);
    }

    [Fact]
    public async Task QuotedCommaInFileName_IsParsed()
    {
        await _ledger.UpsertAsync(NewRecord("A, B.pdf", EcmsUploadStatus.Failed));
        var report = WriteReport("files_exception_report_4.csv", """
            Filename,Reason
            "A, B.pdf","Something went wrong"
            """);

        var result = await _importer.ImportFileAsync(report);

        Assert.Equal(1, result.Matched);
        var record = await _ledger.FindByTargetAsync("IC MANILA / DEPT", "A, B.pdf");
        Assert.NotNull(record);
        Assert.Equal("ReportFailed", record!.Verification);
    }

    [Fact]
    public void CsvParser_HandlesEscapedQuotesAndNewlines()
    {
        var rows = EcmsReportImporter.EcmsCsv.Parse("A,B\r\n\"x, y\",\"quote \"\"here\"\"\"\r\n");

        Assert.Equal(2, rows.Count);
        Assert.Equal("x, y", rows[1][0]);
        Assert.Equal("quote \"here\"", rows[1][1]);
    }

    private EcmsUploadRecord NewRecord(string fileName, EcmsUploadStatus status) => new()
    {
        SourcePath = Path.Combine(_folder, fileName),
        SourceSize = 123,
        SourceMtimeUtc = DateTime.UtcNow,
        Sha256 = "hash-" + fileName,
        LocalRoot = _folder,
        RelativePath = fileName,
        EcmsFolder = "IC MANILA / DEPT",
        FileName = fileName,
        Status = status,
        Verification = status == EcmsUploadStatus.Verified ? "Verified" : string.Empty,
        Attempts = 1,
        RunId = "run-1",
    };

    private string WriteReport(string name, string content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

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
}
