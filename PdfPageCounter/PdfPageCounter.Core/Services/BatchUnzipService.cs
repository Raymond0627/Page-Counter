using System.Buffers;
using System.IO.Compression;
using System.Threading.Channels;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Walks a folder tree, extracts every .zip into a uniquely named folder beside
/// it, and deletes the original zip after a fully successful extraction.
/// Extracted archives are scanned for nested zips, which are processed too.
/// Extraction is staged in a hidden temp folder and moved into place only once
/// every entry succeeded, so an interrupted archive never leaves partial output.
/// </summary>
public sealed class BatchUnzipService
{
    private const int CopyBufferSize = 81920;

    /// <summary>Emitted once per zip discovered (including nested ones).</summary>
    public event Action<string>? ZipDiscovered;

    /// <summary>Emitted once per processed zip, from a worker thread.</summary>
    public event Action<BatchUnzipItem>? ItemCompleted;

    /// <summary>Emitted when a folder could not be enumerated.</summary>
    public event Action<string, string>? FolderSkipped;

    /// <summary>Periodic progress: (zips found, zips completed).</summary>
    public event Action<int, int>? Progress;

    public IDirectoryLister Lister { get; set; } = new FileSystemDirectoryLister();

    public async Task<BatchUnzipResult> RunAsync(
        string rootPath,
        CancellationToken token = default,
        BatchUnzipOptions? options = null)
    {
        options ??= new BatchUnzipOptions();

        var normalizedRoot = rootPath.TrimEnd('\\');
        var isNetwork = NetworkPathValidator.IsNetworkPath(rootPath);
        var parallelism = Math.Max(1, isNetwork ? options.NetworkParallelism : options.LocalParallelism);

        var result = new BatchUnzipResult { RootPath = normalizedRoot };
        var items = new List<BatchUnzipItem>();
        var seenZips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        long outstanding = 0;
        int found = 0;
        int completed = 0;

        var channel = Channel.CreateUnbounded<(string Path, int Depth)>(new UnboundedChannelOptions
        {
            SingleWriter = false,
            SingleReader = false,
        });

        void Enqueue(string zipPath, int depth)
        {
            lock (seenZips)
            {
                if (!seenZips.Add(zipPath))
                {
                    return;
                }
            }

            Interlocked.Increment(ref outstanding);
            Interlocked.Increment(ref found);
            ZipDiscovered?.Invoke(zipPath);
            Progress?.Invoke(Volatile.Read(ref found), Volatile.Read(ref completed));
            channel.Writer.TryWrite((zipPath, depth));
        }

        void Record(BatchUnzipItem item)
        {
            lock (items)
            {
                items.Add(item);
            }

            Interlocked.Increment(ref completed);
            ItemCompleted?.Invoke(item);
            Progress?.Invoke(Volatile.Read(ref found), Volatile.Read(ref completed));
        }

        // Phase 1: discover every zip in the tree up front. Keeping discovery
        // separate from extraction means folders created by extraction can never
        // be re-walked and the same archive discovered twice.
        try
        {
            DiscoverTree(normalizedRoot, Enqueue, token);
        }
        catch (OperationCanceledException)
        {
            // Cancelled while walking; nothing has been extracted yet.
        }

        if (!token.IsCancellationRequested)
        {
            if (Interlocked.Read(ref outstanding) == 0)
            {
                channel.Writer.TryComplete();
            }

            var workers = Enumerable.Range(0, parallelism).Select(_ => Task.Run(async () =>
            {
                while (await channel.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (channel.Reader.TryRead(out var work))
                    {
                        if (token.IsCancellationRequested)
                        {
                            break;
                        }

                        try
                        {
                            if (work.Depth > options.MaxNestedDepth)
                            {
                                Record(new BatchUnzipItem
                                {
                                    ZipPath = work.Path,
                                    ZipName = Path.GetFileName(work.Path),
                                    SizeBytes = GetSizeOrZero(work.Path),
                                    Depth = work.Depth,
                                    Status = BatchUnzipStatus.Skipped,
                                    Error = $"Nested deeper than {options.MaxNestedDepth} level(s).",
                                });
                            }
                            else
                            {
                                var item = Extract(work.Path, work.Depth, options, token);
                                Record(item);

                                if (options.RecurseIntoExtractedZips
                                    && item.Status is BatchUnzipStatus.Extracted or BatchUnzipStatus.ExtractedZipKept
                                    && item.OutputFolder is not null)
                                {
                                    try
                                    {
                                        DiscoverZipsUnder(item.OutputFolder, work.Depth + 1, Enqueue, token);
                                    }
                                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                                    {
                                        throw;
                                    }
                                    catch
                                    {
                                        // Best effort: an unreadable extracted folder leaves
                                        // any nested zips in place, which is safe.
                                    }
                                }
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            // Stop quietly; per-archive cleanup already ran.
                        }
                        catch (Exception ex)
                        {
                            Record(new BatchUnzipItem
                            {
                                ZipPath = work.Path,
                                ZipName = Path.GetFileName(work.Path),
                                SizeBytes = GetSizeOrZero(work.Path),
                                Depth = work.Depth,
                                Status = BatchUnzipStatus.Failed,
                                Error = DescribeError(ex),
                            });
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
                // Cancellation is reported through the result flag.
            }
        }
        else
        {
            channel.Writer.TryComplete();
        }

        result.IsCancelled = token.IsCancellationRequested;
        lock (items)
        {
            result.Items.AddRange(items);
        }
        return result;
    }

    // ---------------- Discovery ----------------

    private void DiscoverTree(string rootPath, Action<string, int> enqueue, CancellationToken token)
    {
        var stack = new Stack<string>();
        stack.Push(rootPath);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            if (!visited.Add(dir.TrimEnd('\\')))
            {
                continue;
            }

            DirectoryListing listing;
            try
            {
                listing = Lister.List(dir);
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                FolderSkipped?.Invoke(dir, DescribeFolderError(ex));
                continue;
            }

            foreach (var sub in listing.Directories)
            {
                if (IsReparsePoint(sub) || IsStagingFolder(Path.GetFileName(sub)))
                {
                    continue;
                }

                stack.Push(sub);
            }

            foreach (var file in listing.Files)
            {
                if (IsZip(file))
                {
                    enqueue(file, 0);
                }
            }
        }
    }

    private void DiscoverZipsUnder(string directory, int depth, Action<string, int> enqueue, CancellationToken token)
    {
        var stack = new Stack<string>();
        stack.Push(directory);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            if (!visited.Add(dir.TrimEnd('\\')))
            {
                continue;
            }

            DirectoryListing listing;
            try
            {
                listing = Lister.List(dir);
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                FolderSkipped?.Invoke(dir, DescribeFolderError(ex));
                continue;
            }

            foreach (var sub in listing.Directories)
            {
                if (IsReparsePoint(sub) || IsStagingFolder(Path.GetFileName(sub)))
                {
                    continue;
                }

                stack.Push(sub);
            }

            foreach (var file in listing.Files)
            {
                if (IsZip(file))
                {
                    enqueue(file, depth);
                }
            }
        }
    }

    // ---------------- Extraction ----------------

    private static BatchUnzipItem Extract(
        string zipPath,
        int depth,
        BatchUnzipOptions options,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var item = new BatchUnzipItem
        {
            ZipPath = zipPath,
            ZipName = Path.GetFileName(zipPath),
            SizeBytes = GetSizeOrZero(zipPath),
            Depth = depth,
        };

        var parentDir = Path.GetDirectoryName(zipPath);
        if (string.IsNullOrEmpty(parentDir))
        {
            parentDir = ".";
        }

        var baseName = Path.GetFileNameWithoutExtension(zipPath);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "unzipped";
        }

        var stagingDir = Path.Combine(parentDir, $".{baseName}.unzipping-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(stagingDir);

            var fileCount = 0;
            long bytesWritten = 0;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                if (archive.Entries.Count > options.MaxEntriesPerArchive)
                {
                    throw new InvalidDataException(
                        $"Archive contains more than {options.MaxEntriesPerArchive:N0} entries.");
                }

                var stagingFull = Path.GetFullPath(stagingDir) + Path.DirectorySeparatorChar;
                var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();

                    var target = ResolveEntryPath(stagingDir, entry.FullName);
                    if (!target.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"Entry '{entry.FullName}' escapes the destination folder.");
                    }

                    if (!seenTargets.Add(target))
                    {
                        throw new InvalidDataException($"Archive has duplicate entry '{entry.FullName}'.");
                    }

                    if (entry.Name.Length == 0)
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }

                    var targetDir = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(targetDir))
                    {
                        Directory.CreateDirectory(targetDir);
                    }

                    var remaining = options.MaxTotalUncompressedBytesPerArchive - bytesWritten;
                    if (remaining <= 0)
                    {
                        throw new InvalidDataException("Archive exceeds the maximum uncompressed size.");
                    }

                    using var input = entry.Open();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    bytesWritten += CopyWithLimit(input, output, remaining, token);
                    fileCount++;
                }
            }

