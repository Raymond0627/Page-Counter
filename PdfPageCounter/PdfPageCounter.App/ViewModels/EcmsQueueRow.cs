using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PdfPageCounter.Core.Models;
using Windows.UI;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One row in the upload queue. Wraps the mutable service work item.</summary>
public sealed class EcmsQueueRow : ObservableObject
{
    public EcmsQueueRow(EcmsUploadWorkItem item)
    {
        Item = item;
    }

    public EcmsUploadWorkItem Item { get; }

    public string FileName => Item.Candidate.FileName;

    public string SourcePath => Item.Candidate.SourcePath;

    public string SourceFolder => Path.GetDirectoryName(Item.Candidate.SourcePath) ?? string.Empty;

    public string EcmsFolder => Item.Candidate.EcmsFolder;

    public string TargetPath => Item.Candidate.EcmsFolder + " / " + Item.Candidate.FileName;

    public string SizeText => FormatSize(Item.Candidate.Size);

    public string StatusText => Item.ReportConflict
        ? "Conflict"
        : Item.DisplayStatus;

    public double Progress => Math.Clamp(Item.Progress, 0, 100);

    public string Message => Item.Message;

    public string Remarks => string.IsNullOrWhiteSpace(Item.Remarks)
        ? Item.Message
        : Item.Remarks;

    public string VerificationText
    {
        get
        {
            if (Item.ReportConflict)
            {
                return "ECMS report disagrees with the verified upload.";
            }

            return Item.Verification switch
            {
                "Verified" => "Confirmed in ECMS",
                "NotFound" => "Not listed yet",
                "ListFailed" => "Could not list folder",
                "ReportFailed" => "ECMS report: failed",
                "ReportSuccess" => "ECMS report: uploaded",
                "Found" => "Already present",
                _ => string.Empty,
            };
        }
    }

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public bool IsActive => Item.Status is EcmsUploadStatus.Queued or
        EcmsUploadStatus.Checking or
        EcmsUploadStatus.Hashing or
        EcmsUploadStatus.Uploading or
        EcmsUploadStatus.Verifying;

    public Brush StatusBackground => EcmsStatusVisuals.Background(Item.Status, Item.ReportConflict);

    public Brush StatusForeground => EcmsStatusVisuals.Foreground(Item.Status, Item.ReportConflict);

    public void Refresh()
    {
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(SourcePath));
        OnPropertyChanged(nameof(SourceFolder));
        OnPropertyChanged(nameof(EcmsFolder));
        OnPropertyChanged(nameof(TargetPath));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(Remarks));
        OnPropertyChanged(nameof(VerificationText));
        OnPropertyChanged(nameof(HasMessage));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StatusBackground));
        OnPropertyChanged(nameof(StatusForeground));
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        >= 1024 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes:N0} B",
    };
}

/// <summary>One row in the persisted upload history.</summary>
public sealed class EcmsHistoryRow
{
    public EcmsHistoryRow(EcmsUploadRecord record)
    {
        Record = record;
    }

    public EcmsUploadRecord Record { get; }

    public string FileName => Record.FileName;

    public string EcmsFolder => Record.EcmsFolder;

    public string SourcePath => Record.SourcePath;

    public string SizeText => FormatSize(Record.SourceSize);

    public string StatusText => Record.ReportConflict
        ? "Conflict"
        : Record.Status switch
        {
            EcmsUploadStatus.AlreadyInEcms => "Already in ECMS",
            EcmsUploadStatus.Uploaded => "Uploaded",
            EcmsUploadStatus.Verified => "Verified",
            EcmsUploadStatus.Interrupted => "Interrupted",
            EcmsUploadStatus.Cancelled => "Cancelled",
            EcmsUploadStatus.Modified => "Modified",
            EcmsUploadStatus.Failed => "Failed",
            EcmsUploadStatus.Skipped => "Skipped",
            _ => Record.Status.ToString(),
        };

