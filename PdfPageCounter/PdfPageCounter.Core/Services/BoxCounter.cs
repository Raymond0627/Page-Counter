using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Counts PDF files and pages per "box number" folder. A box folder is any
/// directory whose name matches "box" + optional separator + a number
/// (case-insensitive), e.g. "Box 145", "box145", "BOX-145b", "Box 145 (2021)" —
/// all resolve to Box 145. Every PDF under a box folder (including deep
/// subfolders) counts toward that box; when boxes are nested, the nearest
/// (innermost) box wins. Same box number under different parents aggregates.
/// Directories are walked in parallel; page counts come from the shared
/// <see cref="PdfPageCounterService"/> (which caches results for repeat scans).
/// </summary>
public sealed class BoxCounter
{
    private static readonly Regex BoxRegex =
        new(@"^\s*box[\s_\-]*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A "folder number" is digits with at least one dot, e.g. 013.01.03.
    private static readonly Regex FolderNumberRegex =
        new(@"^\d+(\.\d+)+$", RegexOptions.Compiled);

    private readonly IDirectoryLister _lister;
    private readonly PdfPageCounterService _pageCounter;
    private readonly ArchivePdfReader _archiveReader;

    public BoxCounter(PdfPageCounterService? pageCounter = null, IDirectoryLister? lister = null,
        ArchivePdfReader? archiveReader = null)
    {
        _pageCounter = pageCounter ?? new PdfPageCounterService();
        _lister = lister ?? new FileSystemDirectoryLister();
        _archiveReader = archiveReader ?? new ArchivePdfReader(_pageCounter);
    }

    public int LocalParallelism { get; set; } = Environment.ProcessorCount * 2;

    public int NetworkParallelism { get; set; } = 4;

    /// <summary>Periodic progress: (filesFound, directoriesProcessed).</summary>
    public event Action<long, long>? Progress;

    /// <summary>Emitted when a folder could not be listed.</summary>
    public event Action<string, string>? FolderSkipped;

    /// <summary>
    /// Parses a folder name into a box number, or null when it is not a box
    /// folder. Trailing text is ignored ("Box 145a" and "Box 145 (2021)" are 145).
    /// </summary>
    public static int? TryParseBoxNumber(string? folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return null;
        }

        var match = BoxRegex.Match(folderName);
        if (!match.Success)
        {
            return null;
        }

        return int.TryParse(match.Groups[1].Value, out var number) ? number : null;
    }

    public static string FormatLabel(int boxNumber) => $"Box {boxNumber}";

    /// <summary>True when a folder name is a dotted folder number, e.g. "013.01.03".</summary>
    public static bool IsFolderNumber(string? folderName) =>
        !string.IsNullOrEmpty(folderName) && FolderNumberRegex.IsMatch(folderName);

