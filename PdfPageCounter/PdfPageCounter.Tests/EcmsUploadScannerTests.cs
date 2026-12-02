using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsUploadScannerTests : IDisposable
{
    private readonly string _root;

    public EcmsUploadScannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ppc-ecms-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Scan_PreservesRootFolderAndSkipsNonPdf()
    {
        var dropped = Path.Combine(_root, "Batch_01");
        var sub = Path.Combine(dropped, "R&D", "Sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(dropped, "A.pdf"), "pdf");
        File.WriteAllText(Path.Combine(sub, "B.PDF"), "pdf");
        File.WriteAllText(Path.Combine(sub, "notes.txt"), "text");

        var scanner = new EcmsUploadScanner();
        var result = scanner.Scan([dropped], "IC MANILA / DEPT", preserveRootFolderName: true);

        Assert.Equal(2, result.Candidates.Count);
        Assert.Equal(1, result.SkippedNonPdfCount);
        var first = result.Candidates.Single(c => c.FileName == "A.pdf");
        var second = result.Candidates.Single(c => c.FileName == "B.PDF");
        Assert.Equal("IC MANILA / DEPT / Batch_01", first.EcmsFolder);
        Assert.Equal("IC MANILA / DEPT / Batch_01 / R and D / Sub", second.EcmsFolder);
        Assert.True(second.FolderNameWasSanitised);
        Assert.Contains("R&D -> R and D", second.SanitiseNote);
    }

    [Fact]
    public void Scan_CanFlattenTheDroppedFolder()
    {
        var dropped = Path.Combine(_root, "Batch_01");
        Directory.CreateDirectory(dropped);
        File.WriteAllText(Path.Combine(dropped, "A.pdf"), "pdf");

        var scanner = new EcmsUploadScanner();
        var result = scanner.Scan([dropped], "IC MANILA / DEPT", preserveRootFolderName: false);

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("IC MANILA / DEPT", candidate.EcmsFolder);
    }

    [Fact]
    public void Scan_SinglePdfGoesDirectlyIntoDestination()
    {
        var file = Path.Combine(_root, "Single.pdf");
        File.WriteAllText(file, "pdf");

        var scanner = new EcmsUploadScanner();
        var result = scanner.Scan([file], "IC MANILA / DEPT", preserveRootFolderName: true);

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("IC MANILA / DEPT", candidate.EcmsFolder);
        Assert.Equal("Single.pdf", candidate.FileName);
    }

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