    public string VerificationText => Record.Verification switch
    {
        "Verified" => "Confirmed in ECMS",
        "NotFound" => "Not listed",
        "ListFailed" => "List failed",
        "ReportConflict" => "ECMS report conflict",
        "ReportFailed" => "ECMS report: failed",
        "ReportSuccess" => "ECMS report: uploaded",
        "Found" => "Already present",
        _ => string.Empty,
    };

    public string Remarks => string.IsNullOrWhiteSpace(Record.Remarks) ? Record.LastError : Record.Remarks;

    public string EcmsRemarks => Record.EcmsRemarks;

    public string UpdatedText => Record.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string SourceRootText => string.IsNullOrWhiteSpace(Record.LocalRoot)
        ? Path.GetDirectoryName(Record.SourcePath) ?? string.Empty
        : Record.LocalRoot;

    public string AttemptsText => Record.Attempts <= 1 ? "1 attempt" : $"{Record.Attempts:N0} attempts";

    public bool CanRetry => Record.Status is EcmsUploadStatus.Failed or
        EcmsUploadStatus.Interrupted or
        EcmsUploadStatus.Cancelled;

    public bool HasRemarks => !string.IsNullOrWhiteSpace(Remarks);

    public bool HasEcmsRemarks => !string.IsNullOrWhiteSpace(EcmsRemarks);

    public Brush StatusBackground => EcmsStatusVisuals.Background(Record.Status, Record.ReportConflict);

    public Brush StatusForeground => EcmsStatusVisuals.Foreground(Record.Status, Record.ReportConflict);

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        >= 1024 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes:N0} B",
    };
}

/// <summary>Shared status colours for the queue and history tables.</summary>
internal static class EcmsStatusVisuals
{
    public static Brush Background(EcmsUploadStatus status, bool conflict)
    {
        var color = conflict
            ? Color.FromArgb(44, 196, 43, 28)
            : status switch
            {
                EcmsUploadStatus.Verified => Color.FromArgb(40, 16, 124, 16),
                EcmsUploadStatus.Uploaded => Color.FromArgb(40, 0, 120, 212),
                EcmsUploadStatus.Skipped => Color.FromArgb(40, 107, 114, 128),
                EcmsUploadStatus.AlreadyInEcms => Color.FromArgb(40, 0, 118, 108),
                EcmsUploadStatus.Modified => Color.FromArgb(48, 157, 93, 0),
                EcmsUploadStatus.Failed => Color.FromArgb(40, 196, 43, 28),
                EcmsUploadStatus.Interrupted => Color.FromArgb(40, 196, 43, 28),
                EcmsUploadStatus.Cancelled => Color.FromArgb(40, 107, 114, 128),
                _ => Color.FromArgb(32, 0, 120, 212),
            };
        return new SolidColorBrush(color);
    }

    public static Brush Foreground(EcmsUploadStatus status, bool conflict)
    {
        var color = conflict
            ? Color.FromArgb(255, 196, 43, 28)
            : status switch
            {
                EcmsUploadStatus.Verified => Color.FromArgb(255, 16, 124, 16),
                EcmsUploadStatus.Uploaded => Color.FromArgb(255, 0, 90, 158),
                EcmsUploadStatus.Skipped => Color.FromArgb(255, 75, 85, 99),
                EcmsUploadStatus.AlreadyInEcms => Color.FromArgb(255, 0, 95, 88),
                EcmsUploadStatus.Modified => Color.FromArgb(255, 138, 80, 0),
                EcmsUploadStatus.Failed => Color.FromArgb(255, 196, 43, 28),
                EcmsUploadStatus.Interrupted => Color.FromArgb(255, 196, 43, 28),
                EcmsUploadStatus.Cancelled => Color.FromArgb(255, 75, 85, 99),
                _ => Color.FromArgb(255, 0, 90, 158),
            };
        return new SolidColorBrush(color);
    }
}
