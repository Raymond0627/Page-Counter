using System.Collections.Concurrent;
using System.Globalization;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Thread-safe, low-allocation monthly aggregation fed by the existing
/// <see cref="FolderScanner.FileProcessed"/> event. Documents and pages are
/// counted as files finish, so the Scan tab can show live totals without a
/// second pass over the folder.
/// </summary>
public sealed class MonthlyScanAccumulator
{
    private sealed class Bucket
    {
        public long Documents;
        public long Pages;
    }

    private readonly ConcurrentDictionary<int, Bucket> _buckets = new();

    public void Reset() => _buckets.Clear();

    /// <summary>
    /// Adds one scanned PDF. <paramref name="modifiedUtc"/> is the Windows
    /// Date modified captured during the scan; null groups into "Unknown".
    /// </summary>
    public void Add(DateTime? modifiedUtc, int pageCount, bool isError)
    {
        var key = 0;
        if (modifiedUtc is { } value && value != default)
        {
            var local = value.Kind switch
            {
                DateTimeKind.Utc => value.ToLocalTime(),
                DateTimeKind.Local => value,
                _ => DateTime.SpecifyKind(value, DateTimeKind.Local),
            };
            key = local.Year * 100 + local.Month;
        }

        var bucket = _buckets.GetOrAdd(key, static _ => new Bucket());
        Interlocked.Increment(ref bucket.Documents);

        if (!isError && pageCount > 0)
        {
            Interlocked.Add(ref bucket.Pages, pageCount);
        }
    }

    /// <summary>Returns a stable, chronological snapshot for the UI.</summary>
    public IReadOnlyList<MonthlyScanRow> Snapshot()
    {
        var rows = new List<MonthlyScanRow>(_buckets.Count);

        foreach (var (key, bucket) in _buckets)
        {
            var documents = Interlocked.Read(ref bucket.Documents);
            var pages = Interlocked.Read(ref bucket.Pages);

            if (key == 0)
            {
                rows.Add(new MonthlyScanRow(
                    0, 0, "Unknown", documents, pages, IsUnknown: true));
                continue;
            }

            var year = key / 100;
            var month = key % 100;
            var label = new DateTime(year, month, 1)
                .ToString("MMMM yyyy", CultureInfo.InvariantCulture);
            rows.Add(new MonthlyScanRow(year, month, label, documents, pages));
        }

        rows.Sort(static (left, right) =>
        {
            if (left.IsUnknown != right.IsUnknown)
            {
                return left.IsUnknown ? 1 : -1;
            }

            var byYear = left.Year.CompareTo(right.Year);
            return byYear != 0 ? byYear : left.Month.CompareTo(right.Month);
        });

        return rows;
    }
}
