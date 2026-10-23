namespace PdfPageCounter.Core.Models;

/// <summary>Outcome of processing one .zip file.</summary>
public enum BatchUnzipStatus
{
    /// <summary>Extracted and the original zip was deleted.</summary>
    Extracted,

    /// <summary>Extracted, but the original zip could not be deleted.</summary>
    ExtractedZipKept,

    /// <summary>Not extracted; the original zip was left in place.</summary>
    Failed,

    /// <summary>Deliberately not processed (e.g. nesting limit reached).</summary>
    Skipped,

    /// <summary>Stopped by cancellation; the original zip was left in place.</summary>
    Cancelled,
}

/// <summary>Options controlling a batch-unzip run.</summary>
public sealed class BatchUnzipOptions
{
    /// <summary>Delete the original .zip after a fully successful extraction.</summary>
    public bool DeleteOriginalOnSuccess { get; set; } = true;

    /// <summary>Also extract .zip files that come out of an extracted archive.</summary>
    public bool RecurseIntoExtractedZips { get; set; } = true;

    /// <summary>How many levels of archive-inside-archive to process.</summary>
    public int MaxNestedDepth { get; set; } = 10;

    /// <summary>Guard against archive bombs: maximum entries in one archive.</summary>
    public int MaxEntriesPerArchive { get; set; } = 100_000;

    /// <summary>Guard against archive bombs: maximum bytes written per archive.</summary>
    public long MaxTotalUncompressedBytesPerArchive { get; set; } = 10L * 1024 * 1024 * 1024;

    public int LocalParallelism { get; set; } = Environment.ProcessorCount * 2;

    public int NetworkParallelism { get; set; } = 4;
}

/// <summary>Result of processing a single .zip file.</summary>
public sealed class BatchUnzipItem
{
    public string ZipPath { get; init; } = string.Empty;

    public string ZipName { get; init; } = string.Empty;

    public long SizeBytes { get; init; }

    /// <summary>Folder the archive was extracted into, or null when it was not.</summary>
    public string? OutputFolder { get; set; }

    public BatchUnzipStatus Status { get; set; }

    public int FileCount { get; set; }

    public long BytesWritten { get; set; }

    /// <summary>Reason for a failure, skip, cancellation, or kept zip.</summary>
    public string? Error { get; set; }

    /// <summary>0 for zips found in the scanned tree; 1+ for zips from archives.</summary>
    public int Depth { get; init; }

    public bool IsFailure => Status is BatchUnzipStatus.Failed;

    public bool IsSkipped => Status is BatchUnzipStatus.Skipped or BatchUnzipStatus.Cancelled;
}

/// <summary>Aggregate outcome of a batch-unzip run.</summary>
public sealed class BatchUnzipResult
{
    public string RootPath { get; init; } = string.Empty;

    public List<BatchUnzipItem> Items { get; } = new();

    public bool IsCancelled { get; set; }

    public int ExtractedCount =>
        Items.Count(i => i.Status is BatchUnzipStatus.Extracted or BatchUnzipStatus.ExtractedZipKept);

    public int FailedCount => Items.Count(i => i.Status == BatchUnzipStatus.Failed);

    public int SkippedCount =>
        Items.Count(i => i.Status is BatchUnzipStatus.Skipped or BatchUnzipStatus.Cancelled);

    public int TotalFilesExtracted => Items.Sum(i => i.FileCount);

    public long TotalBytesWritten => Items.Sum(i => i.BytesWritten);

    public static string StatusText(BatchUnzipStatus status) => status switch
    {
        BatchUnzipStatus.Extracted => "Extracted",
        BatchUnzipStatus.ExtractedZipKept => "Extracted (zip kept)",
        BatchUnzipStatus.Failed => "Failed",
        BatchUnzipStatus.Skipped => "Skipped",
        BatchUnzipStatus.Cancelled => "Cancelled",
        _ => status.ToString(),
    };
}
