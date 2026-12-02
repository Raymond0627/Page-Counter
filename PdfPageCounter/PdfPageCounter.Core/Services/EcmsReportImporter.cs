using System.Text;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Imports the exception/remarks CSV files that ECMS writes after an upload and
/// reconciles them with the local ledger. It supports both observed formats:
///   Filename,Reason
///   Filename,Filepath,DocumentType,Status,Reason
/// </summary>
public sealed class EcmsReportImporter
{
    private readonly EcmsUploadLedger _ledger;

    public EcmsReportImporter(EcmsUploadLedger ledger)
    {
        _ledger = ledger;
    }

    public async Task<EcmsReportImportResult> ImportFileAsync(
        string path,
        string? preferredRunId = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return new EcmsReportImportResult { Message = "The report file does not exist: " + path };
        }

        string text;
        try
        {
            text = await ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new EcmsReportImportResult
            {
                Files = new[] { path },
                Message = $"Could not read {Path.GetFileName(path)}: {ex.Message}",
            };
        }

        var rows = EcmsCsv.Parse(text);
        if (rows.Count == 0)
        {
            return new EcmsReportImportResult
            {
                Files = new[] { path },
                Message = $"{Path.GetFileName(path)} is empty.",
            };
        }

        var header = rows[0]
            .Select(EcmsCsv.NormalizeHeader)
            .ToList();

        var fileIndex = FindIndex(header, "filename", "file name");
        if (fileIndex < 0)
        {
            return new EcmsReportImportResult
            {
                Files = new[] { path },
                Message = $"{Path.GetFileName(path)} is not an ECMS exception/remarks report (no Filename column).",
            };
        }

        var pathIndex = FindIndex(header, "filepath", "file path", "path");
        var statusIndex = FindIndex(header, "status");
        var reasonIndex = FindIndex(header, "reason", "remarks", "remark");
        var documentTypeIndex = FindIndex(header, "documenttype", "document type");

        var matched = 0;
        var unmatched = 0;
        var conflicts = 0;
        var updated = 0;
        var unmatchedFiles = new List<string>();
        var conflictFiles = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var rowIndex = 1; rowIndex < rows.Count; rowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = rows[rowIndex];
            var fileName = Get(row, fileIndex).Trim();
            if (fileName.Length == 0)
            {
                continue;
            }

            var key = fileName + "\n" + Get(row, pathIndex);
            if (!seen.Add(key))
            {
                continue;
            }

            var filePath = Get(row, pathIndex).Trim();
            var status = Get(row, statusIndex).Trim();
            var reason = Get(row, reasonIndex).Trim();
            var documentType = Get(row, documentTypeIndex).Trim();

            var record = await FindRecordAsync(fileName, filePath, preferredRunId, cancellationToken)
                .ConfigureAwait(false);

            if (record is null)
            {
                unmatched++;
                unmatchedFiles.Add(filePath.Length > 0 ? $"{fileName} ({filePath})" : fileName);
                continue;
            }

            matched++;

            var failed = IsFailure(status, reason);
            var reportStatus = status.Length > 0 ? status : failed ? "failed" : "success";
            var verification = record.Verification;
            var remarks = record.Remarks;
            var lastError = record.LastError;
            var nextStatus = record.Status;

            if (failed)
            {
                if (record.Status is EcmsUploadStatus.Verified or
                    EcmsUploadStatus.Uploaded or
                    EcmsUploadStatus.AlreadyInEcms or
                    EcmsUploadStatus.Modified)
                {
                    verification = "ReportConflict";
                    remarks = "ECMS report says failed: " + reason;
                    lastError = reason;
                    conflicts++;
                    conflictFiles.Add(string.IsNullOrWhiteSpace(filePath) ? fileName : $"{fileName} ({filePath})");
                }
                else
                {
                    nextStatus = EcmsUploadStatus.Failed;
                    verification = "ReportFailed";
                    remarks = reason.Length > 0 ? reason : "ECMS reported this upload as failed.";
                    lastError = remarks;
                }
            }
            else
            {
                if (record.Status == EcmsUploadStatus.Modified)
                {
                    remarks = "ECMS report says uploaded; the local source file has changed since that upload.";
                }
                else if (record.Status is EcmsUploadStatus.Failed or
                    EcmsUploadStatus.Interrupted or
                    EcmsUploadStatus.Cancelled)
                {
                    nextStatus = EcmsUploadStatus.Uploaded;
                    verification = "ReportSuccess";
                    remarks = "ECMS report says this file was uploaded.";
                    lastError = string.Empty;
                }
                else if (record.Status != EcmsUploadStatus.Verified)
                {
                    nextStatus = EcmsUploadStatus.Uploaded;
                    verification = "ReportSuccess";
                    remarks = "ECMS report says this file was uploaded.";
                }
            }

