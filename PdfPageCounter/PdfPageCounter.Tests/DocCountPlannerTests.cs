using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PdfPageCounter.Tests;

public sealed class DocCountPlannerTests : IDisposable
{
    private readonly string _root;

    public DocCountPlannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pcount-doccount-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Best effort test cleanup.
        }
    }

    [Fact]
    public void DifferentDocumentsWithSameName_GetNextGapCount()
    {
        CreatePdf("a/0001_017_MALAYAN INS CO INC.pdf", pages: 1);
        CreatePdf("b/0001_017_MALAYAN INS CO INC.pdf", pages: 2);

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(2, plan.PdfCount);
        Assert.Equal(1, plan.ReadyCount);
        Assert.Equal(1, plan.NoChangeCount);
        Assert.Equal(0, plan.DuplicateCount);

        var kept = Assert.Single(plan.Candidates.Where(c => c.DirectoryPath.EndsWith("a", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(RenameItemStatus.NoChange, kept.Status);

        var changed = Assert.Single(plan.Candidates.Where(c => c.DirectoryPath.EndsWith("b", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(RenameItemStatus.Ready, changed.Status);
        Assert.Equal("0002_017_MALAYAN INS CO INC.pdf", changed.FinalName);
    }

    [Fact]
    public void FillFirstGapAboveGroupMinimum()
    {
        CreatePdf("a/0001_017_COMPANY.pdf", pages: 1);
        CreatePdf("b/0001_017_COMPANY.pdf", pages: 2);
        CreatePdf("c/0003_017_COMPANY.pdf", pages: 3);

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "0001_017_COMPANY.pdf" &&
            c.DirectoryPath.EndsWith("a", StringComparison.OrdinalIgnoreCase) &&
            c.Status == RenameItemStatus.NoChange);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "0001_017_COMPANY.pdf" &&
            c.DirectoryPath.EndsWith("b", StringComparison.OrdinalIgnoreCase) &&
            c.FinalName == "0002_017_COMPANY.pdf" &&
            c.Status == RenameItemStatus.Ready);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "0003_017_COMPANY.pdf" &&
            c.Status == RenameItemStatus.NoChange);
    }

    [Fact]
    public void IdenticalCopies_AreSkipped_AndOnlyOneKeepsCount()
    {
        var first = CreatePdf("a/0001_017_COMPANY.pdf", pages: 2);
        CopyFile(first, "b/0001_017_COMPANY.pdf");

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(0, plan.ReadyCount);
        Assert.Equal(1, plan.NoChangeCount);
        Assert.Equal(1, plan.DuplicateCount);
        Assert.Contains(plan.Candidates, c =>
            c.Status == RenameItemStatus.Duplicate &&
            c.Note.Contains("Identical duplicate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IdenticalCopyAndDifferentDocument_AtSameCount()
    {
        CreatePdf("a/0001_017_COMPANY.pdf", pages: 1);
        var second = CreatePdf("b/0001_017_COMPANY.pdf", pages: 2);
        CopyFile(second, "c/0001_017_COMPANY.pdf");

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(1, plan.ReadyCount);
        Assert.Equal(1, plan.NoChangeCount);
        Assert.Equal(1, plan.DuplicateCount);

        var changed = Assert.Single(plan.Candidates.Where(c => c.Status == RenameItemStatus.Ready));
        Assert.Equal("0002_017_COMPANY.pdf", changed.FinalName);

        var duplicate = Assert.Single(plan.Candidates.Where(c => c.Status == RenameItemStatus.Duplicate));
        Assert.Equal("0001_017_COMPANY.pdf", duplicate.FinalName);
    }

    [Fact]
    public void DatePrefixes_AreSeparateGroups()
    {
        CreatePdf("a/2019020028_003_KAISER INTERNATIONAL HEALTH GROUP INC.pdf", pages: 1);
        CreatePdf("b/2019020028_003_KAISER INTERNATIONAL HEALTH GROUP INC.pdf", pages: 2);
        CreatePdf("c/2019030028_003_KAISER INTERNATIONAL HEALTH GROUP INC.pdf", pages: 1);

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(1, plan.ReadyCount);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName.StartsWith("201902", StringComparison.Ordinal) &&
            c.FinalName == "2019020029_003_KAISER INTERNATIONAL HEALTH GROUP INC.pdf" &&
            c.Status == RenameItemStatus.Ready);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName.StartsWith("201903", StringComparison.Ordinal) &&
            c.Status == RenameItemStatus.NoChange);
    }

    [Fact]
    public void InvalidNamesAndNonPdfs_AreSkippedWithReasons()
    {
        CreatePdf("a/0001_017_COMPANY.pdf", pages: 1);
        CreatePdf("a/202502124_003_GSIS WITH FIDELITY INSURANCE COMPANY INC.pdf", pages: 1);
        File.WriteAllText(Path.Combine(_root, "a", "notes.txt"), "notes");

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Single(plan.Candidates);
        Assert.Equal(2, plan.SkippedCount);
        Assert.Contains(plan.SkippedItems, item =>
            item.Reason.StartsWith("Invalid filename", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.SkippedItems, item =>
            item.Reason == "Skipped (not PDF)");
    }

    [Fact]
    public void CountOverflow_IsReportedAsError()
    {
        CreatePdf("a/9999_017_COMPANY.pdf", pages: 1);
        CreatePdf("b/9999_017_COMPANY.pdf", pages: 2);

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(1, plan.NoChangeCount);
        Assert.Equal(1, plan.ErrorCount);
        Assert.Contains(plan.Candidates, c =>
            c.Status == RenameItemStatus.Error &&
            c.Note.Contains("No free document count", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DifferentCompanyOrDivision_DoesNotCollide()
    {
        CreatePdf("a/0001_017_ALPHA INS CO.pdf", pages: 1);
        CreatePdf("b/0001_017_BETA INS CO.pdf", pages: 2);
        CreatePdf("c/0001_018_ALPHA INS CO.pdf", pages: 3);

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(0, plan.ReadyCount);
        Assert.Equal(3, plan.NoChangeCount);
    }

    [Fact]
    public void SameSizeAndPageCountButDifferentContent_IsRenumbered()
    {
        var first = CreatePdf("a/0001_017_COMPANY.pdf", pages: 1, text: "AAAA");
        var second = CreatePdf("b/0001_017_COMPANY.pdf", pages: 1, text: "BBBB");

        Assert.Equal(new FileInfo(first).Length, new FileInfo(second).Length);

        var plan = new DocCountPlanner().BuildPlan(_root);

        Assert.Equal(1, plan.ReadyCount);
        Assert.Equal(0, plan.DuplicateCount);
        Assert.Contains(plan.Candidates, c =>
            c.Status == RenameItemStatus.Ready &&
            c.FinalName == "0002_017_COMPANY.pdf");
    }

    [Fact]
    public void FastMode_SameSizeAndTimestamp_IsTreatedAsDuplicate()
    {
        var first = CreatePdf("a/0001_017_COMPANY.pdf", pages: 1, text: "AAAA");
        var second = CreatePdf("b/0001_017_COMPANY.pdf", pages: 1, text: "BBBB");
        var timestamp = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(first, timestamp);
        File.SetLastWriteTimeUtc(second, timestamp);

        var plan = new DocCountPlanner(verifyContent: false).BuildPlan(_root);

        Assert.Equal(0, plan.ReadyCount);
        Assert.Equal(1, plan.DuplicateCount);
    }

    [Fact]
    public void FastMode_SameSizeDifferentTimestamp_IsRenumbered()
    {
        var first = CreatePdf("a/0001_017_COMPANY.pdf", pages: 1, text: "AAAA");
        var second = CreatePdf("b/0001_017_COMPANY.pdf", pages: 1, text: "BBBB");
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(second, new DateTime(2026, 1, 2, 3, 4, 6, DateTimeKind.Utc));

        var plan = new DocCountPlanner(verifyContent: false).BuildPlan(_root);

        Assert.Equal(1, plan.ReadyCount);
        Assert.Equal(0, plan.DuplicateCount);
    }

    private string CreatePdf(string relativePath, int pages, string text = "t")
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var index = 0; index < pages; index++)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText(text, 12, new PdfPoint(25, 700), font);
        }

        File.WriteAllBytes(fullPath, builder.Build());
        return fullPath;
    }

    private void CopyFile(string source, string relativeDestination)
    {
        var destination = Path.Combine(_root, relativeDestination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }
}
