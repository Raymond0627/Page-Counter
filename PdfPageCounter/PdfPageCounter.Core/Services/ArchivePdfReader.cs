using System.IO.Compression;

namespace PdfPageCounter.Core.Services;

/// <summary>One PDF entry discovered inside an archive.</summary>
public readonly record struct ArchivedPdf(
    string EntryName,
    int PageCount,
    long Size,
    string? Error,
    DateTimeOffset? LastWriteTime = null);

/// <summary>
/// Reads PDF entries out of a .zip archive at its top level (no recursion into
/// nested archives) and returns a page count for each. Each entry is decoded
/// into memory so PdfPig can parse it; every failure is captured per entry (or
/// once per archive) so a single bad entry never aborts a scan.
/// </summary>
public sealed class ArchivePdfReader
{
    /// <summary>
    /// Maximum uncompressed size of a single entry that will be read into
    /// memory. Guards against zip bombs / pathologically large entries.
    /// </summary>
    public long MaxEntryBytes { get; set; } = 512L * 1024 * 1024;

    private readonly PdfPageCounterService _pageCounter;

    public ArchivePdfReader(PdfPageCounterService? pageCounter = null)
    {
        _pageCounter = pageCounter ?? new PdfPageCounterService();
    }

    /// <summary>
    /// Enumerates the PDF entries in <paramref name="archivePath"/>. A failure
    /// to open the archive itself yields a single error result; otherwise each
    /// PDF entry yields exactly one result.
    /// </summary>
    public IEnumerable<ArchivedPdf> ReadPdfs(string archivePath)
    {
        ZipArchive? archive = null;
        string? openError = null;
        try
        {
            archive = ZipFile.OpenRead(archivePath);
        }
        catch (Exception ex)
        {
            openError = DescribeArchiveError(ex);
        }

        if (archive is null)
        {
            yield return new ArchivedPdf(Path.GetFileName(archivePath), -1, 0, openError);
            yield break;
        }

        using (archive)
        {
            foreach (var entry in archive.Entries)
            {
                if (!entry.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                yield return ReadEntry(entry);
            }
        }
    }

    private ArchivedPdf ReadEntry(ZipArchiveEntry entry)
    {
        try
        {
            if (entry.Length == 0)
            {
                return new ArchivedPdf(
                    entry.FullName, -1, 0, "File is zero bytes.", entry.LastWriteTime);
            }

            if (entry.Length > MaxEntryBytes)
            {
                return new ArchivedPdf(
                    entry.FullName, -1, entry.Length,
                    "Entry is too large to read.", entry.LastWriteTime);
            }

            using var stream = entry.Open();
            using var buffer = new MemoryStream(entry.Length > int.MaxValue ? 0 : (int)entry.Length);
            stream.CopyTo(buffer);

            if (buffer.Length == 0)
            {
                return new ArchivedPdf(
                    entry.FullName, -1, 0, "File is zero bytes.", entry.LastWriteTime);
            }

            buffer.Position = 0;
            var (pages, error) = _pageCounter.TryGetPageCountFromStream(buffer, entry.FullName);
            return new ArchivedPdf(
                entry.FullName, pages, buffer.Length, error, entry.LastWriteTime);
        }
        catch (Exception ex)
        {
            return new ArchivedPdf(
                entry.FullName, -1, 0, DescribeArchiveError(ex), entry.LastWriteTime);
        }
    }

    private static string DescribeArchiveError(Exception ex) => ex switch
    {
        InvalidDataException => "Archive is corrupt or not a valid .zip file.",
        UnauthorizedAccessException => "Access denied.",
        IOException => "I/O error reading the archive.",
        _ => ex.Message ?? "Unknown error reading the archive.",
    };
}
