using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Compares scanned files with the upload ledger and decides what to do with
/// each one. Unchanged files are skipped without being read; files that need
/// content matching are SHA-256 hashed once.
/// </summary>
public sealed class EcmsUploadPlanner
{
    private readonly EcmsUploadLedger _ledger;

    public EcmsUploadPlanner(EcmsUploadLedger ledger)
    {
        _ledger = ledger;
    }

    public async Task<IReadOnlyList<EcmsUploadWorkItem>> PlanAsync(
        IReadOnlyList<EcmsUploadCandidate> candidates,
        string runId,
        EcmsConnectionOptions options,
        IProgress<EcmsUploadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var items = new List<EcmsUploadWorkItem>(candidates.Count);
        var targets = new Dictionary<string, EcmsUploadWorkItem>(StringComparer.OrdinalIgnoreCase);
        var index = 0;

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;

            var item = new EcmsUploadWorkItem(candidate)
            {
                Status = EcmsUploadStatus.Checking,
                Progress = 0,
                Message = candidate.FolderNameWasSanitised
                    ? "Checking (folder name adjusted: " + candidate.SanitiseNote + ")"
                    : "Checking previous uploads…",
            };
            items.Add(item);

            progress?.Report(new EcmsUploadProgress
            {
                Phase = "Checking",
                Processed = index,
                Total = candidates.Count,
                CurrentFile = candidate.SourcePath,
                Message = $"Checking {index:N0}/{candidates.Count:N0}",
            });

            if (candidate.Size <= 0)
            {
                item.Decision = EcmsUploadDecision.Empty;
                item.Status = EcmsUploadStatus.Skipped;
                item.Message = "Empty file skipped.";
                continue;
            }

            var maxBytes = Math.Max(1, options.MaxFileMb) * 1024L * 1024L;
            if (candidate.Size > maxBytes)
            {
                item.Decision = EcmsUploadDecision.TooLarge;
                item.Status = EcmsUploadStatus.Failed;
                item.Message = $"Larger than the {options.MaxFileMb} MB upload limit.";
                continue;
            }

            var targetKey = candidate.EcmsFolder + "\n" + candidate.FileName;
            if (targets.TryGetValue(targetKey, out var first))
            {
                item.Decision = EcmsUploadDecision.NameCollision;
                item.Status = EcmsUploadStatus.Failed;
                item.Message =
                    $"Another dropped file already targets this ECMS name: {first.Candidate.SourcePath}";
                item.Remarks = item.Message;
                continue;
            }

            targets[targetKey] = item;

            var record = await _ledger.FindBySourceAsync(
                candidate.SourcePath,
                candidate.Size,
                candidate.LastWriteUtc,
                cancellationToken).ConfigureAwait(false);

            if (record is not null)
            {
                ApplyRecord(item, record, "Previous upload record found.");
                continue;
            }

            item.Status = EcmsUploadStatus.Hashing;
            item.Message = "Reading file fingerprint…";
            progress?.Report(new EcmsUploadProgress
            {
                Phase = "Hashing",
                Processed = index,
                Total = candidates.Count,
                CurrentFile = candidate.SourcePath,
                Message = $"Reading {index:N0}/{candidates.Count:N0}",
            });

            string hash;
            try
            {
                hash = await Task.Run(
                    () => ContentHasher.Sha256File(candidate.SourcePath),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                item.Decision = EcmsUploadDecision.Upload;
                item.Status = EcmsUploadStatus.Failed;
                item.Message = $"Could not read the source file: {ex.Message}";
                item.Remarks = item.Message;
                continue;
            }

            candidate.Sha256 = hash;

            var byContent = await _ledger.FindByContentAsync(
                hash,
                candidate.EcmsFolder,
                candidate.FileName,
                cancellationToken).ConfigureAwait(false);

            if (byContent is not null)
            {
                ApplyRecord(item, byContent, "Same file content already uploaded.");
                if (!string.Equals(byContent.SourcePath, candidate.SourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    await _ledger.TouchSourceAsync(
                        byContent.Id,
                        candidate.SourcePath,
                        candidate.Size,
                        candidate.LastWriteUtc,
                        cancellationToken).ConfigureAwait(false);
                    item.Message = "Same content already uploaded from " + byContent.SourcePath;
                }

                continue;
            }

            var byTarget = await _ledger.FindByTargetAsync(
                candidate.EcmsFolder,
                candidate.FileName,
                cancellationToken).ConfigureAwait(false);

            if (byTarget is not null)
            {
                if (string.Equals(byTarget.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyRecord(item, byTarget, "Same content already uploaded.");
                }
                else if (string.Equals(byTarget.SourcePath, candidate.SourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    item.Decision = EcmsUploadDecision.Modified;
                    item.Status = EcmsUploadStatus.Modified;
                    item.LedgerId = byTarget.Id;
                    item.Verification = byTarget.Verification;
                    item.Message = "This file changed after it was uploaded. The ECMS copy was left untouched.";
                    item.Remarks = item.Message;
                }
                else
                {
                    item.Decision = EcmsUploadDecision.AlreadyInEcms;
                    item.Status = EcmsUploadStatus.AlreadyInEcms;
                    item.LedgerId = 0;
                    item.Verification = byTarget.Verification;
                    item.Message = "A different file with the same name already exists in this ECMS folder.";
                    item.Remarks = item.Message;
                }

                continue;
            }

            item.Decision = EcmsUploadDecision.Upload;
            item.Status = EcmsUploadStatus.Queued;
            item.Message = candidate.FolderNameWasSanitised
                ? "Ready to upload (folder name adjusted)."
                : "Ready to upload.";
        }

        return items;
    }

    private static void ApplyRecord(EcmsUploadWorkItem item, EcmsUploadRecord record, string prefix)
    {
        item.LedgerId = record.Id;
        item.Attempts = record.Attempts;
        item.Verification = record.Verification;
        item.EcmsReportStatus = record.EcmsReportStatus;
        item.EcmsReportRemarks = record.EcmsRemarks;
        item.ReportConflict = record.ReportConflict;
        item.UploadedUtc = record.UploadedUtc;
        item.VerifiedUtc = record.VerifiedUtc;

        switch (record.Status)
        {
            case EcmsUploadStatus.Verified:
                item.Decision = EcmsUploadDecision.SkipVerified;
                item.Status = EcmsUploadStatus.Skipped;
                item.Progress = 100;
                item.Message = prefix + " Already verified in ECMS.";
                break;

            case EcmsUploadStatus.Skipped:
                if (string.Equals(record.Verification, "Verified", StringComparison.OrdinalIgnoreCase))
                {
                    item.Decision = EcmsUploadDecision.SkipVerified;
                    item.Status = EcmsUploadStatus.Skipped;
                    item.Progress = 100;
                    item.Message = prefix + " Already verified in ECMS.";
                }
                else
                {
                    item.Decision = EcmsUploadDecision.VerifyThenSkip;
                    item.Status = EcmsUploadStatus.Skipped;
                    item.Progress = 100;
                    item.Message = prefix + " It will be re-checked against ECMS.";
                }

                break;

            case EcmsUploadStatus.Uploaded:
                item.Decision = EcmsUploadDecision.VerifyThenSkip;
                item.Status = EcmsUploadStatus.Skipped;
                item.Progress = 100;
                item.Message = prefix + " Uploaded earlier; it will be re-checked against ECMS.";
                break;

            case EcmsUploadStatus.AlreadyInEcms:
                item.Decision = EcmsUploadDecision.AlreadyInEcms;
                item.Status = EcmsUploadStatus.AlreadyInEcms;
                item.Progress = 100;
                item.Message = prefix + " The file already exists in this ECMS folder.";
                break;

            case EcmsUploadStatus.Modified:
                item.Decision = EcmsUploadDecision.Modified;
                item.Status = EcmsUploadStatus.Modified;
                item.Progress = 100;
                item.Message = prefix + " This file changed after it was uploaded.";
                break;

            case EcmsUploadStatus.Failed:
            case EcmsUploadStatus.Interrupted:
            case EcmsUploadStatus.Cancelled:
            case EcmsUploadStatus.Queued:
            case EcmsUploadStatus.Checking:
            case EcmsUploadStatus.Hashing:
            case EcmsUploadStatus.Uploading:
            case EcmsUploadStatus.Verifying:
                item.Decision = EcmsUploadDecision.Retry;
                item.Status = EcmsUploadStatus.Queued;
                item.Progress = 0;
                item.Message = prefix + " It will be retried.";
                if (!string.IsNullOrWhiteSpace(record.LastError))
                {
                    item.Remarks = record.LastError;
                }
                else if (!string.IsNullOrWhiteSpace(record.Remarks))
                {
                    item.Remarks = record.Remarks;
                }

                break;

            default:
                item.Decision = EcmsUploadDecision.Upload;
                item.Status = EcmsUploadStatus.Queued;
                item.Message = prefix;
                break;
        }
    }
}
