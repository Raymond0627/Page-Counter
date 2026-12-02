using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Walks a folder tree and returns the topmost folders whose entire subtree
/// contains no PDF files. A folder is never reported when one of its
/// subfolders holds a PDF, and folders that cannot be fully read (permissions,
/// disconnects, reparse points) are treated as protected so nothing is
/// suggested for deletion on incomplete information.
/// </summary>
public sealed class NoPdfFolderScanner
{
    private const int ProgressEveryFolders = 25;

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
    };

    private long _foldersScanned;
    private long _pdfFilesFound;
    private long _skippedFolders;

    /// <summary>
    /// Scans <paramref name="rootPath"/> recursively. The root itself is never
    /// returned as a candidate. Cancellation keeps the partial result.
    /// </summary>
    public NoPdfScanResult Scan(
        string rootPath,
        CancellationToken token = default,
        Action<NoPdfScanProgress>? progress = null)
    {
        _foldersScanned = 0;
        _pdfFilesFound = 0;
        _skippedFolders = 0;

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var result = new NoPdfScanResult { RootPath = root };
        var candidates = new List<NoPdfFolderItem>();
        FolderState rootState;

        try
        {
            rootState = ScanFolder(root, depth: 0, isRoot: true, candidates, token, progress);
            result.RootHasNoPdfs = !rootState.ContainsPdf;
        }
        catch (OperationCanceledException)
        {
            result.IsCancelled = true;
            result.RootHasNoPdfs = false;
        }

        result.Folders.AddRange(SelectTopmost(candidates, root));
        result.FoldersScanned = Interlocked.Read(ref _foldersScanned);
        result.PdfFilesFound = Interlocked.Read(ref _pdfFilesFound);
        result.SkippedFolders = Interlocked.Read(ref _skippedFolders);
        progress?.Invoke(new NoPdfScanProgress(result.FoldersScanned, result.PdfFilesFound));
        return result;
    }

    private FolderState ScanFolder(
        string path,
        int depth,
        bool isRoot,
        List<NoPdfFolderItem> candidates,
        CancellationToken token,
        Action<NoPdfScanProgress>? progress)
    {
        token.ThrowIfCancellationRequested();

        var state = new FolderState();
        var scanned = Interlocked.Increment(ref _foldersScanned);
        if (scanned % ProgressEveryFolders == 0)
        {
            progress?.Invoke(new NoPdfScanProgress(
                scanned,
                Interlocked.Read(ref _pdfFilesFound)));
        }

        IEnumerator<FileSystemInfo>? entries = null;
        try
        {
            entries = new DirectoryInfo(path).EnumerateFileSystemInfos("*", EnumerationOptions).GetEnumerator();

            while (true)
            {
                token.ThrowIfCancellationRequested();

                FileSystemInfo entry;
                try
                {
                    if (!entries.MoveNext())
                    {
                        break;
                    }

                    entry = entries.Current;
                }
                catch (Exception ex) when (IsEnumerationFault(ex))
                {
                    // Stop reading this folder and protect the whole branch.
                    state.IsProtected = true;
                    MarkSkipped();
                    break;
                }

                if (entry is DirectoryInfo directory)
                {
                    state.SubfolderCount++;

                    bool isReparsePoint;
                    try
                    {
                        isReparsePoint = (directory.Attributes & FileAttributes.ReparsePoint) != 0;
                    }
                    catch (Exception ex) when (IsEnumerationFault(ex))
                    {
                        isReparsePoint = true;
                    }

                    if (isReparsePoint)
                    {
                        // Never follow junctions/symlinks: deleting through one
                        // could reach outside the scanned tree.
                        state.IsProtected = true;
                        continue;
                    }

                    var child = ScanFolder(directory.FullName, depth + 1, isRoot: false, candidates, token, progress);
                    state.ContainsPdf |= child.ContainsPdf;
                    state.IsProtected |= child.IsProtected;
                    state.SubfolderCount += child.SubfolderCount;
                    state.FileCount += child.FileCount;
                    state.TotalBytes += child.TotalBytes;
                    continue;
                }

                if (IsPdf(entry.Name))
                {
                    state.ContainsPdf = true;
                    Interlocked.Increment(ref _pdfFilesFound);
                    continue;
                }

                state.FileCount++;
                try
                {
                    state.TotalBytes += ((FileInfo)entry).Length;
                }
                catch (Exception ex) when (IsEnumerationFault(ex))
                {
                    // Size is informational; the folder can still be deleted.
                }

                // The app counts PDFs inside .zip archives as documents, so a
                // folder is only safe to delete when its archives hold none.
                // An archive that cannot be read also protects the folder.
                if (IsZip(entry.Name))
                {
                    if (!TryZipContainsPdf(entry.FullName, out var zipContainsPdf))
                    {
                        state.IsProtected = true;
                    }
                    else if (zipContainsPdf)
                    {
                        state.ContainsPdf = true;
                        Interlocked.Increment(ref _pdfFilesFound);
                    }
                }
            }
        }
        catch (Exception ex) when (IsEnumerationFault(ex))
        {
            state.IsProtected = true;
            MarkSkipped();
        }
        finally
        {
            entries?.Dispose();
        }

        if (!isRoot && !state.ContainsPdf && !state.IsProtected)
        {
            candidates.Add(new NoPdfFolderItem
            {
                FullPath = path,
                Name = Path.GetFileName(path),
                Depth = depth,
                SubfolderCount = state.SubfolderCount,
                FileCount = state.FileCount,
                TotalBytes = state.TotalBytes,
            });
        }

        return state;
    }

    /// <summary>
    /// Keeps only the highest qualifying folder per branch. Nested candidates
    /// are redundant because deleting the parent removes them too.
    /// </summary>
    private static List<NoPdfFolderItem> SelectTopmost(
        List<NoPdfFolderItem> candidates,
        string rootPath)
    {
        if (candidates.Count <= 1)
        {
            return candidates;
        }

        var candidatePaths = candidates
            .Select(c => c.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var topmost = new List<NoPdfFolderItem>(candidates.Count);
        foreach (var candidate in candidates.OrderBy(c => c.Depth))
        {
            if (!HasCandidateAncestor(candidate.FullPath, rootPath, candidatePaths))
            {
                topmost.Add(candidate);
            }
        }

        return topmost;
    }

    private static bool HasCandidateAncestor(
        string folderPath,
        string rootPath,
        HashSet<string> candidatePaths)
    {
        var parent = Path.GetDirectoryName(folderPath);
        while (!string.IsNullOrEmpty(parent))
        {
            if (candidatePaths.Contains(parent))
            {
                return true;
            }

            if (string.Equals(parent, rootPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            parent = Path.GetDirectoryName(parent);
        }

        return false;
    }

    private void MarkSkipped() => Interlocked.Increment(ref _skippedFolders);

    private static bool IsPdf(string name) =>
        string.Equals(Path.GetExtension(name), ".pdf", StringComparison.OrdinalIgnoreCase);

    private static bool IsZip(string name) =>
        string.Equals(Path.GetExtension(name), ".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks the zip central directory for PDF entries only, so this stays
    /// fast even for very large archives. Returns false when the archive
    /// cannot be inspected.
    /// </summary>
    private static bool TryZipContainsPdf(string archivePath, out bool containsPdf)
    {
        containsPdf = false;
        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (IsPdf(entry.Name))
                {
                    containsPdf = true;
                    break;
                }
            }

            return true;
        }
        catch (Exception ex) when (IsEnumerationFault(ex) || ex is InvalidDataException)
        {
            return false;
        }
    }

    private static bool IsEnumerationFault(Exception ex) =>
        ex is UnauthorizedAccessException
            or IOException
            or System.Security.SecurityException
            or NotSupportedException;

    private sealed class FolderState
    {
        /// <summary>A PDF exists directly in this folder or anywhere below it.</summary>
        public bool ContainsPdf;

        /// <summary>Scanning was incomplete or a reparse point was found below.</summary>
        public bool IsProtected;

        /// <summary>Descendant folders, not counting this folder.</summary>
        public long SubfolderCount;

        /// <summary>Non-PDF files in this folder and below.</summary>
        public long FileCount;

        public long TotalBytes;
    }
}
