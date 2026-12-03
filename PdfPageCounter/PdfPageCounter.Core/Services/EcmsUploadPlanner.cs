using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Compares scanned files with the upload ledger and decides what to do with
/// each one. Existing files are skipped without being read; the full SHA-256
/// fingerprint is computed lazily by the upload service only when a new file is
/// about to be uploaded.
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
        var snapshot = await _ledger.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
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

            if (index == 1 || index == candidates.Count || index % 100 == 0)
            {
                progress?.Report(new EcmsUploadProgress
                {
                    Phase = "Checking",
                    Processed = index,
                    Total = candidates.Count,
                    CurrentFile = candidate.SourcePath,
                    Message = $"Checking {index:N0}/{candidates.Count:N0}",
                });
            }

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

            var record = snapshot.FindBySource(
                candidate.SourcePath,
                candidate.Size,
                candidate.LastWriteUtc);

            if (record is not null &&
                string.Equals(record.EcmsFolder, candidate.EcmsFolder, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(record.FileName, candidate.FileName, StringComparison.OrdinalIgnoreCase))
            {
                ApplyRecord(item, record, "Previous upload record found.");
                continue;
            }

            var byTarget = snapshot.FindByTarget(
                candidate.EcmsFolder,
                candidate.FileName);

            if (byTarget is not null)
            {
                if (string.Equals(byTarget.SourcePath, candidate.SourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (byTarget.Status is EcmsUploadStatus.Failed or
                        EcmsUploadStatus.Interrupted or
                        EcmsUploadStatus.Cancelled or
                        EcmsUploadStatus.Queued or
                        EcmsUploadStatus.Checking or
                        EcmsUploadStatus.Hashing or
                        EcmsUploadStatus.Uploading or
                        EcmsUploadStatus.Verifying)
                    {
                        ApplyRecord(item, byTarget, "Previous upload needs retry.");
                    }
                    else
                    {
                        item.Decision = EcmsUploadDecision.Modified;
                        item.Status = EcmsUploadStatus.Modified;
                        item.LedgerId = byTarget.Id;
                        item.Verification = byTarget.Verification;
                        item.Message = "This file changed after it was uploaded. The ECMS copy was left untouched.";
                        item.Remarks = item.Message;
                    }
                }
                else if (byTarget.SourceSize == candidate.Size &&
                         byTarget.SourceMtimeUtc == candidate.LastWriteUtc)
                {
                    ApplyRecord(item, byTarget, "Same file already uploaded.");
                    await _ledger.TouchSourceAsync(
                        byTarget.Id,
                        candidate.SourcePath,
                        candidate.Size,
                        candidate.LastWriteUtc,
                        cancellationToken).ConfigureAwait(false);
                    item.Message = "Same file already uploaded from " + byTarget.SourcePath;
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

            // Do not read the whole file here. The upload service computes the
            // SHA-256 only when the file is actually about to be uploaded, so a
            // large folder no longer waits for every PDF to be hashed first.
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
