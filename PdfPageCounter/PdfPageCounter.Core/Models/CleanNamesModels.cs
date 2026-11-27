namespace PdfPageCounter.Core.Models;

/// <summary>What the planner decided should happen to one PDF.</summary>
public enum RenameItemStatus
{
    /// <summary>The filename changes and can be applied.</summary>
    Ready,

    /// <summary>The current filename is already clean.</summary>
    NoChange,

    /// <summary>The cleaned name already belongs to an identical file.</summary>
    Duplicate,

    /// <summary>The cleaned name collided; a _1/_2 suffix was chosen.</summary>
    ConflictResolved,

    /// <summary>Planning could not produce a safe name for this file.</summary>
    Error,
}

/// <summary>One PDF discovered by the Clean Names planner.</summary>
public sealed class RenameCandidate
{
    public string SourcePath { get; init; } = string.Empty;

    public string DirectoryPath { get; init; } = string.Empty;

    public string CurrentName { get; init; } = string.Empty;

    /// <summary>The direct output of the character cleaner, before collision handling.</summary>
    public string ProposedName { get; init; } = string.Empty;

    /// <summary>The name the service will apply. Equals CurrentName for no-change items.</summary>
    public string FinalName { get; set; } = string.Empty;

    public long Size { get; init; }

    /// <summary>Page count when the planner had to inspect the PDF; -1 when not read.</summary>
    public int PageCount { get; init; } = -1;

    public RenameItemStatus Status { get; set; } = RenameItemStatus.NoChange;

    public string Note { get; set; } = string.Empty;

    public bool CanRename => Status is RenameItemStatus.Ready or RenameItemStatus.ConflictResolved;
}

/// <summary>A file that was not part of the rename plan, with a display reason.</summary>
public sealed class RenameSkippedFile
{
    public string Path { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;
}

/// <summary>All work produced by one scan of a folder tree.</summary>
public sealed class RenamePlan
{
    public string RootPath { get; init; } = string.Empty;

    public IReadOnlyList<RenameCandidate> Candidates { get; init; } = Array.Empty<RenameCandidate>();

    /// <summary>All PDFs seen during the walk, including invalid/skipped names.</summary>
    public int TotalPdfsSeen { get; init; }

    public IReadOnlyList<RenameSkippedFile> SkippedItems { get; init; } = Array.Empty<RenameSkippedFile>();

    public IReadOnlyList<string> SkippedFiles =>
        SkippedItems.Select(item => item.Path).ToArray();

    public IReadOnlyList<string> SkippedFolders { get; init; } = Array.Empty<string>();

    public int PdfCount => Candidates.Count;

    public int ReadyCount => Candidates.Count(c => c.CanRename);

    public int NoChangeCount => Candidates.Count(c => c.Status == RenameItemStatus.NoChange);

    public int DuplicateCount => Candidates.Count(c => c.Status == RenameItemStatus.Duplicate);

    public int ErrorCount => Candidates.Count(c => c.Status == RenameItemStatus.Error);

    public int SkippedCount => SkippedItems.Count;

    public int SkippedNonPdfCount => SkippedItems.Count(
        item => item.Reason.Equals("Skipped (not PDF)", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Progress emitted while walking a folder tree.</summary>
public sealed class RenameProgress
{
    /// <summary>"Scanning" or "Analyzing".</summary>
    public string Phase { get; init; } = "Scanning";

    public int DirectoriesSeen { get; init; }

    public int PdfsFound { get; init; }

    public string CurrentDirectory { get; init; } = string.Empty;

    /// <summary>Groups analyzed so far during the optional duplicate-analysis phase.</summary>
    public int ProcessedGroups { get; init; }

    /// <summary>Groups that need duplicate analysis; zero during the scan phase.</summary>
    public int TotalGroups { get; init; }
}

/// <summary>Progress emitted while applying a rename plan.</summary>
public sealed class RenameApplyProgress
{
    public int Processed { get; init; }

    public int Total { get; init; }

    public int Renamed { get; init; }

    public int Failed { get; init; }

    public string CurrentName { get; init; } = string.Empty;
}

/// <summary>Outcome of one item in an apply run.</summary>
public enum RenameApplyStatus
{
    Renamed,
    Skipped,
    Failed,
    Cancelled,
}

/// <summary>Per-item outcome returned by the rename service.</summary>
public sealed class RenameApplyItem
{
    public string SourcePath { get; init; } = string.Empty;

    public string FinalName { get; init; } = string.Empty;

    public RenameApplyStatus Status { get; init; }

    public string Note { get; init; } = string.Empty;
}

/// <summary>Outcome of applying a rename plan.</summary>
public sealed class RenameApplyResult
{
    public int RenamedCount { get; init; }

    public int SkippedCount { get; init; }

    public int FailedCount { get; init; }

    public bool IsCancelled { get; init; }

    public string? ManifestPath { get; init; }

    public string? ReportPath { get; init; }

    public IReadOnlyList<RenameApplyItem> Items { get; init; } = Array.Empty<RenameApplyItem>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

/// <summary>Outcome of undoing the latest Clean Names run.</summary>
public sealed class RenameUndoResult
{
    public int RestoredCount { get; init; }

    public int SkippedCount { get; init; }

    public int FailedCount { get; init; }

    public bool IsCancelled { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}
