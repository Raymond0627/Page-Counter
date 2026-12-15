using System.Collections.Concurrent;
using System.Threading.Channels;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Discovers a folder tree and counts PDF pages using a producer-consumer
/// pipeline. Directories are walked iteratively (explicit stack, no recursion)
/// so pathologically deep trees cannot overflow the stack. Discovered paths
/// flow through a bounded Channel into a pool of consumer tasks that open each
/// PDF, with all exceptions caught at the file level.
/// </summary>
public sealed class FolderScanner
{
    private const int DefaultChannelCapacity = 8192;

    private readonly PdfPageCounterService _pageCounter;
    private readonly DuplicateDetector _duplicateDetector;
    private readonly ArchivePdfReader _archiveReader;
    private readonly int _channelCapacity;
    private readonly IDirectoryLister _lister;
    private long _excelCount;

    // Emitted as files are processed, so the UI can update incrementally.
    public event Action<PdfFileRecord>? FileProcessed;

    // Emitted when a folder could not be enumerated (permissions, disconnects).
    public event Action<string, string>? FolderSkipped;

    // Periodic progress: (processed, discovered) file counts.
    public event Action<long, long>? Progress;

    // Emitted once per Excel file discovered, so the UI can count live.
    public event Action? ExcelFound;

    public int LocalParallelism { get; set; } = Environment.ProcessorCount * 2;

    public int NetworkParallelism { get; set; } = 4;

    /// <summary>Excel files (.xlsx/.xls/.xlsm) seen during the most recent scan.</summary>
    public long ExcelFileCount { get; private set; }

    public FolderScanner(
        PdfPageCounterService pageCounter,
        DuplicateDetector duplicateDetector,
        int channelCapacity = DefaultChannelCapacity,
        IDirectoryLister? lister = null,
        ArchivePdfReader? archiveReader = null)
    {
        _pageCounter = pageCounter;
        _duplicateDetector = duplicateDetector;
        _archiveReader = archiveReader ?? new ArchivePdfReader(pageCounter);
        _channelCapacity = Math.Max(16, channelCapacity);
        _lister = lister ?? new FileSystemDirectoryLister();
    }

    /// <summary>
    /// Scans <paramref name="rootPath"/> recursively, counting PDF pages and
    /// assembling the folder tree. Cancellation propagates through discovery,
    /// processing, and aggregation; partial results are retained.
    /// </summary>
    public async Task<FolderNode> ScanAsync(string rootPath, CancellationToken token)
    {
        var isNetwork = NetworkPathValidator.IsNetworkPath(rootPath);
        var parallelism = Math.Max(1, isNetwork ? NetworkParallelism : LocalParallelism);

        ExcelFileCount = 0;

        var normalizedRoot = rootPath.TrimEnd('\\');
        var root = new FolderNode(Path.GetFileName(normalizedRoot), normalizedRoot);
        var folderByPath = new ConcurrentDictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase);
        folderByPath.TryAdd(normalizedRoot, root);

        var fileCount = new ProgressCounter();

        var fileChannel = Channel.CreateBounded<ScanItem>(new BoundedChannelOptions(_channelCapacity)
        {
            SingleWriter = false,
            SingleReader = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });

        var producer = Task.Run(() => DiscoverAsync(rootPath, folderByPath, fileChannel.Writer, fileCount, token), token);
        var consumers = Enumerable.Range(0, parallelism)
            .Select(_ => Task.Run(() => ConsumeAsync(fileChannel.Reader, folderByPath, fileCount, token), token))
            .ToArray();

        void HandleFile(PdfFileRecord record)
        {
            fileCount.ProcessedIncrement();
            AttachToFolder(record, folderByPath);

            if (!record.IsError)
            {
                _duplicateDetector.Add(record);
            }

            FileProcessed?.Invoke(record);
            Progress?.Invoke(fileCount.Processed, fileCount.Discovered);
        }

        try
        {
            await producer.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled during discovery — fall through and drain remaining items.
        }
        catch (Exception)
        {
            // Producer exceptions (e.g. IO faults) shouldn't hang consumers:
            // complete the channel and drain what was already enqueued.
        }
        finally
        {
            fileChannel.Writer.TryComplete();
        }

