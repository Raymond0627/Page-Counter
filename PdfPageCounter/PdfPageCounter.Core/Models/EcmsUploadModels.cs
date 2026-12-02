namespace PdfPageCounter.Core.Models;

/// <summary>
/// Connection and behaviour settings for the ECMS upload feature. Secret
/// values are supplied by the desktop app (stored there with DPAPI); the Core
/// library only consumes them.
/// </summary>
public sealed class EcmsConnectionOptions
{
    public string BaseUrl { get; set; } = "https://ecms.insurance.gov.ph";

    public string ApiKey { get; set; } = string.Empty;

    public string ServiceName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    public string User { get; set; } = "Infosystem";

    /// <summary>
    /// True uses API 2 (24-hour token); false uses API 1 (60-second token).
    /// The 60-second token is intended for testing only.
    /// </summary>
    public bool Use24HourToken { get; set; } = true;

    /// <summary>
    /// ECMS has no "list cabinets" endpoint, so the root of the remote tree is
    /// declared by the user. Names are separated by commas in settings.
    /// </summary>
    public List<string> Cabinets { get; set; } = new() { "IC MANILA", "Records", "IC MANILA PROD" };

    public int Concurrency { get; set; } = 3;

    public int MaxFileMb { get; set; } = 50;

    public int RequestTimeoutSeconds { get; set; } = 120;

    public int UploadTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// How long a transient network failure keeps retrying before the file is
    /// marked failed. Defaults to three minutes.
    /// </summary>
    public int RetryWindowSeconds { get; set; } = 180;

    public bool VerifyAfterUpload { get; set; } = true;

    public bool PreserveDroppedFolderName { get; set; } = true;

    public bool AutoStartUpload { get; set; } = true;

    /// <summary>Folder where ECMS writes its exception/remarks CSV reports.</summary>
    public string ReportFolder { get; set; } = string.Empty;

    public bool AutoImportReports { get; set; } = true;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        !string.IsNullOrWhiteSpace(ApiKey) &&
        !string.IsNullOrWhiteSpace(ServiceName) &&
        !string.IsNullOrWhiteSpace(Password) &&
        !string.IsNullOrWhiteSpace(ClientId);

    public EcmsConnectionOptions Clone() => new()
    {
        BaseUrl = BaseUrl,
        ApiKey = ApiKey,
        ServiceName = ServiceName,
        Password = Password,
        ClientId = ClientId,
        User = User,
        Use24HourToken = Use24HourToken,
        Cabinets = new List<string>(Cabinets),
        Concurrency = Concurrency,
        MaxFileMb = MaxFileMb,
        RequestTimeoutSeconds = RequestTimeoutSeconds,
        UploadTimeoutSeconds = UploadTimeoutSeconds,
        RetryWindowSeconds = RetryWindowSeconds,
        VerifyAfterUpload = VerifyAfterUpload,
        PreserveDroppedFolderName = PreserveDroppedFolderName,
        AutoStartUpload = AutoStartUpload,
        ReportFolder = ReportFolder,
        AutoImportReports = AutoImportReports,
    };
}

/// <summary>One row returned by the ECMS folder/document listing endpoint.</summary>
public sealed class EcmsFolderEntry
{
    public int Rank { get; init; }

    public string ListType { get; init; } = string.Empty;

    public long Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string CreatedDate { get; init; } = string.Empty;

