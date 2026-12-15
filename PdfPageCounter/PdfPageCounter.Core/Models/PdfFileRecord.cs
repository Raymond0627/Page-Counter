namespace PdfPageCounter.Core.Models;

public sealed class PdfFileRecord
{
    public string Name { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    /// <summary>
    /// Full path of the .zip archive this PDF was read from, or null when the
    /// PDF is a loose file on disk. Lets the UI show where a zipped PDF lives.
    /// </summary>
    public string? SourceArchive { get; set; }

    public int PageCount { get; set; }

    /// <summary>File size in bytes; used with name+page count to match duplicates.</summary>
    public long Size { get; set; }

    /// <summary>
    /// Windows "Date modified" captured at scan time. Stored in UTC so month
    /// grouping is stable; the UI converts it to local time for display.
    /// </summary>
    public DateTime? ModifiedUtc { get; set; }

    public bool IsError { get; set; }

    public string? ErrorMessage { get; set; }

    public bool IsDuplicate { get; set; }

    /// <summary>
    /// True for the single kept copy of each duplicate group (the "original").
    /// The other N-1 members of the group are marked <see cref="IsDuplicate"/>.
    /// </summary>
    public bool IsOriginal { get; set; }

    /// <summary>True when the file is part of a duplicate group (original or duplicate).</summary>
    public bool IsGrouped => IsDuplicate || IsOriginal;

    /// <summary>True when this PDF was read out of a .zip archive.</summary>
    public bool IsZipped => !string.IsNullOrEmpty(SourceArchive);

    public long? DuplicateGroupId { get; set; }
}
