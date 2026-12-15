using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One display row in the Scan tab's monthly summary.</summary>
public sealed class MonthlySummaryRow
{
    public string Label { get; init; } = string.Empty;

    public long Documents { get; init; }

    public long Pages { get; init; }

    public double VolumePercent { get; init; }

    public string DocumentsText => Documents.ToString("N0");

    public string PagesText => Pages.ToString("N0");
}

/// <summary>
/// Bindable state for the Scan tab's Monthly Scan Summary card. The scanner
/// accumulates counts in the background; this view model is refreshed on the
/// UI thread at a throttled cadence and once more when the scan ends.
/// </summary>
public sealed class MonthlySummaryViewModel : INotifyPropertyChanged
{
    private long _totalDocuments;
    private long _totalPages;
    private int _monthCount;
    private bool _hasRows;
    private bool _isPartial;

    public ObservableCollection<MonthlySummaryRow> Rows { get; } = new();

    public string TotalDocumentsText => _totalDocuments.ToString("N0");

    public string TotalPagesText => _totalPages.ToString("N0");

    public string MonthCountText => _monthCount.ToString("N0");

    public bool HasRows
    {
        get => _hasRows;
        private set
        {
            if (SetField(ref _hasRows, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => !HasRows;

    public bool IsPartial
    {
        get => _isPartial;
        private set => SetField(ref _isPartial, value);
    }

    public void Reset() => Update(Array.Empty<MonthlyScanRow>(), isPartial: false);

    public void Update(IReadOnlyList<MonthlyScanRow> snapshot, bool isPartial = false)
    {
        var documents = 0L;
        var pages = 0L;
        var months = 0;
        var maxDocuments = 1L;

        foreach (var row in snapshot)
        {
            documents += row.Documents;
            pages += row.Pages;
            if (!row.IsUnknown)
            {
                months++;
            }
            if (row.Documents > maxDocuments)
            {
                maxDocuments = row.Documents;
            }
        }

        SetField(ref _totalDocuments, documents, nameof(TotalDocumentsText));
        SetField(ref _totalPages, pages, nameof(TotalPagesText));
        SetField(ref _monthCount, months, nameof(MonthCountText));
        HasRows = snapshot.Count > 0;
        IsPartial = isPartial && HasRows;

        var built = new List<MonthlySummaryRow>(snapshot.Count);
        foreach (var row in snapshot)
        {
            built.Add(new MonthlySummaryRow
            {
                Label = row.Label,
                Documents = row.Documents,
                Pages = row.Pages,
                VolumePercent = row.Documents * 100.0 / maxDocuments,
            });
        }

        if (RowsMatch(built))
        {
            return;
        }

        Rows.Clear();
        foreach (var row in built)
        {
            Rows.Add(row);
        }
    }

    public void ExportCsv(string path)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Month,Documents,Pages");
        foreach (var row in Rows)
        {
            builder.Append(CsvField(row.Label))
                .Append(',')
                .Append(row.Documents)
                .Append(',')
                .Append(row.Pages)
                .AppendLine();
        }

        builder.Append("Total,")
            .Append(_totalDocuments)
            .Append(',')
            .Append(_totalPages)
            .AppendLine();

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
    }

    private bool RowsMatch(List<MonthlySummaryRow> other)
    {
        if (Rows.Count != other.Count)
        {
            return false;
        }

        for (var i = 0; i < Rows.Count; i++)
        {
            var left = Rows[i];
            var right = other[i];
            if (left.Label != right.Label
                || left.Documents != right.Documents
                || left.Pages != right.Pages)
            {
                return false;
            }
        }

        return true;
    }

    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