    public string CreatedTime { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    public string CreatedName { get; init; } = string.Empty;

    public string DataEntryStatus { get; init; } = string.Empty;

    public string Size { get; init; } = string.Empty;

    public string PageCount { get; init; } = string.Empty;

    public string DataType { get; init; } = string.Empty;

    public bool IsFolder => string.Equals(ListType, "Folder", StringComparison.OrdinalIgnoreCase);

    public bool IsDocument => string.Equals(ListType, "Document", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Result of a token test or folder listing test.</summary>
public sealed class EcmsTestResult
{
    public bool Success { get; init; }

    public string Message { get; init; } = string.Empty;

    public int FoldersTested { get; init; }

    public int FoldersFound { get; init; }
}

/// <summary>Result of ensuring an ECMS folder path exists.</summary>
public sealed class EcmsFolderResult
{
    public bool Success { get; init; }

    public bool AlreadyExisted { get; init; }

    public string Path { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;
}

/// <summary>Result of deleting a document through API 9.</summary>
public sealed class EcmsDeleteResult
{
    public bool Success { get; init; }

    public string Message { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;

    public string RawResponse { get; init; } = string.Empty;
}

/// <summary>Normalised response from the upload endpoint.</summary>
public sealed class EcmsUploadResponse
{
    public bool Success { get; init; }

    public bool AlreadyExists { get; init; }

    public string Message { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;

    public string Warning { get; init; } = string.Empty;

    public string RawResponse { get; init; } = string.Empty;
}

/// <summary>Raised when ECMS returns a transport or non-JSON failure.</summary>
public sealed class EcmsApiException : Exception
{
    public EcmsApiException(string message) : base(message)
    {
    }

    public EcmsApiException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>A PDF discovered in a dropped folder tree.</summary>
public sealed class EcmsUploadCandidate
{
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>The dropped root folder or file this candidate came from.</summary>
    public string SourceRoot { get; init; } = string.Empty;

    /// <summary>Path relative to the dropped root, using '/' separators.</summary>
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>ECMS folder path (already sanitised) where the file will go.</summary>
    public string EcmsFolder { get; init; } = string.Empty;

    public string FileName { get; init; } = string.Empty;

    public long Size { get; init; }

    public DateTime LastWriteUtc { get; init; }

    public string Sha256 { get; set; } = string.Empty;

    public bool FolderNameWasSanitised { get; init; }

    public string SanitiseNote { get; init; } = string.Empty;
}

/// <summary>Outcome of scanning one or more dropped paths.</summary>
public sealed class EcmsScanResult
{
    public IReadOnlyList<EcmsUploadCandidate> Candidates { get; init; } = Array.Empty<EcmsUploadCandidate>();

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> DroppedRoots { get; init; } = Array.Empty<string>();

    public int SkippedNonPdfCount { get; init; }

    public int SkippedFolderCount { get; init; }

    public bool IsCancelled { get; init; }
}

/// <summary>The decision taken for a candidate before any upload request.</summary>
public enum EcmsUploadDecision
{
    Upload,
    SkipVerified,
    VerifyThenSkip,
    Retry,
    Modified,
    AlreadyInEcms,
    NameCollision,
    TooLarge,
    NotPdf,
    Empty,
}

/// <summary>Visible state of one file in the ECMS upload queue.</summary>
public enum EcmsUploadStatus
{
    Queued = 0,
    Checking = 1,
    Hashing = 2,
    Uploading = 3,
    Uploaded = 4,
    Verified = 5,
    Skipped = 6,
    AlreadyInEcms = 7,
    Modified = 8,
    Failed = 9,
    Interrupted = 10,
    Cancelled = 11,
    Verifying = 12,
}

/// <summary>Mutable work item used by the planner, service and UI.</summary>
public sealed class EcmsUploadWorkItem
{
    public EcmsUploadWorkItem(EcmsUploadCandidate candidate)
    {
        Candidate = candidate;
    }

    public EcmsUploadCandidate Candidate { get; }

    public long LedgerId { get; set; }

    public EcmsUploadDecision Decision { get; set; }

    public EcmsUploadStatus Status { get; set; } = EcmsUploadStatus.Queued;

    /// <summary>0-100.</summary>
    public double Progress { get; set; }

    public string Message { get; set; } = string.Empty;

    public string Remarks { get; set; } = string.Empty;

    public string Verification { get; set; } = string.Empty;

    public string EcmsReportStatus { get; set; } = string.Empty;

    public string EcmsReportRemarks { get; set; } = string.Empty;

    public bool ReportConflict { get; set; }

    public int Attempts { get; set; }

    public DateTime? UploadedUtc { get; set; }

    public DateTime? VerifiedUtc { get; set; }

    public bool HasWarning => !string.IsNullOrWhiteSpace(Remarks);

    public bool IsActive => Status is EcmsUploadStatus.Queued or
        EcmsUploadStatus.Checking or
        EcmsUploadStatus.Hashing or
        EcmsUploadStatus.Uploading or
        EcmsUploadStatus.Verifying;

    public bool NeedsUpload => Decision is EcmsUploadDecision.Upload or EcmsUploadDecision.Retry;

    public bool NeedsRemoteCheck => Decision == EcmsUploadDecision.VerifyThenSkip;

    public string DisplayStatus => Status switch
    {
        EcmsUploadStatus.Queued => "Queued",
        EcmsUploadStatus.Checking => "Checking",
        EcmsUploadStatus.Hashing => "Reading",
        EcmsUploadStatus.Uploading => $"Uploading {Progress:0}%",
        EcmsUploadStatus.Uploaded => "Uploaded",
        EcmsUploadStatus.Verified => "Verified",
        EcmsUploadStatus.Skipped => "Skipped",
        EcmsUploadStatus.AlreadyInEcms => "Already in ECMS",
        EcmsUploadStatus.Modified => "Modified",
        EcmsUploadStatus.Failed => "Failed",
        EcmsUploadStatus.Interrupted => "Interrupted",
        EcmsUploadStatus.Cancelled => "Cancelled",
        EcmsUploadStatus.Verifying => "Verifying",
        _ => Status.ToString(),
    };
}

/// <summary>One prepare/upload run.</summary>
public sealed class EcmsUploadRun
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public string Destination { get; init; } = string.Empty;

    public IReadOnlyList<string> DroppedPaths { get; init; } = Array.Empty<string>();

    public List<EcmsUploadWorkItem> Items { get; init; } = new();

    public List<string> Warnings { get; init; } = new();

    public DateTime StartedUtc { get; init; } = DateTime.UtcNow;

    public DateTime? FinishedUtc { get; set; }

    public string ReportPath { get; set; } = string.Empty;

    public int TotalCount => Items.Count;

    public int UploadCount => Items.Count(i => i.Decision is EcmsUploadDecision.Upload or EcmsUploadDecision.Retry);

    public int SkippedCount => Items.Count(i => i.Decision is EcmsUploadDecision.SkipVerified or EcmsUploadDecision.VerifyThenSkip);

    public int ModifiedCount => Items.Count(i => i.Decision == EcmsUploadDecision.Modified);

    public int AlreadyInEcmsCount => Items.Count(i => i.Decision == EcmsUploadDecision.AlreadyInEcms);

    public int FailedCount => Items.Count(i => i.Status == EcmsUploadStatus.Failed);

    public long TotalBytes => Items.Sum(i => i.Candidate.Size);
}

/// <summary>Progress emitted while scanning, planning, uploading or verifying.</summary>
public sealed class EcmsUploadProgress
{
    public string Phase { get; init; } = string.Empty;

    public int Processed { get; init; }

    public int Total { get; init; }

    public string CurrentFile { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;
}

/// <summary>Final counts for a run.</summary>
public sealed class EcmsUploadSummary
{
    public string RunId { get; init; } = string.Empty;

    public int Total { get; init; }

    public int Uploaded { get; init; }

    public int Verified { get; init; }

    public int Skipped { get; init; }

    public int Modified { get; init; }

    public int AlreadyInEcms { get; init; }

    public int Failed { get; init; }

    public int Cancelled { get; init; }

    public bool IsCancelled { get; init; }

    public string ReportPath { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;
}

/// <summary>Persisted state for one content + destination pair.</summary>
public sealed class EcmsUploadRecord
{
    public long Id { get; set; }

    public string SourcePath { get; set; } = string.Empty;

    public long SourceSize { get; set; }

    public DateTime SourceMtimeUtc { get; set; }

    public string Sha256 { get; set; } = string.Empty;

    public string LocalRoot { get; set; } = string.Empty;

    public string RelativePath { get; set; } = string.Empty;

    public string EcmsFolder { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public EcmsUploadStatus Status { get; set; } = EcmsUploadStatus.Queued;

    public string Verification { get; set; } = string.Empty;

    public string Remarks { get; set; } = string.Empty;

    public string EcmsRemarks { get; set; } = string.Empty;

    public string EcmsReportStatus { get; set; } = string.Empty;

    public string LastError { get; set; } = string.Empty;

    public int Attempts { get; set; }

    public string RunId { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? UploadedUtc { get; set; }

    public DateTime? VerifiedUtc { get; set; }

    public bool ReportConflict => string.Equals(Verification, "ReportConflict", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One row of an imported ECMS exception/remarks CSV.</summary>
public sealed class EcmsReportRow
{
    public string FileName { get; init; } = string.Empty;

    public string FilePath { get; init; } = string.Empty;

    public string DocumentType { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;
}

/// <summary>Summary of importing one or more ECMS CSV reports.</summary>
public sealed class EcmsReportImportResult
{
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();

    public int Rows { get; init; }

    public int Matched { get; init; }

    public int Unmatched { get; init; }

    public int Conflicts { get; init; }

    public int Updated { get; init; }

    public IReadOnlyList<string> UnmatchedFiles { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> ConflictFiles { get; init; } = Array.Empty<string>();

    public string Message { get; init; } = string.Empty;
}

/// <summary>Result of a manual re-check against the ECMS folder listings.</summary>
public sealed class EcmsRecheckResult
{
    public int Checked { get; init; }

    public int Found { get; init; }

    public int Missing { get; init; }

    public int Failed { get; init; }

    public string Message { get; init; } = string.Empty;
}