            record.Status = nextStatus;
            record.Verification = verification;
            record.Remarks = remarks;
            record.EcmsRemarks = reason;
            record.EcmsReportStatus = reportStatus;
            record.LastError = lastError;
            record.UpdatedUtc = DateTime.UtcNow;

            await _ledger.UpdateReportAsync(
                record.Id,
                nextStatus,
                verification,
                remarks,
                reason,
                reportStatus,
                lastError,
                cancellationToken).ConfigureAwait(false);
            updated++;

            _ = documentType;
        }

        var result = new EcmsReportImportResult
        {
            Files = new[] { path },
            Rows = Math.Max(0, rows.Count - 1),
            Matched = matched,
            Unmatched = unmatched,
            Conflicts = conflicts,
            Updated = updated,
            UnmatchedFiles = unmatchedFiles,
            ConflictFiles = conflictFiles,
            Message = BuildMessage(Path.GetFileName(path), rows.Count - 1, matched, unmatched, conflicts),
        };

        await _ledger.RecordReportImportAsync(
            path,
            result.Rows,
            matched,
            unmatched,
            conflicts,
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Finds new ECMS report files in a folder and imports each one once.
    /// Reports are read in place; the app never deletes or moves them.
    /// </summary>
    public async Task<EcmsReportImportResult> ImportNewAsync(
        string folder,
        DateTime? afterUtc,
        string? preferredRunId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return new EcmsReportImportResult
            {
                Message = "The ECMS report folder is not configured or does not exist.",
            };
        }

        var candidates = FindReportCandidates(folder, afterUtc);
        if (candidates.Count == 0)
        {
            return new EcmsReportImportResult { Message = "No new ECMS reports were found." };
        }

        var files = new List<string>();
        var rows = 0;
        var matched = 0;
        var unmatched = 0;
        var conflicts = 0;
        var updated = 0;
        var unmatchedFiles = new List<string>();
        var conflictFiles = new List<string>();
        var skipped = 0;

        foreach (var path in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await _ledger.HasImportedReportAsync(path, cancellationToken).ConfigureAwait(false))
            {
                skipped++;
                continue;
            }

            if (!await IsStableAsync(path, cancellationToken).ConfigureAwait(false))
            {
                skipped++;
                continue;
            }

            var result = await ImportFileAsync(path, preferredRunId, cancellationToken).ConfigureAwait(false);
            if (result.Rows == 0 && result.Matched == 0 && result.Unmatched == 0)
            {
                continue;
            }

            files.AddRange(result.Files);
            rows += result.Rows;
            matched += result.Matched;
            unmatched += result.Unmatched;
            conflicts += result.Conflicts;
            updated += result.Updated;
            unmatchedFiles.AddRange(result.UnmatchedFiles);
            conflictFiles.AddRange(result.ConflictFiles);
        }

        return new EcmsReportImportResult
        {
            Files = files,
            Rows = rows,
            Matched = matched,
            Unmatched = unmatched,
            Conflicts = conflicts,
            Updated = updated,
            UnmatchedFiles = unmatchedFiles,
            ConflictFiles = conflictFiles,
            Message = files.Count == 0
                ? skipped > 0
                    ? "The new ECMS report(s) are still being written or were already imported."
                    : "No new ECMS reports were found."
                : $"Imported {files.Count:N0} ECMS report(s): {rows:N0} row(s), " +
                  $"{matched:N0} matched, {unmatched:N0} unmatched, {conflicts:N0} conflict(s).",
        };
    }

    public static IReadOnlyList<string> FindReportCandidates(string folder, DateTime? afterUtc)
    {
        if (!Directory.Exists(folder))
        {
            return Array.Empty<string>();
        }

        var threshold = afterUtc?.ToUniversalTime().AddMinutes(-2) ?? DateTime.MinValue;
        var files = new List<(string Path, DateTime Modified)>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.csv", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path).ToLowerInvariant();
                var looksLikeReport =
                    name.Contains("exception_report", StringComparison.Ordinal) ||
                    name.Contains("exceptionreport", StringComparison.Ordinal) ||
                    name.Contains("remarks", StringComparison.Ordinal) ||
                    name.Contains("upload_report", StringComparison.Ordinal) ||
                    name.Contains("uploadreport", StringComparison.Ordinal);
                if (!looksLikeReport)
                {
                    continue;
                }

                try
                {
                    var modified = File.GetLastWriteTimeUtc(path);
                    if (modified >= threshold)
                    {
                        files.Add((path, modified));
                    }
                }
                catch
                {
                    // A file that disappeared between enumeration and stat.
                }
            }
        }
        catch
        {
            return Array.Empty<string>();
        }

        return files
            .OrderBy(entry => entry.Modified)
            .Select(entry => entry.Path)
            .ToList();
    }

    // --------------------------------------------------------------------
    // Helpers
    // --------------------------------------------------------------------

    private async Task<EcmsUploadRecord?> FindRecordAsync(
        string fileName,
        string filePath,
        string? preferredRunId,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var folder = EcmsPath.Normalize(filePath);
            var direct = await _ledger.FindByTargetAsync(folder, fileName, cancellationToken).ConfigureAwait(false);
            if (direct is not null)
            {
                return direct;
            }
        }

        var matches = await _ledger.FindByFileNameAsync(fileName, preferredRunId, cancellationToken)
            .ConfigureAwait(false);
        if (matches.Count == 0 && !string.IsNullOrWhiteSpace(preferredRunId))
        {
            matches = await _ledger.FindByFileNameAsync(fileName, null, cancellationToken).ConfigureAwait(false);
        }

        if (matches.Count == 0)
        {
            return null;
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (!string.IsNullOrWhiteSpace(preferredRunId))
        {
            var sameRun = matches.Where(match =>
                string.Equals(match.RunId, preferredRunId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (sameRun.Count == 1)
            {
                return sameRun[0];
            }
        }

        var folders = matches
            .Select(match => match.EcmsFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (folders.Count == 1)
        {
            return matches
                .OrderByDescending(match => match.UpdatedUtc)
                .First();
        }

        return null;
    }

    private static bool IsFailure(string status, string reason)
    {
        if (status.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("error", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (status.Contains("success", StringComparison.OrdinalIgnoreCase) ||
            status.Contains("uploaded", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // The simple Filename,Reason report only contains failures.
        return reason.Length > 0;
    }

    private static string Get(IReadOnlyList<string> row, int index)
    {
        if (index < 0 || index >= row.Count)
        {
            return string.Empty;
        }

        return row[index] ?? string.Empty;
    }

    private static int FindIndex(IReadOnlyList<string> header, params string[] names)
    {
        for (var index = 0; index < header.Count; index++)
        {
            foreach (var name in names)
            {
                if (string.Equals(header[index], EcmsCsv.NormalizeHeader(name), StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }
        }

        return -1;
    }

    private static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes)
                .TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes).TrimStart('\uFEFF');
        }
    }

    private static async Task<bool> IsStableAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var first = new FileInfo(path);
            var firstLength = first.Length;
            var firstWrite = first.LastWriteTimeUtc;
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            var second = new FileInfo(path);
            return second.Exists &&
                   second.Length == firstLength &&
                   second.LastWriteTimeUtc == firstWrite;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildMessage(
        string fileName,
        int rows,
        int matched,
        int unmatched,
        int conflicts)
    {
        var message = $"Imported {fileName}: {rows:N0} row(s), {matched:N0} matched, {unmatched:N0} unmatched.";
        if (conflicts > 0)
        {
            message += $" {conflicts:N0} conflict(s) flagged — the ECMS report disagrees with the verified ledger.";
        }

        return message;
    }

    /// <summary>Small RFC-4180-style CSV reader used for ECMS reports.</summary>
    public static class EcmsCsv
    {
        public static List<List<string>> Parse(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;

            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (inQuotes)
                {
                    if (character == '"')
                    {
                        if (index + 1 < text.Length && text[index + 1] == '"')
                        {
                            field.Append('"');
                            index++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(character);
                    }

                    continue;
                }

                switch (character)
                {
                    case '"':
                        inQuotes = true;
                        break;

                    case ',':
                        row.Add(field.ToString());
                        field.Clear();
                        break;

                    case '\r':
                        if (index + 1 < text.Length && text[index + 1] == '\n')
                        {
                            index++;
                        }

                        row.Add(field.ToString());
                        field.Clear();
                        AddRow(rows, row);
                        row = new List<string>();
                        break;

                    case '\n':
                        row.Add(field.ToString());
                        field.Clear();
                        AddRow(rows, row);
                        row = new List<string>();
                        break;

                    default:
                        field.Append(character);
                        break;
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                AddRow(rows, row);
            }

            return rows;
        }

        public static string NormalizeHeader(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var character in value.Trim())
            {
                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(char.ToLowerInvariant(character));
                }
            }

            return builder.ToString();
        }

        private static void AddRow(List<List<string>> rows, List<string> row)
        {
            if (row.Count == 1 && string.IsNullOrWhiteSpace(row[0]))
            {
                return;
            }

            rows.Add(row);
        }
    }
}
