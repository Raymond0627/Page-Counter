using System.IO.Compression;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public class NoPdfFolderScannerTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ppc-nopdf-" + Guid.NewGuid());

    public NoPdfFolderScannerTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { /* best effort */ }
    }

    private string Dir(params string[] parts)
    {
        var path = Path.Combine(new[] { _tempRoot }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteFile(string folder, string name, int bytes = 1)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name), new byte[bytes]);
    }

    private static void WriteZip(string folder, string name, params string[] entryNames)
    {
        Directory.CreateDirectory(folder);
        using var stream = File.Create(Path.Combine(folder, name));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var entryName in entryNames)
        {
            var entry = archive.CreateEntry(entryName);
            using var entryStream = entry.Open();
            entryStream.WriteByte(1);
        }
    }

    [Fact]
    public void Scan_ReportsFolderWhoseWholeSubtreeHasNoPdfs()
    {
        var folders = Dir("no-pdfs");
        Dir("no-pdfs", "sub", "deeper");
        WriteFile(Path.Combine(folders, "sub"), "notes.txt", 3);

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        var folder = Assert.Single(result.Folders);
        Assert.Equal(folders, folder.FullPath);
        Assert.Equal("no-pdfs", folder.Name);
        Assert.Equal(1, folder.Depth);
        Assert.Equal(2, folder.SubfolderCount);
        Assert.Equal(1, folder.FileCount);
        Assert.Equal(3, folder.TotalBytes);
    }

    [Fact]
    public void Scan_CollapsesNestedNoPdfFoldersToTopmost()
    {
        var top = Dir("a", "b", "c");
        WriteFile(_tempRoot, "keep.pdf");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        var folder = Assert.Single(result.Folders);
        Assert.Equal(Path.Combine(_tempRoot, "a"), folder.FullPath);
        Assert.Equal(2, folder.SubfolderCount);
        Assert.NotEqual(top, folder.FullPath);
    }

    [Fact]
    public void Scan_DoesNotReportFolderWhenNestedPdfExists()
    {
        var folder = Dir("branch", "deep");
        WriteFile(folder, "document.PDF");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Empty(result.Folders);
        Assert.Equal(1, result.PdfFilesFound);
        Assert.False(result.RootHasNoPdfs);
    }

    [Fact]
    public void Scan_ReportsOnlyCleanSiblingBranches()
    {
        WriteFile(Dir("has-pdf"), "document.pdf");
        Dir("has-pdf", "clean", "empty");
        var cleanTop = Dir("clean-top");
        Dir("clean-top", "nested");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Equal(2, result.Folders.Count);

        var paths = result.Folders.Select(f => f.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains(Path.Combine(_tempRoot, "has-pdf", "clean"), paths);
        Assert.Contains(cleanTop, paths);
        Assert.DoesNotContain(Path.Combine(_tempRoot, "has-pdf"), paths);
    }

    [Fact]
    public void Scan_NeverReportsTheRootFolder()
    {
        WriteFile(_tempRoot, "loose.txt", 2);
        Dir("empty");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Single(result.Folders);
        Assert.True(result.RootHasNoPdfs);
        Assert.DoesNotContain(result.Folders, f => f.FullPath == _tempRoot);
    }

    [Fact]
    public void Scan_CountsAllNonPdfFilesAndBytes()
    {
        var folder = Dir("mixed");
        WriteFile(folder, "a.txt", 4);
        WriteFile(folder, "b.bin", 6);
        WriteFile(Path.Combine(folder, "sub"), "c.jpg", 10);

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        var item = Assert.Single(result.Folders);
        Assert.Equal(3, item.FileCount);
        Assert.Equal(20, item.TotalBytes);
        Assert.Equal(1, item.SubfolderCount);
        Assert.Equal(3, result.FileCount);
        Assert.Equal(20, result.TotalBytes);
    }

    [Fact]
    public void Scan_TreatsPdfExtensionCaseInsensitively()
    {
        WriteFile(Dir("lower"), "a.pdf");
        WriteFile(Dir("upper"), "b.Pdf");
        WriteFile(Dir("mixed"), "c.PDF");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Empty(result.Folders);
        Assert.Equal(3, result.PdfFilesFound);
    }

    [Fact]
    public void Scan_ReportsNoCandidatesForEmptyRoot()
    {
        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Empty(result.Folders);
        Assert.Equal(1, result.FoldersScanned);
        Assert.True(result.RootHasNoPdfs);
    }

    [Fact]
    public void Scan_ProtectsFolderWhoseZipContainsPdf()
    {
        WriteZip(Dir("zipped"), "documents.zip", "scan.pdf");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Empty(result.Folders);
        Assert.False(result.RootHasNoPdfs);
    }

    [Fact]
    public void Scan_AllowsFolderWhoseZipHasNoPdfs()
    {
        var folder = Dir("zipped");
        WriteZip(folder, "scans.zip", "notes.txt", "photo.jpg");

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        var item = Assert.Single(result.Folders);
        Assert.Equal(folder, item.FullPath);
        Assert.Equal(1, item.FileCount);
    }

    [Fact]
    public void Scan_ProtectsFolderWithUnreadableZip()
    {
        var folder = Dir("broken");
        WriteFile(folder, "archive.zip", 64);

        var result = new NoPdfFolderScanner().Scan(_tempRoot);

        Assert.Empty(result.Folders);
    }
}