        // Drain the remaining channel; consumers tolerate cancellation silently.
        try
        {
            await Task.WhenAll(consumers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Consumers were cancelled too — that's expected when the scan was cancelled.
        }

        if (!token.IsCancellationRequested)
        {
            _duplicateDetector.Resolve();
        }

        RecomputeAll(root);

        ExcelFileCount = Interlocked.Read(ref _excelCount);
        Progress?.Invoke(fileCount.Processed, fileCount.Discovered);
        return root;

        // Local functions ---------------------------------------------------

        async Task DiscoverAsync(
            string startPath,
            ConcurrentDictionary<string, FolderNode> folderMap,
            ChannelWriter<ScanItem> writer,
            ProgressCounter counter,
            CancellationToken ct)
        {
            // Iterative walk (explicit stack, no recursion) so pathologically
            // deep trees cannot overflow the stack. A visited set and a
            // reparse-point skip keep junctions/symlinks from looping forever.
            var stack = new Stack<string>();
            stack.Push(startPath);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // The isolation folder (<root>\duplicates) is intentionally excluded
            // so isolated copies are never re-counted or re-flagged on a rescan.
            var excludedPath = startPath.TrimEnd('\\') + "\\duplicates";

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                var key = dir.TrimEnd('\\');

                if (!visited.Add(key))
                {
                    continue;
                }

                DirectoryListing listing;
                try
                {
                    // Materialized listing: an enumeration fault is raised here,
                    // inside the try, so one bad folder is skipped instead of
                    // aborting the whole discovery pass.
                    listing = _lister.List(dir);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException
                    or System.Security.SecurityException or PathTooLongException)
                {
                    FolderSkipped?.Invoke(dir, DescribeFolderError(ex));
                    continue;
                }

                foreach (var sub in listing.Directories)
                {
                    ct.ThrowIfCancellationRequested();

                    if (IsReparsePoint(sub))
                    {
                        FolderSkipped?.Invoke(sub, "Skipped reparse point (junction/symlink).");
                        continue;
                    }

                    var subKey = sub.TrimEnd('\\');
                    if (string.Equals(subKey, excludedPath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var node = new FolderNode(Path.GetFileName(sub), subKey);
                    if (folderMap.TryAdd(subKey, node))
                    {
                        if (folderMap.TryGetValue(key, out var parent))
                        {
                            lock (parent.Children)
                            {
                                parent.Children.Add(node);
                            }
                        }
                        stack.Push(sub);
                    }
                }

                foreach (var file in listing.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(file);
                    if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        counter.DiscoveredIncrement();
                        await writer.WriteAsync(new ScanItem(file, IsArchive: false), ct).ConfigureAwait(false);
                    }
                    else if (string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        counter.DiscoveredIncrement();
                        await writer.WriteAsync(new ScanItem(file, IsArchive: true), ct).ConfigureAwait(false);
                    }
                    else if (IsExcelExtension(ext))
                    {
                        // Excel files are counted, not parsed: one file = one count.
                        Interlocked.Increment(ref _excelCount);
                        ExcelFound?.Invoke();
                        if (folderMap.TryGetValue(key, out var excelFolder))
                        {
                            lock (excelFolder)
                            {
                                excelFolder.OwnExcelFileCount++;
                            }
                        }
                    }                }
            }
        }

        async Task ConsumeAsync(
            ChannelReader<ScanItem> reader,
            ConcurrentDictionary<string, FolderNode> folderMap,
            ProgressCounter counter,
            CancellationToken ct)
        {
            await foreach (var item in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (item.IsArchive)
                {
                    foreach (var record in ProcessArchive(item.Path))
                    {
                        HandleFile(record);
                    }
                }
                else
                {
                    HandleFile(ProcessFile(item.Path));
                }
            }
        }
    }

