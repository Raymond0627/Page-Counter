namespace PdfPageCounter.Core.Models;

/// <summary>
/// One folder whose entire subtree (the folder and all of its subfolders)
/// contains no PDF files. Top-level candidates are the highest folder in a
/// branch, so deleting one also covers every nested no-PDF folder inside it.
/// </summary>
public sealed class NoPdfFolderItem
{
    public string FullPath { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary>Depth below the scanned root; a direct child of the root is 1.</summary>
    public int Depth { get; init; }

    /// <summary>Number of descendant folders that go away with this folder.</summary>
    public long SubfolderCount { get; init; }

    /// <summary>Number of non-PDF files inside the folder and its subfolders.</summary>
    public long FileCount { get; init; }

    /// <summary>Total size of those non-PDF files, in bytes.</summary>
    public long TotalBytes { get; init; }
}

/// <summary>Periodic progress emitted while scanning for folders without PDFs.</summary>
public readonly record struct NoPdfScanProgress(long FoldersScanned, long PdfFilesFound);

/// <summary>Outcome of scanning a tree for folders that contain no PDFs.</summary>
public sealed class NoPdfScanResult
{
    public string RootPath { get; init; } = string.Empty;

    /// <summary>Topmost folders with no PDFs anywhere inside them.</summary>
    public List<NoPdfFolderItem> Folders { get; } = new();

    public long FoldersScanned { get; set; }

    public long PdfFilesFound { get; set; }

    /// <summary>Folders that could not be enumerated (permissions, disconnects).</summary>
    public long SkippedFolders { get; set; }

    /// <summary>True when the scanned root itself contains no PDFs.</summary>
    public bool RootHasNoPdfs { get; set; }

    public bool IsCancelled { get; set; }

    public long FolderCount => Folders.Count;

    public long SubfolderCount => Folders.Sum(f => f.SubfolderCount);

    public long FileCount => Folders.Sum(f => f.FileCount);

    public long TotalBytes => Folders.Sum(f => f.TotalBytes);
}

/// <summary>Outcome of deleting one folder that had no PDFs when scanned.</summary>
public enum NoPdfDeleteStatus
{
    /// <summary>The folder and everything inside it was deleted.</summary>
    Deleted,

    /// <summary>The folder now contains a PDF, so it was left alone.</summary>
    SkippedContainsPdf,

    /// <summary>The folder could not be deleted in full.</summary>
    Failed,
}

/// <summary>Result of deleting a single folder.</summary>
public sealed class NoPdfDeleteItem
{
    public string FolderPath { get; init; } = string.Empty;

    public NoPdfDeleteStatus Status { get; set; }

    /// <summary>Files actually removed from this folder (including subfolders).</summary>
    public long FilesDeleted { get; set; }

    /// <summary>Bytes actually removed, based on the file sizes seen during delete.</summary>
    public long BytesDeleted { get; set; }

    /// <summary>Failure reason or skip note.</summary>
    public string? Note { get; set; }
}

/// <summary>Aggregate outcome of deleting folders that contained no PDFs.</summary>
public sealed class NoPdfDeleteResult
{
    public List<NoPdfDeleteItem> Items { get; } = new();

    public bool IsCancelled { get; set; }

    public int DeletedCount => Items.Count(i => i.Status == NoPdfDeleteStatus.Deleted);

    public int SkippedCount => Items.Count(i => i.Status == NoPdfDeleteStatus.SkippedContainsPdf);

    public int FailedCount => Items.Count(i => i.Status == NoPdfDeleteStatus.Failed);

    public long TotalFilesDeleted => Items.Sum(i => i.FilesDeleted);

    public long TotalBytesDeleted => Items.Sum(i => i.BytesDeleted);
}
