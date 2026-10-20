namespace PdfPageCounter.Core.Models;

/// <summary>
/// One entry in a "Folder Number" cell: a folder number (for boxes) or a
/// relative folder path (for unboxed files), with its file and page totals.
/// </summary>
public sealed class FolderEntry
{
    public string Text { get; init; } = string.Empty;

    /// <summary>Number of PDF files under this folder.</summary>
    public long? FileCount { get; init; }

    /// <summary>Total pages of those PDF files.</summary>
    public long? PageCount { get; init; }

    public bool HasCounts => FileCount.HasValue;

    /// <summary>Display form: "name (files) (pages)" when counts are known, else just "name".</summary>
    public string DisplayText => FileCount.HasValue
        ? $"{Text} ({FileCount.Value:N0}) ({PageCount.GetValueOrDefault():N0})"
        : Text;
}