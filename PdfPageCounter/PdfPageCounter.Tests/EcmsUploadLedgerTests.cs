using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsUploadLedgerTests : IDisposable
{
    private readonly string _folder;
    private readonly EcmsUploadLedger _ledger;

    public EcmsUploadLedgerTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "ppc-ecms-ledger-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _ledger = new EcmsUploadLedger(Path.Combine(_folder, "uploads.db"));
    }

    [Fact]
    public async Task Upsert_FindsBySourceContentAndTarget()
    {
        var record = NewRecord("A.pdf", "hash-a", "IC MANILA / DEPT");

        var id = await _ledger.UpsertAsync(record);

        Assert.True(id > 0);
        var bySource = await _ledger.FindBySourceAsync(record.SourcePath, record.SourceSize, record.SourceMtimeUtc);
        var byContent = await _ledger.FindByContentAsync("hash-a", "IC MANILA / DEPT", "A.pdf");
        var byTarget = await _ledger.FindByTargetAsync("IC MANILA / DEPT", "a.PDF");

        Assert.NotNull(bySource);
        Assert.NotNull(byContent);
        Assert.NotNull(byTarget);
        Assert.Equal(id, bySource!.Id);
        Assert.Equal(EcmsUploadStatus.Verified, bySource.Status);
    }

    [Fact]
    public async Task UpdateStatus_ChangesStateAndKeepsUploadedTimestamp()
    {
        var record = NewRecord("B.pdf", "hash-b", "IC MANILA / DEPT");
        var id = await _ledger.UpsertAsync(record);
        var uploaded = DateTime.UtcNow;

        await _ledger.UpdateStatusAsync(
            id,
            EcmsUploadStatus.Verified,
            "Verified",
            "Confirmed",
            string.Empty,
            1,
            uploaded,
            DateTime.UtcNow);

        var saved = await _ledger.GetAsync(id);
        Assert.NotNull(saved);
        Assert.Equal(EcmsUploadStatus.Verified, saved!.Status);
        Assert.Equal("Verified", saved.Verification);
        Assert.NotNull(saved.UploadedUtc);
    }

    [Fact]
    public async Task MarkInterrupted_RecoversInFlightRowsOnly()
    {
        var queued = NewRecord("Q.pdf", "hash-q", "IC MANILA / DEPT", EcmsUploadStatus.Queued);
        var verified = NewRecord("V.pdf", "hash-v", "IC MANILA / DEPT", EcmsUploadStatus.Verified);
        await _ledger.UpsertAsync(queued);
        await _ledger.UpsertAsync(verified);

        var count = await _ledger.MarkInterruptedAsync();

        Assert.Equal(1, count);
        var savedQueued = await _ledger.FindByContentAsync("hash-q", "IC MANILA / DEPT", "Q.pdf");
        var savedVerified = await _ledger.FindByContentAsync("hash-v", "IC MANILA / DEPT", "V.pdf");
        Assert.Equal(EcmsUploadStatus.Interrupted, savedQueued!.Status);
        Assert.Equal(EcmsUploadStatus.Verified, savedVerified!.Status);
    }

    [Fact]
    public async Task History_FiltersByStatusAndSearch()
    {
        await _ledger.UpsertAsync(NewRecord("Alpha.pdf", "hash-1", "IC MANILA / DEPT"));
        await _ledger.UpsertAsync(NewRecord("Beta.pdf", "hash-2", "IC MANILA / OTHER", EcmsUploadStatus.Failed));

        var failed = await _ledger.GetHistoryAsync(status: EcmsUploadStatus.Failed);
        var searched = await _ledger.GetHistoryAsync(search: "Alpha");

        Assert.Single(failed);
        Assert.Equal("Beta.pdf", failed[0].FileName);
        Assert.Single(searched);
        Assert.Equal("Alpha.pdf", searched[0].FileName);
    }

    [Fact]
    public async Task ReportImport_IsRecordedOnce()
    {
        var path = Path.Combine(_folder, "files_exception_report_1.csv");
        Assert.False(await _ledger.HasImportedReportAsync(path));

        await _ledger.RecordReportImportAsync(path, 3, 2, 1, 0);

        Assert.True(await _ledger.HasImportedReportAsync(path));
    }

    private EcmsUploadRecord NewRecord(
        string fileName,
        string hash,
        string folder,
        EcmsUploadStatus status = EcmsUploadStatus.Verified)
    {
        var source = Path.Combine(_folder, fileName);
        return new EcmsUploadRecord
        {
            SourcePath = source,
            SourceSize = 100,
            SourceMtimeUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Sha256 = hash,
            LocalRoot = _folder,
            RelativePath = fileName,
            EcmsFolder = folder,
            FileName = fileName,
            Status = status,
            Verification = status == EcmsUploadStatus.Verified ? "Verified" : string.Empty,
            Remarks = string.Empty,
            Attempts = 1,
            RunId = "run-1",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            UploadedUtc = status == EcmsUploadStatus.Verified ? DateTime.UtcNow : null,
            VerifiedUtc = status == EcmsUploadStatus.Verified ? DateTime.UtcNow : null,
        };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for a test temp folder.
        }
    }
}
