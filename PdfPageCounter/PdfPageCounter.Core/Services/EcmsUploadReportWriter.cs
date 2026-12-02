using System.Text;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Writes the app's own per-run CSV report and exports ledger history. The
/// report is deliberately independent of the ECMS exception CSV: it lists
/// every file, including skipped and failed ones, with both the app and ECMS
/// remarks.
/// </summary>
public sealed class EcmsUploadReportWriter
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public string DefaultRoot { get; }

    public EcmsUploadReportWriter(string? root = null)
    {
        DefaultRoot = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumeedPcount",
            "ecms-uploads",
            "runs");
    }

    public async Task<string> WriteAsync(EcmsUploadRun run, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(DefaultRoot);
        var stamp = (run.FinishedUtc ?? DateTime.UtcNow).ToLocalTime().ToString("yyyyMMdd-HHmmss");
        var folder = Path.Combine(DefaultRoot, $"{stamp}_{ShortId(run.Id)}");
        Directory.CreateDirectory(folder);

        var path = Path.Combine(folder, "report.csv");
        var builder = new StringBuilder();
        builder.AppendLine(
            "RunId,TimestampUtc,SourcePath,SourceSize,Sha256,EcmsFolder,FileName,Decision,Status,Verification,Remarks,Attempts,UploadedUtc,VerifiedUtc,EcmsReportStatus,EcmsReportRemarks,LocalRoot,RelativePath");

        var timestamp = (run.FinishedUtc ?? DateTime.UtcNow).ToString("O");
        foreach (var item in run.Items.OrderBy(item => item.Candidate.EcmsFolder, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => item.Candidate.FileName, StringComparer.OrdinalIgnoreCase))
        {
            var candidate = item.Candidate;
            AppendRow(builder, new[]
            {
                run.Id,
                timestamp,
                candidate.SourcePath,
                candidate.Size.ToString(),
                candidate.Sha256,
                candidate.EcmsFolder,
                candidate.FileName,
                item.Decision.ToString(),
                item.Status.ToString(),
                item.Verification,
                item.Remarks,
                item.Attempts.ToString(),
                item.UploadedUtc?.ToString("O") ?? string.Empty,
                item.VerifiedUtc?.ToString("O") ?? string.Empty,
                item.EcmsReportStatus,
                item.EcmsReportRemarks,
                candidate.SourceRoot,
                candidate.RelativePath,
            });
        }

        await File.WriteAllTextAsync(path, builder.ToString(), Utf8WithBom, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            File.Copy(path, Path.Combine(DefaultRoot, "latest-report.csv"), overwrite: true);
        }
        catch
        {
            // The timestamped report is the important one.
        }

        return path;
    }

    /// <summary>Exports the supplied ledger rows to a user-selected CSV path.</summary>
    public static async Task WriteRecordsAsync(
        IEnumerable<EcmsUploadRecord> records,
        string path,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new StringBuilder();
        builder.AppendLine(
            "SourcePath,SourceSize,Sha256,EcmsFolder,FileName,Status,Verification,Remarks,EcmsRemarks,EcmsReportStatus,Attempts,UpdatedUtc,UploadedUtc,VerifiedUtc,RunId,LocalRoot,RelativePath");
        foreach (var record in records.OrderBy(record => record.EcmsFolder, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(record => record.FileName, StringComparer.OrdinalIgnoreCase))
        {
            AppendRow(builder, new[]
            {
                record.SourcePath,
                record.SourceSize.ToString(),
                record.Sha256,
                record.EcmsFolder,
                record.FileName,
                record.Status.ToString(),
                record.Verification,
                record.Remarks,
                record.EcmsRemarks,
                record.EcmsReportStatus,
                record.Attempts.ToString(),
                record.UpdatedUtc.ToString("O"),
                record.UploadedUtc?.ToString("O") ?? string.Empty,
                record.VerifiedUtc?.ToString("O") ?? string.Empty,
                record.RunId,
                record.LocalRoot,
                record.RelativePath,
            });
        }

        await File.WriteAllTextAsync(path, builder.ToString(), Utf8WithBom, cancellationToken)
            .ConfigureAwait(false);
    }

    private static void AppendRow(StringBuilder builder, IReadOnlyList<string> values)
    {
        for (var index = 0; index < values.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append(Escape(values[index]));
        }

        builder.AppendLine();
    }

    private static string Escape(string? value)
    {
        var text = value ?? string.Empty;
        if (text.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return text;
        }

        return '"' + text.Replace("\"", "\"\"") + '"';
    }

    private static string ShortId(string id) =>
        id.Length <= 8 ? id : id[..8];
}