    private static bool IsExcelExtension(string ext) =>
        string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ext, ".xlsm", StringComparison.OrdinalIgnoreCase);

    public async Task<BoxScanResult> ScanAsync(string rootPath, CancellationToken token)
    {
        var normalizedRoot = rootPath.TrimEnd('\\');
        var isNetwork = NetworkPathValidator.IsNetworkPath(rootPath);
        var parallelism = Math.Max(1, isNetwork ? NetworkParallelism : LocalParallelism);
        var excluded = normalizedRoot + "\\duplicates";

        var result = new BoxScanResult { RootPath = normalizedRoot };
        var boxTotals = new ConcurrentDictionary<int, (long Files, long Pages)>();
        // Folder numbers per box, each with its own file/page totals.
        var boxFolderStats = new ConcurrentDictionary<int, ConcurrentDictionary<string, (long Files, long Pages)>>();
        // Unboxed files per containing folder (folder number or relative path).
        var unboxedFolders = new ConcurrentDictionary<string, (long Files, long Pages)>(StringComparer.OrdinalIgnoreCase);
        // Excel file counts per box (not counted as PDFs).
        var boxExcel = new ConcurrentDictionary<int, long>();
        long unboxedFiles = 0;
        long unboxedPages = 0;
        long totalFiles = 0;
        long totalPages = 0;
        long totalExcel = 0;
        long dirs = 0;

        // Single work queue: directories expand into child directories and PDF
        // file items; file items are page-counted. One outstanding counter keeps
        // workers running until every discovered file has been processed.
        var channel = Channel.CreateUnbounded<(string Path, bool IsDirectory, int? Box, string? Folder)>(
            new UnboundedChannelOptions { SingleWriter = false, SingleReader = false });

        long outstanding = 0;
        void Enqueue(string path, bool isDirectory, int? box, string? folder)
        {
            Interlocked.Increment(ref outstanding);
            channel.Writer.TryWrite((path, isDirectory, box, folder));
        }

        void ProcessDirectory(string dir, int? box, string? folder)
        {
            DirectoryListing listing;
            try
            {
                listing = _lister.List(dir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException
                or System.Security.SecurityException or PathTooLongException)
            {
                FolderSkipped?.Invoke(dir, ex.Message);
                return;
            }

            foreach (var sub in listing.Directories)
            {
                if (IsReparsePoint(sub))
                {
                    continue;
                }

                var subKey = sub.TrimEnd('\\');
                if (string.Equals(subKey, excluded, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileName(sub);
                var childBox = TryParseBoxNumber(name) ?? box;
                var childFolder = childBox == box ? folder : null;

                if (box.HasValue && IsFolderNumber(name))
                {
                    // Register the folder number under its box (even if empty),
                    // and make it the owning folder for its subtree.
                    boxFolderStats.GetOrAdd(box.Value,
                        _ => new ConcurrentDictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase))
                        .TryAdd(name, (0, 0));
                    childFolder = name;
                }

                Enqueue(sub, true, childBox, childFolder);
            }

            foreach (var file in listing.Files)
            {
                var ext = Path.GetExtension(file);
                if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    Enqueue(file, false, box, folder);
                }
                else if (IsExcelExtension(ext))
                {
                    // Excel files are counted, not parsed: one file = one count.
                    Interlocked.Increment(ref totalExcel);
                    if (box.HasValue)
                    {
                        boxExcel.AddOrUpdate(box.Value, 1L, (_, c) => c + 1);
                    }
                }
            }

            Interlocked.Increment(ref dirs);
            Progress?.Invoke(Interlocked.Read(ref totalFiles), Interlocked.Read(ref dirs));
        }

        void ProcessFile(string file, int? box, string? folder)
        {
            if (string.Equals(Path.GetExtension(file), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                // Count each PDF entry inside the archive as an individual file.
                foreach (var pdf in _archiveReader.ReadPdfs(file))
                {
                    CountPdf(file, box, folder, (long)Math.Max(0, pdf.PageCount));
                }
                return;
            }

            var (pages, _, _) = _pageCounter.TryGetPageCountWithSize(file);
            CountPdf(file, box, folder, (long)Math.Max(0, pages));
        }

        void CountPdf(string sourceFile, int? box, string? folder, long pageCount)
        {
            if (box.HasValue)
            {
                boxTotals.AddOrUpdate(box.Value, (1L, pageCount),
                    (_, current) => (current.Files + 1, current.Pages + pageCount));

                if (folder is not null)
                {
                    var stats = boxFolderStats.GetOrAdd(box.Value,
                        _ => new ConcurrentDictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase));
                    stats.AddOrUpdate(folder, (1L, pageCount),
                        (_, current) => (current.Files + 1, current.Pages + pageCount));
                }
            }
            else
            {
                Interlocked.Increment(ref unboxedFiles);
                Interlocked.Add(ref unboxedPages, pageCount);

                // Track the unboxed file's containing folder. When that folder is
                // itself a folder number, show just the number (e.g. "033.02.04");
                // otherwise show its path relative to the scan root.
                string key;
                var parentDir = Path.GetDirectoryName(sourceFile);
                if (string.IsNullOrEmpty(parentDir))
                {
                    key = "(root)";
                }
                else
                {
                    var folderName = Path.GetFileName(parentDir);
                    if (IsFolderNumber(folderName) && !string.Equals(parentDir, normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        key = folderName;
                    }
                    else
                    {
                        key = Path.GetRelativePath(normalizedRoot, parentDir);
                        if (string.IsNullOrEmpty(key) || key == ".")
                        {
                            key = "(root)";
                        }
                    }
                }
                unboxedFolders.AddOrUpdate(key, (1L, pageCount),
                    (_, current) => (current.Files + 1, current.Pages + pageCount));
            }

            Interlocked.Increment(ref totalFiles);
            Interlocked.Add(ref totalPages, pageCount);
            Progress?.Invoke(Interlocked.Read(ref totalFiles), Interlocked.Read(ref dirs));
        }

        Enqueue(normalizedRoot, true, TryParseBoxNumber(Path.GetFileName(normalizedRoot)), null);

        var workers = Enumerable.Range(0, parallelism).Select(_ => Task.Run(async () =>
        {
            while (await channel.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out var item))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (item.IsDirectory)
                        {
                            ProcessDirectory(item.Path, item.Box, item.Folder);
                        }
                        else
                        {
                            ProcessFile(item.Path, item.Box, item.Folder);
                        }
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref outstanding) == 0)
                        {
                            channel.Writer.TryComplete();
                        }
                    }
                }
            }
        }, token)).ToArray();

        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled: return whatever has been counted so far.
        }

        // A box may hold only Excel files, so build rows from the union of boxes
        // that had PDFs and boxes that had Excel files.
        var boxNumbers = new SortedSet<int>(boxTotals.Keys);
        foreach (var b in boxExcel.Keys)
        {
            boxNumbers.Add(b);
        }

        foreach (var boxNumber in boxNumbers)
        {
            boxTotals.TryGetValue(boxNumber, out var totals);
            var box = new BoxCount
            {
                BoxNumber = boxNumber,
                Label = FormatLabel(boxNumber),
                FileCount = totals.Files,
                PageCount = totals.Pages,
                ExcelFileCount = boxExcel.TryGetValue(boxNumber, out var excel) ? excel : 0,
            };

            if (boxFolderStats.TryGetValue(boxNumber, out var stats))
            {
                foreach (var entry in stats.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
                {
                    box.Folders.Add(new FolderEntry
                    {
                        Text = entry.Key,
                        FileCount = entry.Value.Files,
                        PageCount = entry.Value.Pages,
                    });
                }
            }

            result.Boxes.Add(box);
        }

        foreach (var kvp in unboxedFolders.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            result.UnboxedFolders.Add(new FolderEntry
            {
                Text = kvp.Key,
                FileCount = kvp.Value.Files,
                PageCount = kvp.Value.Pages,
            });
        }

        result.UnboxedFileCount = Interlocked.Read(ref unboxedFiles);
        result.UnboxedPageCount = Interlocked.Read(ref unboxedPages);
        result.TotalFiles = Interlocked.Read(ref totalFiles);
        result.TotalPages = Interlocked.Read(ref totalPages);
        result.ExcelFileCount = Interlocked.Read(ref totalExcel);

        Progress?.Invoke(result.TotalFiles, Interlocked.Read(ref dirs));
        return result;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true; // fail closed
        }
    }
}