    private static bool IsExcelExtension(string ext) =>
        string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ext, ".xlsm", StringComparison.OrdinalIgnoreCase);

    private static void AttachToFolder(PdfFileRecord record, ConcurrentDictionary<string, FolderNode> folderByPath)
    {
        // Zipped PDFs live in the folder that holds their archive; loose PDFs in
        // their own containing folder.
        var sourcePath = record.SourceArchive ?? record.FullPath;
        var parentKey = (Path.GetDirectoryName(sourcePath) ?? string.Empty).TrimEnd('\\');
        if (parentKey.Length > 0 && folderByPath.TryGetValue(parentKey, out var folder))
        {
            lock (folder.Files)
            {
                folder.Files.Add(record);
            }
        }
    }

    private PdfFileRecord ProcessFile(string file)
    {
        var record = new PdfFileRecord
        {
            Name = Path.GetFileName(file),
            FullPath = file,
        };

        var (pageCount, size, modifiedUtc, error) = _pageCounter.TryGetPageCountWithMetadata(file);
        record.Size = Math.Max(0, size);
        record.ModifiedUtc = modifiedUtc;

        if (pageCount >= 0)
        {
            record.PageCount = pageCount;
            record.IsError = false;
        }
        else
        {
            record.IsError = true;
            record.ErrorMessage = error ?? "Unknown error.";
        }

        return record;
    }

    /// <summary>
    /// Expands a .zip archive into one <see cref="PdfFileRecord"/> per PDF entry.
    /// Entries are attached to the folder that holds the archive, so zipped PDFs
    /// count toward that folder's file/page totals. A single error record is
    /// emitted when the archive itself cannot be opened.
    /// </summary>
    private IEnumerable<PdfFileRecord> ProcessArchive(string archivePath)
    {
        // Zip entries normally carry their own timestamp. If an entry does not,
        // fall back to the archive file's Date modified.
        var archiveModifiedUtc = TryGetLastWriteTimeUtc(archivePath);

        foreach (var pdf in _archiveReader.ReadPdfs(archivePath))
        {
            var record = new PdfFileRecord
            {
                Name = Path.GetFileName(pdf.EntryName),
                // Synthetic path keeps entries unique and visibly tied to the archive.
                FullPath = archivePath + " > " + pdf.EntryName,
                SourceArchive = archivePath,
                Size = Math.Max(0, pdf.Size),
                ModifiedUtc = pdf.LastWriteTime?.UtcDateTime ?? archiveModifiedUtc,
            };

            if (pdf.PageCount >= 0)
            {
                record.PageCount = pdf.PageCount;
                record.IsError = false;
            }
            else
            {
                record.IsError = true;
                record.ErrorMessage = pdf.Error ?? "Unknown error.";
            }

            yield return record;
        }
    }

    private static DateTime? TryGetLastWriteTimeUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Work item flowing through the scan channel.</summary>
    private readonly record struct ScanItem(string Path, bool IsArchive);

    private static void RecomputeAll(FolderNode root)
    {
        // Post-order iterative traversal so children are aggregated before parents.
        var order = new List<FolderNode>();
        var stack = new Stack<FolderNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            order.Add(node);
            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }

        for (int i = order.Count - 1; i >= 0; i--)
        {
            order[i].RecalculateAll();
        }
    }

    private static string DescribeFolderError(Exception ex)
    {
        return ex switch
        {
            UnauthorizedAccessException => "Access denied.",
            System.Security.SecurityException => "Security error.",
            PathTooLongException => "Path is too long to enumerate.",
            IOException ioEx => $"I/O error: {ioEx.Message}",
            _ => ex.Message ?? "Error enumerating folder.",
        };
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            // Fail closed: if attributes cannot be read we cannot rule out a
            // junction/symlink, so treat the directory as a reparse point and
            // skip it rather than risk an unbounded traversal.
            return true;
        }
    }

    private sealed class ProgressCounter
    {
        private long _processed;
        private long _discovered;

        public long Processed => Interlocked.Read(ref _processed);

        public long Discovered => Interlocked.Read(ref _discovered);

        public void ProcessedIncrement() => Interlocked.Increment(ref _processed);

        public void DiscoveredIncrement() => Interlocked.Increment(ref _discovered);
    }
}