            var outputFolder = MoveToUniqueFolder(stagingDir, parentDir, baseName);

            item.OutputFolder = outputFolder;
            item.FileCount = fileCount;
            item.BytesWritten = bytesWritten;

            if (options.DeleteOriginalOnSuccess)
            {
                try
                {
                    File.Delete(zipPath);
                    item.Status = BatchUnzipStatus.Extracted;
                }
                catch (Exception ex)
                {
                    item.Status = BatchUnzipStatus.ExtractedZipKept;
                    item.Error = $"Extracted, but the zip could not be deleted: {ex.Message}";
                }
            }
            else
            {
                item.Status = BatchUnzipStatus.Extracted;
            }
        }
        catch (OperationCanceledException)
        {
            item.Status = BatchUnzipStatus.Cancelled;
            item.Error = "Cancelled.";
        }
        catch (Exception ex)
        {
            item.Status = BatchUnzipStatus.Failed;
            item.Error = DescribeError(ex);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }

        return item;
    }

    /// <summary>
    /// Moves the finished staging folder to the first free name: "name", then
    /// "name (1)", "name (2)", ... Never overwrites an existing folder or file.
    /// </summary>
    private static string MoveToUniqueFolder(string stagingDir, string parentDir, string baseName)
    {
        for (int i = 0; i < 10_000; i++)
        {
            var name = i == 0 ? baseName : $"{baseName} ({i})";
            var candidate = Path.Combine(parentDir, name);

            if (Directory.Exists(candidate) || File.Exists(candidate))
            {
                continue;
            }

            try
            {
                Directory.Move(stagingDir, candidate);
                return candidate;
            }
            catch (IOException) when (Directory.Exists(candidate) || File.Exists(candidate))
            {
                // Another writer claimed this name first; try the next one.
            }
        }

        throw new IOException("Could not allocate a unique output folder name.");
    }

    private static string ResolveEntryPath(string stagingDir, string entryName)
    {
        var normalized = entryName
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        if (Path.IsPathRooted(normalized))
        {
            throw new InvalidDataException($"Entry '{entryName}' uses an absolute path.");
        }

        return Path.GetFullPath(Path.Combine(stagingDir, normalized));
    }

    private static long CopyWithLimit(Stream input, Stream output, long maxBytes, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        long total = 0;
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidDataException("Archive exceeds the maximum uncompressed size.");
                }
                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return total;
    }

    // ---------------- Helpers ----------------

    private static bool IsZip(string path) =>
        string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsStagingFolder(string name) =>
        name.StartsWith(".", StringComparison.Ordinal) &&
        name.Contains(".unzipping-", StringComparison.Ordinal);

    private static long GetSizeOrZero(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best effort: a leftover staging folder is ignored by future scans.
        }
    }

    private static bool IsFolderError(Exception ex) =>
        ex is UnauthorizedAccessException or IOException
            or System.Security.SecurityException or PathTooLongException;

    private static string DescribeFolderError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Access denied.",
        System.Security.SecurityException => "Security error.",
        PathTooLongException => "Path is too long to enumerate.",
        IOException ioEx => $"I/O error: {ioEx.Message}",
        _ => ex.Message ?? "Error enumerating folder.",
    };

    private static string DescribeError(Exception ex) => ex switch
    {
        InvalidDataException => ex.Message,
        UnauthorizedAccessException => "Access denied.",
        PathTooLongException => "Path is too long.",
        IOException ioEx => ioEx.Message,
        _ => ex.Message ?? "Unknown error extracting the archive.",
    };

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            // Fail closed: if attributes cannot be read, do not risk traversing it.
            return true;
        }
    }
}
