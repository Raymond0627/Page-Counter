using System.IO.Compression;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PdfPageCounter.Tests;

public class BoxResultBuilderTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ppc-builder-" + Guid.NewGuid());

    public BoxResultBuilderTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { /* best effort */ }
    }

    // ---------------- Manual FolderNode trees (no filesystem) ----------------

    private static FolderNode Node(string name, params FolderNode[] children)
    {
        var node = new FolderNode(name, @"C:\tree\" + name);
        foreach (var child in children)
        {
            child.Parent = node;
            node.Children.Add(child);
            Rebase(child, node.FullPath);
        }
        return node;
    }

    private static void Rebase(FolderNode node, string parentPath)
    {
        node.FullPath = parentPath + "\\" + node.Name;
        foreach (var child in node.Children)
        {
            Rebase(child, node.FullPath);
        }
    }

    private static FolderNode Pdf(FolderNode folder, string name, int pages, bool error = false)
    {
        folder.Files.Add(new PdfFileRecord
        {
            Name = name,
            FullPath = folder.FullPath + "\\" + name,
            PageCount = pages,
            IsError = error,
        });
        return folder;
    }

    [Fact]
    public void Build_AggregatesFilesUnderBox()
    {
        var box = Node("Box 145");
        Pdf(box, "a.pdf", 3);
        Pdf(box, "b.pdf", 4);
        var root = Node("root", box);

        var result = BoxResultBuilder.Build(root);

        var b = Assert.Single(result.Boxes);
        Assert.Equal(145, b.BoxNumber);
        Assert.Equal("Box 145", b.Label);
        Assert.Equal(2, b.FileCount);
        Assert.Equal(7, b.PageCount);
        Assert.Equal(2, result.TotalFiles);
        Assert.Equal(7, result.TotalPages);
    }

    [Fact]
    public void Build_NearestBoxWins_WhenNested()
    {
        var box1 = Node("Box 1");
        Pdf(box1, "direct.pdf", 1);
        var box2 = Node("Box 2");
        Pdf(box2, "nested.pdf", 2);
        box1.Children.Add(box2);
        var root = Node("root", box1);

        var result = BoxResultBuilder.Build(root);

        Assert.Equal(2, result.Boxes.Count);
        Assert.Equal(1, result.Boxes.Single(x => x.BoxNumber == 1).FileCount);
        Assert.Equal(1, result.Boxes.Single(x => x.BoxNumber == 2).FileCount);
    }

    [Fact]
    public void Build_CollectsFolderNumbersUnderBox()
    {
        var f03 = Node("013.01.03");
        Pdf(f03, "a.pdf", 3);
        Pdf(f03, "b.pdf", 4);
        var f04 = Node("013.01.04");
        Pdf(f04, "c.pdf", 5);
        var notDotted = Node("002");
        Pdf(notDotted, "d.pdf", 1);
        var box1 = Node("Box 1", f03, f04, notDotted);
        Pdf(box1, "loose.pdf", 9);
        var root = Node("root", box1);

        var result = BoxResultBuilder.Build(root);

        var b = Assert.Single(result.Boxes);
        Assert.Equal(5, b.FileCount);
        Assert.Equal(22, b.PageCount);
        Assert.Equal(new[] { "013.01.03", "013.01.04" }, b.Folders.Select(f => f.Text));
        Assert.Equal(2, b.Folders.Single(f => f.Text == "013.01.03").FileCount);
        Assert.Equal(7, b.Folders.Single(f => f.Text == "013.01.03").PageCount);
        Assert.Equal(1, b.Folders.Single(f => f.Text == "013.01.04").FileCount);
    }

    [Fact]
    public void Build_EmptyFolderNumber_RegisteredWithZeroCounts()
    {
        var f03 = Node("013.01.03");
        var box1 = Node("Box 1", f03);
        Pdf(box1, "loose.pdf", 2);
        var root = Node("root", box1);

        var result = BoxResultBuilder.Build(root);

        var b = Assert.Single(result.Boxes);
        Assert.Equal(1, b.FileCount);
        var folder = Assert.Single(b.Folders);
        Assert.Equal("013.01.03", folder.Text);
        Assert.Equal(0, folder.FileCount);
    }

    [Fact]
    public void Build_FolderNumberAtAnyDepth_UnderBox()
    {
        var deep = Node("013.01.04");
        Pdf(deep, "b.pdf", 2);
        var sub = Node("sub", deep);
        var box1 = Node("Box 1", sub);
        var root = Node("root", box1);

        var result = BoxResultBuilder.Build(root);

        var b = Assert.Single(result.Boxes);
        var folder = Assert.Single(b.Folders);
        Assert.Equal("013.01.04", folder.Text);
        Assert.Equal(1, folder.FileCount);
        Assert.Equal(2, folder.PageCount);
    }

    [Fact]
    public void Build_ExcelCountsPerBox_AndTotal()
    {
        var box2 = Node("Box 2");
        Pdf(box2, "a.pdf", 1);
        box2.OwnExcelFileCount = 2;
        var misc = Node("misc");
        misc.OwnExcelFileCount = 1;
        var root = Node("root", box2, misc);

        var result = BoxResultBuilder.Build(root);

        Assert.Equal(3, result.ExcelFileCount);
        Assert.Equal(2, Assert.Single(result.Boxes).ExcelFileCount);
    }

    [Fact]
    public void Build_UnboxedFolders_TrackCounts()
    {
        var misc = Node("misc");
        Pdf(misc, "a.pdf", 2);
        Pdf(misc, "b.pdf", 3);
        var f03 = Node("013.01.03");
        Pdf(f03, "c.pdf", 1);
        var root = Node("root", misc, f03);
        Pdf(root, "root.pdf", 4);

        var result = BoxResultBuilder.Build(root);

        Assert.Empty(result.Boxes);
        Assert.Equal(4, result.UnboxedFileCount);
        Assert.Equal(10, result.UnboxedPageCount);

        var folders = result.UnboxedFolders.ToDictionary(f => f.Text);
        Assert.Equal(2, folders["misc"].FileCount);
        Assert.Equal(1, folders["013.01.03"].FileCount);
        Assert.Equal(1, folders["(root)"].FileCount);
    }

    [Fact]
    public void Build_UnboxedNestedFolder_ShowsRelativePath()
    {
        var sub = Node("SUBFOLDER");
        Pdf(sub, "a.pdf", 1);
        var project = Node("PROJECT", sub);
        var root = Node("root", project);

        var result = BoxResultBuilder.Build(root);

        var entry = Assert.Single(result.UnboxedFolders);
        Assert.Equal("PROJECT\\SUBFOLDER", entry.Text);
    }

    [Fact]
    public void Build_RootItselfCanBeABox()
    {
        var root = Node("Box 9");
        Pdf(root, "a.pdf", 3);

        var result = BoxResultBuilder.Build(root);

        var b = Assert.Single(result.Boxes);
        Assert.Equal(9, b.BoxNumber);
        Assert.Equal(1, b.FileCount);
        Assert.Equal(3, b.PageCount);
    }

    [Fact]
    public void Build_ErrorFiles_CountedWithZeroPages()
    {
        var box5 = Node("Box 5");
        Pdf(box5, "err.pdf", -1, error: true);
        Pdf(box5, "ok.pdf", 2);
        var root = Node("root", box5);

        var result = BoxResultBuilder.Build(root);

        var b = Assert.Single(result.Boxes);
        Assert.Equal(2, b.FileCount);
        Assert.Equal(2, b.PageCount);
        Assert.Equal(2, result.TotalFiles);
        Assert.Equal(2, result.TotalPages);
    }

    [Fact]
    public void Build_EmptyRoot_ReturnsEmptyResult()
    {
        var root = Node("root");

        var result = BoxResultBuilder.Build(root);

        Assert.Empty(result.Boxes);
        Assert.Equal(0, result.TotalFiles);
        Assert.Equal(0, result.TotalPages);
        Assert.Equal(0, result.ExcelFileCount);
    }

    // ---------------- Parity with BoxCounter on a real folder tree ----------------

    [Fact]
    public async Task Build_MatchesBoxCounter_OnSameTree()
    {
        ValidPdf(@"Box 145\a.pdf", 3);
        ValidPdf(@"Box 145\013.01.03\b.pdf", 2);
        Pdf(@"Box 145\013.01.03\sub\c.pdf");                       // corrupt -> 0 pages
        ValidPdf(@"Box 145\Box 2\nested.pdf", 4);                  // nearest box wins
        ValidPdf(@"misc\d.pdf", 5);
        ValidPdf(@"013.01.04\e.pdf", 1);                           // unboxed folder number
        ValidPdf(@"PROJECT\SUBFOLDER\f.pdf", 2);                   // unboxed relative path
        ValidPdf(@"g.pdf", 3);                                     // unboxed root file
        ZipWithPdfs(@"Box 7\batch.zip", ("z1.pdf", 3), ("z2.pdf", 4));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Box 145"));
        File.WriteAllText(Path.Combine(_tempRoot, "Box 145", "sheet.xlsx"), "x");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "misc"));
        File.WriteAllText(Path.Combine(_tempRoot, "misc", "unboxed.xlsx"), "x");

        var expected = await new BoxCounter().ScanAsync(_tempRoot, CancellationToken.None);

        var scanner = new FolderScanner(
            new PdfPageCounterService(new PageCountCache()),
            new DuplicateDetector());
        var root = await scanner.ScanAsync(_tempRoot, CancellationToken.None);

        var built = BoxResultBuilder.Build(root);

        AssertBoxResultsEqual(expected, built);
    }

    private static void AssertBoxResultsEqual(BoxScanResult expected, BoxScanResult actual)
    {
        Assert.Equal(expected.TotalFiles, actual.TotalFiles);
        Assert.Equal(expected.TotalPages, actual.TotalPages);
        Assert.Equal(expected.ExcelFileCount, actual.ExcelFileCount);
        Assert.Equal(expected.UnboxedFileCount, actual.UnboxedFileCount);
        Assert.Equal(expected.UnboxedPageCount, actual.UnboxedPageCount);

        Assert.Equal(
            expected.UnboxedFolders.Select(f => (f.Text, f.FileCount, f.PageCount)),
            actual.UnboxedFolders.Select(f => (f.Text, f.FileCount, f.PageCount)));

        Assert.Equal(expected.Boxes.Count, actual.Boxes.Count);
        foreach (var (e, a) in expected.Boxes.Zip(actual.Boxes))
        {
            Assert.Equal(e.BoxNumber, a.BoxNumber);
            Assert.Equal(e.Label, a.Label);
            Assert.Equal(e.FileCount, a.FileCount);
            Assert.Equal(e.PageCount, a.PageCount);
            Assert.Equal(e.ExcelFileCount, a.ExcelFileCount);
            Assert.Equal(
                e.Folders.Select(f => (f.Text, f.FileCount, f.PageCount)),
                a.Folders.Select(f => (f.Text, f.FileCount, f.PageCount)));
        }
    }

    // ---------------- Filesystem helpers (same style as FolderScannerTests) ----------------

    private void Pdf(string relativePath)
    {
        var path = Path.Combine(_tempRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    private void ValidPdf(string relativePath, int pages)
    {
        var path = Path.Combine(_tempRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, BuildPdf(pages));
    }

    private void ZipWithPdfs(string relativePath, params (string EntryName, int Pages)[] entries)
    {
        var path = Path.Combine(_tempRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, pages) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var es = entry.Open();
            var bytes = BuildPdf(pages);
            es.Write(bytes, 0, bytes.Length);
        }
    }

    private static byte[] BuildPdf(int pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (int i = 0; i < pages; i++)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText("t", 12, new PdfPoint(25, 700), font);
        }
        return builder.Build();
    }
}
