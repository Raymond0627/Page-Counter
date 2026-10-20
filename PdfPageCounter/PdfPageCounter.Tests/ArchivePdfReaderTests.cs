using System.IO.Compression;
using PdfPageCounter.Core.Services;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PdfPageCounter.Tests;

public class ArchivePdfReaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "ppc-zip-" + Guid.NewGuid());
    private readonly ArchivePdfReader _reader = new();

    public ArchivePdfReaderTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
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

    private string CreateZip(params (string EntryName, byte[] Content)[] entries)
    {
        var path = Path.Combine(_tempDir, "archive-" + Guid.NewGuid().ToString("N") + ".zip");
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var es = entry.Open();
            es.Write(content, 0, content.Length);
        }
        return path;
    }

    [Fact]
    public void ReadPdfs_ReturnsPageCountForEachPdfEntry()
    {
        var zip = CreateZip(
            ("a.pdf", BuildPdf(3)),
            ("b.pdf", BuildPdf(1)));

        var results = _reader.ReadPdfs(zip).ToList();

        Assert.Equal(2, results.Count);
        Assert.Equal(3, results.Single(r => r.EntryName == "a.pdf").PageCount);
        Assert.Equal(1, results.Single(r => r.EntryName == "b.pdf").PageCount);
        Assert.All(results, r => Assert.Null(r.Error));
    }

    [Fact]
    public void ReadPdfs_IgnoresNonPdfEntries()
    {
        var zip = CreateZip(
            ("a.pdf", BuildPdf(2)),
            ("notes.txt", "hello"u8.ToArray()),
            ("data.xlsx", "not a real workbook"u8.ToArray()));

        var results = _reader.ReadPdfs(zip).ToList();

        Assert.Single(results);
        Assert.Equal("a.pdf", results[0].EntryName);
    }

    [Fact]
    public void ReadPdfs_MatchesPdfExtensionCaseInsensitively_AndInSubfolders()
    {
        var zip = CreateZip(
            ("nested/dir/Report.PDF", BuildPdf(4)));

        var results = _reader.ReadPdfs(zip).ToList();

        Assert.Single(results);
        Assert.Equal(4, results[0].PageCount);
    }

    [Fact]
    public void ReadPdfs_CorruptPdfEntry_ReturnsPerEntryError_OtherEntriesStillCount()
    {
        var zip = CreateZip(
            ("good.pdf", BuildPdf(5)),
            ("bad.pdf", Enumerable.Repeat((byte)0xEE, 1024).ToArray()));

        var results = _reader.ReadPdfs(zip).ToList();

        Assert.Equal(2, results.Count);
        Assert.Equal(5, results.Single(r => r.EntryName == "good.pdf").PageCount);
        var bad = results.Single(r => r.EntryName == "bad.pdf");
        Assert.True(bad.PageCount < 0);
        Assert.NotNull(bad.Error);
    }

    [Fact]
    public void ReadPdfs_InvalidArchive_YieldsSingleError()
    {
        var path = Path.Combine(_tempDir, "broken.zip");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)0xAB, 512).ToArray());

        var results = _reader.ReadPdfs(path).ToList();

        Assert.Single(results);
        Assert.NotNull(results[0].Error);
    }

    [Fact]
    public void ReadPdfs_ZeroBytePdfEntry_ReportsError()
    {
        var zip = CreateZip(("empty.pdf", Array.Empty<byte>()));

        var results = _reader.ReadPdfs(zip).ToList();

        Assert.Single(results);
        Assert.NotNull(results[0].Error);
    }

    [Fact]
    public void ReadPdfs_ReportsEntrySize()
    {
        var pdf = BuildPdf(2);
        var zip = CreateZip(("a.pdf", pdf));

        var results = _reader.ReadPdfs(zip).ToList();

        Assert.Equal(pdf.Length, results[0].Size);
    }
}
