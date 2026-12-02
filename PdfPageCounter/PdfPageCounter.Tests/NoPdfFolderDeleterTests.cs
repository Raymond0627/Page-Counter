using System.IO.Compression;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public class NoPdfFolderDeleterTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ppc-nopdf-del-" + Guid.NewGuid());

    public NoPdfFolderDeleterTests()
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

    private IReadOnlyList<NoPdfFolderItem> ScanCandidates()
    {
        return new NoPdfFolderScanner().Scan(_tempRoot).Folders;
    }

    [Fact]
    public void Delete_RemovesTreeAndCountsFiles()
    {
        var folder = Dir("leftover");
        WriteFile(folder, "a.txt", 4);
        WriteFile(Path.Combine(folder, "sub"), "b.bin", 6);

        var result = new NoPdfFolderDeleter().Delete(ScanCandidates());

        var item = Assert.Single(result.Items);
        Assert.Equal(NoPdfDeleteStatus.Deleted, item.Status);
        Assert.Equal(2, item.FilesDeleted);
        Assert.Equal(10, item.BytesDeleted);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(1, result.DeletedCount);
    }

    [Fact]
    public void Delete_LeavesFolderThatGainedAPdfAfterTheScan()
    {
        var folder = Dir("changed");
        WriteFile(folder, "old.txt", 2);

        var candidates = ScanCandidates();
        WriteFile(folder, "new.pdf", 5);

        var result = new NoPdfFolderDeleter().Delete(candidates);

        var item = Assert.Single(result.Items);
        Assert.Equal(NoPdfDeleteStatus.SkippedContainsPdf, item.Status);
        Assert.True(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(folder, "new.pdf")));
        Assert.Equal(1, result.SkippedCount);
    }

    [Fact]
    public void Delete_LeavesFolderWhenZipWithPdfAppearsAfterTheScan()
    {
        var folder = Dir("zipped-later");
        WriteFile(folder, "notes.txt", 2);

        var candidates = ScanCandidates();
        WriteZip(folder, "documents.zip", "scan.pdf");

        var result = new NoPdfFolderDeleter().Delete(candidates);

        var item = Assert.Single(result.Items);
        Assert.Equal(NoPdfDeleteStatus.SkippedContainsPdf, item.Status);
        Assert.True(File.Exists(Path.Combine(folder, "documents.zip")));
    }

    [Fact]
    public void Delete_ClearsReadOnlyFiles()
    {
        var folder = Dir("readonly");
        var file = Path.Combine(folder, "locked.txt");
        WriteFile(folder, "locked.txt", 3);
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var result = new NoPdfFolderDeleter().Delete(ScanCandidates());

        var item = Assert.Single(result.Items);
        Assert.Equal(NoPdfDeleteStatus.Deleted, item.Status);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Delete_ClearsReadOnlyDirectories()
    {
        var folder = Dir("readonly-dirs");
        var nested = Dir("readonly-dirs", "nested");
        WriteFile(nested, "a.txt", 2);
        File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.ReadOnly);
        File.SetAttributes(nested, File.GetAttributes(nested) | FileAttributes.ReadOnly);

        var result = new NoPdfFolderDeleter().Delete(ScanCandidates());

        var item = Assert.Single(result.Items);
        Assert.Equal(NoPdfDeleteStatus.Deleted, item.Status);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Delete_ProcessesEveryCandidate()
    {
        var first = Dir("one", "nested");
        var second = Dir("two");
        Dir("three");

        var result = new NoPdfFolderDeleter().Delete(ScanCandidates());

        Assert.Equal(3, result.DeletedCount);
        Assert.All(result.Items, item => Assert.Equal(NoPdfDeleteStatus.Deleted, item.Status));
        Assert.False(Directory.Exists(first));
        Assert.False(Directory.Exists(second));
        Assert.False(Directory.Exists(Path.Combine(_tempRoot, "three")));
    }

    [Fact]
    public void Delete_ReportsAlreadyRemovedFoldersAsDeleted()
    {
        var folder = Dir("gone");
        var candidates = ScanCandidates();
        Directory.Delete(folder, recursive: true);

        var result = new NoPdfFolderDeleter().Delete(candidates);

        var item = Assert.Single(result.Items);
        Assert.Equal(NoPdfDeleteStatus.Deleted, item.Status);
        Assert.Equal("Already removed.", item.Note);
    }

    [Fact]
    public void Delete_StopsWhenCancelled()
    {
        Dir("one");
        Dir("two");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new NoPdfFolderDeleter().Delete(ScanCandidates(), cts.Token);

        Assert.True(result.IsCancelled);
        Assert.Empty(result.Items);
        Assert.True(Directory.Exists(Path.Combine(_tempRoot, "one")));
        Assert.True(Directory.Exists(Path.Combine(_tempRoot, "two")));
    }
}
