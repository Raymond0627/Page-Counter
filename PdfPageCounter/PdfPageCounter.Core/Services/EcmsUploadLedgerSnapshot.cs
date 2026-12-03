using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// In-memory index of the upload ledger used while planning a large drop.
/// Loading the ledger once avoids opening a SQLite connection for every file.
/// </summary>
public sealed class EcmsUploadLedgerSnapshot
{
    private readonly Dictionary<string, EcmsUploadRecord> _bySource;
    private readonly Dictionary<string, EcmsUploadRecord> _byTarget;

    private EcmsUploadLedgerSnapshot(
        Dictionary<string, EcmsUploadRecord> bySource,
        Dictionary<string, EcmsUploadRecord> byTarget)
    {
        _bySource = bySource;
        _byTarget = byTarget;
    }

    public static EcmsUploadLedgerSnapshot Create(IEnumerable<EcmsUploadRecord> records)
    {
        var bySource = new Dictionary<string, EcmsUploadRecord>(StringComparer.OrdinalIgnoreCase);
        var byTarget = new Dictionary<string, EcmsUploadRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in records)
        {
            var sourceKey = SourceKey(record.SourcePath, record.SourceSize, record.SourceMtimeUtc);
            bySource.TryAdd(sourceKey, record);

            var targetKey = TargetKey(record.EcmsFolder, record.FileName);
            byTarget.TryAdd(targetKey, record);
        }

        return new EcmsUploadLedgerSnapshot(bySource, byTarget);
    }

    public EcmsUploadRecord? FindBySource(string sourcePath, long size, DateTime lastWriteUtc) =>
        _bySource.TryGetValue(SourceKey(sourcePath, size, lastWriteUtc), out var record) ? record : null;

    public EcmsUploadRecord? FindByTarget(string ecmsFolder, string fileName) =>
        _byTarget.TryGetValue(TargetKey(ecmsFolder, fileName), out var record) ? record : null;

    private static string SourceKey(string path, long size, DateTime lastWriteUtc) =>
        path.ToLowerInvariant() + "\n" + size + "\n" +
        lastWriteUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private static string TargetKey(string folder, string fileName) =>
        folder.ToLowerInvariant() + "\n" + fileName.ToLowerInvariant();
}
