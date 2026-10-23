using System.IO.Compression;
using System.Text;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public class BatchUnzipServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ppc-unzip-" + Guid.NewGuid());

    public BatchUnzipServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private string PathOf(string relative) => Path.Combine(_root, relative);

    private void WriteZip(string relativePath, params (string Name, byte[] Data)[] entries)
    {
        var path = PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, BuildZip(entries));
    }

    private static byte[] BuildZip(params (string Name, byte[] Data)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name);
                if (name.EndsWith('/') || name.EndsWith('\\'))
                {
                    continue;
                }

                using var stream = entry.Open();
                stream.Write(data, 0, data.Length);
            }
        }
        return buffer.ToArray();
    }

    private static byte[] Text(string value) => Encoding.UTF8.GetBytes(value);

    private static string ReadText(string path) => File.ReadAllText(path);

    [Fact]
    public async Task Run_ExtractsIntoNamedFolder_AndDeletesZip()
    {
        WriteZip("docs.zip",
            ("a.txt", Text("alpha")),
            ("sub/b.txt", Text("beta")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal(BatchUnzipStatus.Extracted, item.Status);
        Assert.Equal(2, item.FileCount);
        Assert.False(File.Exists(PathOf("docs.zip")));
        Assert.Equal("alpha", ReadText(PathOf(@"docs\a.txt")));
        Assert.Equal("beta", ReadText(PathOf(@"docs\sub\b.txt")));
        Assert.Equal(PathOf("docs"), item.OutputFolder);
        Assert.Equal(1, result.ExtractedCount);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public async Task Run_UsesUniqueName_WhenDestinationExists()
    {
        Directory.CreateDirectory(PathOf("docs"));
        File.WriteAllText(PathOf(@"docs\existing.txt"), "keep me");
        WriteZip("docs.zip", ("a.txt", Text("alpha")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal(BatchUnzipStatus.Extracted, item.Status);
        Assert.Equal(PathOf("docs (1)"), item.OutputFolder);
        Assert.Equal("keep me", ReadText(PathOf(@"docs\existing.txt")));
        Assert.Equal("alpha", ReadText(PathOf(@"docs (1)\a.txt")));
        Assert.False(File.Exists(PathOf("docs.zip")));
    }

    [Fact]
    public async Task Run_ExtractsNestedZipsRecursively()
    {
        var inner = BuildZip(("deep.txt", Text("deep")));
        WriteZip("outer.zip", ("inner.zip", inner));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, i => Assert.Equal(BatchUnzipStatus.Extracted, i.Status));
        Assert.Equal("deep", ReadText(PathOf(@"outer\inner\deep.txt")));
        Assert.False(File.Exists(PathOf(@"outer\inner.zip")));
        Assert.False(File.Exists(PathOf("outer.zip")));

        var nested = result.Items.Single(i => i.ZipName == "inner.zip");
        Assert.Equal(1, nested.Depth);
    }

    [Fact]
    public async Task Run_NonRecursive_LeavesNestedZips()
    {
        var inner = BuildZip(("deep.txt", Text("deep")));
        WriteZip("outer.zip", ("inner.zip", inner));

        var result = await new BatchUnzipService().RunAsync(
            _root,
            CancellationToken.None,
            new BatchUnzipOptions { RecurseIntoExtractedZips = false });

        var item = Assert.Single(result.Items);
        Assert.Equal(BatchUnzipStatus.Extracted, item.Status);
        Assert.True(File.Exists(PathOf(@"outer\inner.zip")));
        Assert.False(Directory.Exists(PathOf(@"outer\inner")));
        Assert.False(File.Exists(PathOf("outer.zip")));
    }

    [Fact]
    public async Task Run_CorruptZip_FailsAndKeepsFile()
    {
        File.WriteAllBytes(PathOf("bad.zip"), Enumerable.Repeat((byte)0xAB, 256).ToArray());
        WriteZip("ok.zip", ("a.txt", Text("ok")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var bad = result.Items.Single(i => i.ZipName == "bad.zip");
        Assert.Equal(BatchUnzipStatus.Failed, bad.Status);
        Assert.NotNull(bad.Error);
        Assert.True(File.Exists(PathOf("bad.zip")));

        var ok = result.Items.Single(i => i.ZipName == "ok.zip");
        Assert.Equal(BatchUnzipStatus.Extracted, ok.Status);
        Assert.False(File.Exists(PathOf("ok.zip")));
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(1, result.ExtractedCount);
    }

    [Fact]
    public async Task Run_ZipSlipEntry_FailsWithoutWritingOutside()
    {
        WriteZip("evil.zip", (@"..\escaped.txt", Text("nope")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal(BatchUnzipStatus.Failed, item.Status);
        Assert.False(File.Exists(Path.Combine(_root, "..", "escaped.txt")));
        Assert.True(File.Exists(PathOf("evil.zip")));
        Assert.False(Directory.Exists(PathOf("evil")));
    }

    [Fact]
    public async Task Run_PreservesEmptyDirectories()
    {
        WriteZip("withdirs.zip",
            ("empty/", Array.Empty<byte>()),
            ("nested/inner/", Array.Empty<byte>()),
            ("nested/a.txt", Text("a")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        Assert.Equal(BatchUnzipStatus.Extracted, Assert.Single(result.Items).Status);
        Assert.True(Directory.Exists(PathOf(@"withdirs\empty")));
        Assert.True(Directory.Exists(PathOf(@"withdirs\nested\inner")));
        Assert.Equal("a", ReadText(PathOf(@"withdirs\nested\a.txt")));
    }

    [Fact]
    public async Task Run_EmptyZip_CreatesFolderAndDeletesZip()
    {
        WriteZip("empty.zip");

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal(BatchUnzipStatus.Extracted, item.Status);
        Assert.Equal(0, item.FileCount);
        Assert.True(Directory.Exists(PathOf("empty")));
        Assert.False(File.Exists(PathOf("empty.zip")));
    }

    [Fact]
    public async Task Run_DepthLimit_SkipsDeeperZips()
    {
        var deep = BuildZip(("deepest.txt", Text("x")));
        var inner = BuildZip(("deep.zip", deep));
        WriteZip("outer.zip", ("inner.zip", inner));

        var result = await new BatchUnzipService().RunAsync(
            _root,
            CancellationToken.None,
            new BatchUnzipOptions { MaxNestedDepth = 1 });

        Assert.Equal(2, result.Items.Count(i => i.Status == BatchUnzipStatus.Extracted));
        var skipped = Assert.Single(result.Items, i => i.Status == BatchUnzipStatus.Skipped);
        Assert.Equal("deep.zip", skipped.ZipName);
        Assert.Equal(2, skipped.Depth);
        Assert.True(File.Exists(PathOf(@"outer\inner\deep.zip")));
        Assert.False(Directory.Exists(PathOf(@"outer\inner\deep")));
    }

    [Fact]
    public async Task Run_PreCancelled_LeavesZipsUntouched()
    {
        WriteZip("docs.zip", ("a.txt", Text("a")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await new BatchUnzipService().RunAsync(_root, cts.Token);

        Assert.True(result.IsCancelled);
        Assert.True(File.Exists(PathOf("docs.zip")));
        Assert.False(Directory.Exists(PathOf("docs")));
        Assert.Empty(Directory.GetDirectories(_root, ".*.unzipping-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Run_IgnoresStagingFolders()
    {
        WriteZip(@".docs.unzipping-abc\pending.zip", ("a.txt", Text("a")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.True(File.Exists(PathOf(@".docs.unzipping-abc\pending.zip")));
    }

    [Fact]
    public async Task Run_IgnoresNonZipFiles()
    {
        File.WriteAllText(PathOf("notes.txt"), "hi");

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.True(File.Exists(PathOf("notes.txt")));
    }

    [Fact]
    public async Task Run_LockedZip_FailsAndKeepsFile()
    {
        WriteZip("locked.zip", ("a.txt", Text("a")));
        using var hold = new FileStream(PathOf("locked.zip"), FileMode.Open, FileAccess.Read, FileShare.None);

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal(BatchUnzipStatus.Failed, item.Status);
        Assert.True(File.Exists(PathOf("locked.zip")));
    }

    [Fact]
    public async Task Run_RaisesDiscoveryAndCompletionEvents()
    {
        WriteZip("a.zip", ("a.txt", Text("a")));
        WriteZip(@".docs.unzipping-abc\ignored.zip", ("b.txt", Text("b")));

        var service = new BatchUnzipService();
        var discovered = new List<string>();
        var completed = new List<BatchUnzipItem>();
        service.ZipDiscovered += p => { lock (discovered) discovered.Add(p); };
        service.ItemCompleted += i => { lock (completed) completed.Add(i); };

        var result = await service.RunAsync(_root, CancellationToken.None);

        Assert.Single(discovered);
        Assert.EndsWith("a.zip", discovered[0], StringComparison.OrdinalIgnoreCase);
        Assert.Single(completed);
        Assert.Equal(BatchUnzipStatus.Extracted, completed[0].Status);
        Assert.Equal(_root, result.RootPath);
    }

    [Fact]
    public async Task Run_ReportsSizeAndBytesWritten()
    {
        WriteZip("docs.zip", ("a.txt", Text("hello")));

        var result = await new BatchUnzipService().RunAsync(_root, CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.True(item.SizeBytes > 0);
        Assert.Equal(5, item.BytesWritten);
        Assert.Equal(5, result.TotalBytesWritten);
    }
}

