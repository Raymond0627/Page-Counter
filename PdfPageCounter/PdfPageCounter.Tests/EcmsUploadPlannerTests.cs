using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsUploadPlannerTests : IDisposable
{
    private readonly string _root;
    private readonly EcmsUploadLedger _ledger;

    public EcmsUploadPlannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ppc-ecms-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _ledger = new EcmsUploadLedger(Path.Combine(_root, "uploads.db"));
    }

    [Fact]
    public async Task NewFile_IsQueued_ThenSkippedWhenLedgerIsVerified()
    {
        var file = Path.Combine(_root, "A.pdf");
        await File.WriteAllTextAsync(file, "first content");
        var candidate = Scan(file);
        var planner = new EcmsUploadPlanner(_ledger);
        var options = Options();

        var first = await planner.PlanAsync([candidate], "run-1", options);
        var firstItem = Assert.Single(first);
        Assert.Equal(EcmsUploadDecision.Upload, firstItem.Decision);
        Assert.True(string.IsNullOrWhiteSpace(candidate.Sha256));

        var record = new EcmsUploadRecord
        {
            SourcePath = file,
            SourceSize = candidate.Size,
            SourceMtimeUtc = candidate.LastWriteUtc,
            Sha256 = ContentHasher.Sha256File(file),
            LocalRoot = _root,
            RelativePath = "A.pdf",
            EcmsFolder = "IC MANILA / DEPT",
            FileName = "A.pdf",
            Status = EcmsUploadStatus.Verified,
            Verification = "Verified",
            Attempts = 1,
            RunId = "run-1",
        };
        await _ledger.UpsertAsync(record);

        var second = await planner.PlanAsync([candidate], "run-2", options);
        var secondItem = Assert.Single(second);
        Assert.Equal(EcmsUploadDecision.SkipVerified, secondItem.Decision);
        Assert.Equal(EcmsUploadStatus.Skipped, secondItem.Status);
    }

    [Fact]
    public async Task ChangedFile_IsFlaggedModified()
    {
        var file = Path.Combine(_root, "B.pdf");
        await File.WriteAllTextAsync(file, "first content");
        var candidate = Scan(file);
        var planner = new EcmsUploadPlanner(_ledger);
        var options = Options();

        await planner.PlanAsync([candidate], "run-1", options);

        var record = new EcmsUploadRecord
        {
            SourcePath = file,
            SourceSize = candidate.Size,
            SourceMtimeUtc = candidate.LastWriteUtc,
            Sha256 = ContentHasher.Sha256File(file),
            LocalRoot = _root,
            RelativePath = "B.pdf",
            EcmsFolder = "IC MANILA / DEPT",
            FileName = "B.pdf",
            Status = EcmsUploadStatus.Verified,
            Verification = "Verified",
            Attempts = 1,
            RunId = "run-1",
        };
        await _ledger.UpsertAsync(record);

        await Task.Delay(20);
        await File.WriteAllTextAsync(file, "changed content that is different");
        var changed = Scan(file);
        var items = await planner.PlanAsync([changed], "run-2", options);

        var item = Assert.Single(items);
        Assert.Equal(EcmsUploadDecision.Modified, item.Decision);
        Assert.Equal(EcmsUploadStatus.Modified, item.Status);
    }

    [Fact]
    public async Task FailedRecord_IsQueuedForRetry()
    {
        var file = Path.Combine(_root, "C.pdf");
        await File.WriteAllTextAsync(file, "content");
        var candidate = Scan(file);
        var planner = new EcmsUploadPlanner(_ledger);
        var options = Options();

        await planner.PlanAsync([candidate], "run-1", options);

        var record = new EcmsUploadRecord
        {
            SourcePath = file,
            SourceSize = candidate.Size,
            SourceMtimeUtc = candidate.LastWriteUtc,
            Sha256 = ContentHasher.Sha256File(file),
            LocalRoot = _root,
            RelativePath = "C.pdf",
            EcmsFolder = "IC MANILA / DEPT",
            FileName = "C.pdf",
            Status = EcmsUploadStatus.Failed,
            LastError = "ECMS error",
            Attempts = 1,
            RunId = "run-1",
        };
        await _ledger.UpsertAsync(record);

        var items = await planner.PlanAsync([candidate], "run-2", options);
        var item = Assert.Single(items);
        Assert.Equal(EcmsUploadDecision.Retry, item.Decision);
        Assert.Equal(EcmsUploadStatus.Queued, item.Status);
    }

    [Fact]
    public async Task LedgerRecordWithOldTargetPath_DoesNotBlockNewTarget()
    {
        var file = Path.Combine(_root, "D.pdf");
        await File.WriteAllTextAsync(file, "content");
        var candidate = Scan(file);
        var planner = new EcmsUploadPlanner(_ledger);
        var options = Options();

        await planner.PlanAsync([candidate], "run-1", options);

        var record = new EcmsUploadRecord
        {
            SourcePath = file,
            SourceSize = candidate.Size,
            SourceMtimeUtc = candidate.LastWriteUtc,
            Sha256 = ContentHasher.Sha256File(file),
            LocalRoot = _root,
            RelativePath = "D.pdf",
            EcmsFolder = "IC MANILA / OLD FOLDER",
            FileName = "D.pdf",
            Status = EcmsUploadStatus.Verified,
            Verification = "Verified",
            Attempts = 1,
            RunId = "run-1",
        };
        await _ledger.UpsertAsync(record);

        var items = await planner.PlanAsync([candidate], "run-2", options);
        var item = Assert.Single(items);
        Assert.Equal(EcmsUploadDecision.Upload, item.Decision);
        Assert.Equal(EcmsUploadStatus.Queued, item.Status);
    }

    private EcmsUploadCandidate Scan(string file)
    {
        var result = new EcmsUploadScanner().Scan([file], "IC MANILA / DEPT", preserveRootFolderName: true);
        return Assert.Single(result.Candidates);
    }

    private static EcmsConnectionOptions Options() => new()
    {
        MaxFileMb = 50,
        Concurrency = 1,
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }
}
