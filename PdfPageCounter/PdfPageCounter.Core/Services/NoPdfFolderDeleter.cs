using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Deletes folders that <see cref="NoPdfFolderScanner"/> reported as containing
/// no PDFs. Every folder is verified again immediately before deletion: if a
/// PDF appeared after the scan, the folder is skipped and left intact.
/// Reparse points are removed as links and never followed.
/// </summary>
public sealed class NoPdfFolderDeleter
{
    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
    };

    /// <summary>
    /// Deletes each folder in <paramref name="folders"/> recursively. Progress
    /// reports (completed, total) folder counts.
    /// </summary>
    public NoPdfDeleteResult Delete(
        IReadOnlyList<NoPdfFolderItem> folders,
        CancellationToken token = default,
        Action<int, int>? progress = null)
    {
        var result = new NoPdfDeleteResult();

        for (var index = 0; index < folders.Count; index++)
        {
            if (token.IsCancellationRequested)
            {
                result.IsCancelled = true;
                break;
            }

            var folder = folders[index];
            var item = new NoPdfDeleteItem { FolderPath = folder.FullPath };

            try
            {
                if (!Directory.Exists(folder.FullPath))
                {
                    item.Status = NoPdfDeleteStatus.Deleted;
                    item.Note = "Already removed.";
                    result.Items.Add(item);
                    continue;
                }

                if (ContainsPdf(folder.FullPath, token))
                {
                    item.Status = NoPdfDeleteStatus.SkippedContainsPdf;
                    item.Note = "A PDF is now inside this folder; left in place.";
                    result.Items.Add(item);
                    continue;
                }

                long filesDeleted = 0;
                long bytesDeleted = 0;
                try
                {
                    DeleteTree(folder.FullPath, token, ref filesDeleted, ref bytesDeleted);
                    item.Status = NoPdfDeleteStatus.Deleted;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    item.Status = NoPdfDeleteStatus.Failed;
                    item.Note = ex.Message;
                }

                item.FilesDeleted = filesDeleted;
                item.BytesDeleted = bytesDeleted;
                result.Items.Add(item);
            }
            catch (OperationCanceledException)
            {
                result.IsCancelled = true;
                break;
            }
            catch (Exception ex)
            {
                item.Status = NoPdfDeleteStatus.Failed;
                item.Note = ex.Message;
                result.Items.Add(item);
            }
            finally
            {
                progress?.Invoke(index + 1, folders.Count);
            }
        }

        return result;
    }

    /// <summary>
    /// Re-checks a folder for PDFs right before deleting it. Throws when the
    /// tree cannot be read, so an unverified folder is never removed.
    /// </summary>
    private static bool ContainsPdf(string folderPath, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(folderPath);

        try
        {
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var current = pending.Pop();

                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos("*", EnumerationOptions))
                {
                    if (entry is DirectoryInfo directory)
                    {
                        bool isReparsePoint;
                        try
                        {
                            isReparsePoint = (directory.Attributes & FileAttributes.ReparsePoint) != 0;
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            isReparsePoint = true;
                        }

                        if (!isReparsePoint)
                        {
                            pending.Push(directory.FullName);
                        }

                        continue;
                    }

                    if (string.Equals(Path.GetExtension(entry.Name), ".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (string.Equals(Path.GetExtension(entry.Name), ".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!TryZipContainsPdf(entry.FullName, out var zipContainsPdf))
                        {
                            throw new IOException(
                                $"Could not verify the archive '{entry.FullName}' before deleting it.");
                        }

                        if (zipContainsPdf)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new IOException($"Could not verify the folder before deleting it: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Checks the zip central directory for PDF entries only. Returns false
    /// when the archive cannot be inspected.
    /// </summary>
    private static bool TryZipContainsPdf(string archivePath, out bool containsPdf)
    {
        containsPdf = false;
        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (string.Equals(Path.GetExtension(entry.Name), ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    containsPdf = true;
                    break;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException
                                       or IOException
                                       or System.Security.SecurityException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes a folder tree bottom-up, clearing the read-only flag on files so
    /// the delete does not stop on archived or copied documents. Counts what
    /// was actually removed, even when the folder only deletes partially.
    /// </summary>
    private static void DeleteTree(
        string folderPath,
        CancellationToken token,
        ref long filesDeleted,
        ref long bytesDeleted)
    {
        // Copied backup trees often keep the read-only flag on directories;
        // Windows refuses to remove those with "Access to the path is denied."
        ClearReadOnlyDirectory(folderPath);

        var entries = new DirectoryInfo(folderPath)
            .EnumerateFileSystemInfos("*", EnumerationOptions)
            .ToArray();

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();

            if (entry is DirectoryInfo directory)
            {
                bool isReparsePoint;
                try
                {
                    isReparsePoint = (directory.Attributes & FileAttributes.ReparsePoint) != 0;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    isReparsePoint = true;
                }

                if (isReparsePoint)
                {
                    // Remove the link itself, never the target tree.
                    ClearReadOnlyDirectory(directory.FullName);
                    Directory.Delete(directory.FullName, recursive: false);
                    continue;
                }

                DeleteTree(directory.FullName, token, ref filesDeleted, ref bytesDeleted);
                continue;
            }

            var file = (FileInfo)entry;
            long length = 0;
            try
            {
                length = file.Length;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Length is only used for reporting.
            }

            try
            {
                if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    file.Attributes &= ~FileAttributes.ReadOnly;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // File.Delete below reports the real failure.
            }

            File.Delete(file.FullName);
            filesDeleted++;
            bytesDeleted += length;
        }

        Directory.Delete(folderPath, recursive: false);
    }

    /// <summary>
    /// Clears the read-only flag on a directory. Windows refuses to remove a
    /// read-only directory even when it is empty. Attribute failures are left
    /// for the delete call to report with a more useful message.
    /// </summary>
    private static void ClearReadOnlyDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Directory.Delete reports the real failure.
        }
    }
}
