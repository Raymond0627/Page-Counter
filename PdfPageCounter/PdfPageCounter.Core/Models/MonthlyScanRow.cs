namespace PdfPageCounter.Core.Models;

/// <summary>
/// One month in the Scan tab's monthly summary. <see cref="Documents"/> counts
/// every PDF found (including errors and zipped PDFs); <see cref="Pages"/> sums
/// the pages successfully counted for that month.
/// </summary>
public sealed record MonthlyScanRow(
    int Year,
    int Month,
    string Label,
    long Documents,
    long Pages,
    bool IsUnknown = false);
