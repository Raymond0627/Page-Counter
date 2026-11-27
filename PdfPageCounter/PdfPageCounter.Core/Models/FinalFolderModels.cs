namespace PdfPageCounter.Core.Models;

/// <summary>One row read from the mapping workbook's Folder_Map sheet.</summary>
public sealed class FinalFolderMappingRow
{
    public string SourceFolder { get; init; } = string.Empty;

    /// <summary>Logical final folder, using '/' separators.</summary>
    public string TargetFolder { get; init; } = string.Empty;

    public string Review { get; init; } = string.Empty;

    public int? DirectPdfCount { get; init; }
}

/// <summary>The mapping workbook contents used by the Final Folder tab.</summary>
public sealed class FinalFolderMappingDocument
{
    public string MappingPath { get; init; } = string.Empty;

    public IReadOnlyList<FinalFolderMappingRow> Rows { get; init; } = Array.Empty<FinalFolderMappingRow>();

    public IReadOnlyList<string> FinalStructurePaths { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>What should happen to one source PDF.</summary>
public enum FinalFolderFileAction
{
    Transfer,
    SkipDuplicate,
    AlreadyExists,
    NameCollision,
    Missing,
    Error,
    ExcludedReview,
}

/// <summary>Plan for one PDF in the source tree.</summary>
public sealed class FinalFolderFilePlan
{
    public string SourcePath { get; init; } = string.Empty;

    public string SourceFolder { get; init; } = string.Empty;

    public string TargetFolder { get; init; } = string.Empty;

    public string TargetPath { get; init; } = string.Empty;

    public long Size { get; init; }

    public FinalFolderFileAction Action { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string Hash { get; set; } = string.Empty;

    public bool IsReviewRow { get; init; }
}

/// <summary>Folder-level preview row for the Final Folder table.</summary>
public sealed class FinalFolderRowPreview
{
    public string SourceFolder { get; init; } = string.Empty;

    public string TargetFolder { get; init; } = string.Empty;

    public int PdfCount { get; init; }

    public int TransferCount { get; init; }

    public int SkipCount { get; init; }

    public int MissingCount { get; init; }

    public string Status { get; init; } = string.Empty;

    public string Notes { get; init; } = string.Empty;

    public bool IsReviewRow { get; init; }

    public IReadOnlyList<string> SampleFiles { get; init; } = Array.Empty<string>();
}

/// <summary>Complete preview for one mapping workbook and destination.</summary>
public sealed class FinalFolderPlan
{
    public string MappingPath { get; init; } = string.Empty;

    public string DestinationParent { get; init; } = string.Empty;

    public string FinalRoot { get; init; } = string.Empty;

    public bool CopyMode { get; init; }

    public bool CopyOneDuplicate { get; init; }

    public bool IncludeReview { get; init; }

    public bool CreateAllFolders { get; init; }

    public IReadOnlyList<FinalFolderRowPreview> Rows { get; init; } = Array.Empty<FinalFolderRowPreview>();

    public IReadOnlyList<FinalFolderFilePlan> Files { get; init; } = Array.Empty<FinalFolderFilePlan>();

    public IReadOnlyList<string> FinalStructurePaths { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public int MappingRowCount => Rows.Count;

    public int PdfCount => Files.Count;

    public int TransferCount => Files.Count(file => file.Action == FinalFolderFileAction.Transfer);

    public int SkipDuplicateCount => Files.Count(file => file.Action == FinalFolderFileAction.SkipDuplicate);

    public int AlreadyExistsCount => Files.Count(file => file.Action == FinalFolderFileAction.AlreadyExists);

    public int NameCollisionCount => Files.Count(file => file.Action == FinalFolderFileAction.NameCollision);

    public int MissingCount => Files.Count(file => file.Action == FinalFolderFileAction.Missing);

    public int MissingRowCount { get; init; }

    public int ErrorCount => Files.Count(file => file.Action == FinalFolderFileAction.Error);

    public int ExcludedReviewCount => Files.Count(file => file.Action == FinalFolderFileAction.ExcludedReview);

    public int ReviewRowCount => Rows.Count(row => row.IsReviewRow);

    public long TransferBytes => Files
        .Where(file => file.Action == FinalFolderFileAction.Transfer)
        .Sum(file => file.Size);

    public bool HasWork => TransferCount > 0;
}

/// <summary>Progress emitted while planning or applying a Final Folder run.</summary>
public sealed class FinalFolderProgress
{
    public string Phase { get; init; } = string.Empty;

    public int Processed { get; init; }

    public int Total { get; init; }

    public string CurrentFile { get; init; } = string.Empty;
}

/// <summary>Per-file outcome after copying/moving.</summary>
public enum FinalFolderApplyStatus
{
    Copied,
    Moved,
    Skipped,
    Failed,
    Cancelled,
}

public sealed class FinalFolderApplyItem
{
    public string SourcePath { get; init; } = string.Empty;

    public string SourceFolder { get; init; } = string.Empty;

    public string TargetPath { get; init; } = string.Empty;

    public FinalFolderApplyStatus Status { get; init; }

    public string Note { get; init; } = string.Empty;
}

public sealed class FinalFolderApplyResult
{
    public int CopiedCount { get; init; }

    public int MovedCount { get; init; }

    public int SkippedCount { get; init; }

    public int FailedCount { get; init; }

    public bool IsCancelled { get; init; }

    public string? ReportPath { get; init; }

    public string? ManifestPath { get; init; }

    public IReadOnlyList<FinalFolderApplyItem> Items { get; init; } = Array.Empty<FinalFolderApplyItem>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

public sealed class FinalFolderUndoResult
{
    public int RestoredCount { get; init; }

    public int SkippedCount { get; init; }

    public int FailedCount { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}
