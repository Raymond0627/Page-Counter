using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One folder row in the No-PDF Folders preview table.</summary>
public sealed partial class NoPdfFolderRow : ObservableObject
{
    public string FullPath { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Location { get; init; } = string.Empty;

    public string SubfolderCountText { get; init; } = string.Empty;

    public string FileCountText { get; init; } = string.Empty;

    public string SizeText { get; init; } = string.Empty;

    [ObservableProperty]
    private string _status = string.Empty;
}

/// <summary>
/// Drives the No-PDF Folders tab: finds the topmost folders that contain no PDF
/// files anywhere in their subtree, previews what deleting them would remove,
/// and deletes them after confirmation.
/// </summary>
public sealed partial class NoPdfFoldersViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly NoPdfFolderScanner _scanner = new();
    private readonly NoPdfFolderDeleter _deleter = new();

    private CancellationTokenSource? _cts;
    private NoPdfScanResult? _scan;

    public NoPdfFoldersViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public ObservableCollection<NoPdfFolderRow> Rows { get; } = new();

    [ObservableProperty]
    private string _folderPath = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isDeleting;

    [ObservableProperty]
    private bool _hasResults;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _canDelete;

    [ObservableProperty]
    private long _scannedFolderCount;

    [ObservableProperty]
    private long _folderCount;

    [ObservableProperty]
    private long _subfolderCount;

    [ObservableProperty]
    private long _fileCount;

    [ObservableProperty]
    private long _totalBytes;

    public bool IsBusy => IsScanning || IsDeleting;

    public bool CanScan => !IsBusy;

    public string ScannedFolderCountText => ScannedFolderCount.ToString("N0");

    public string FolderCountText => FolderCount.ToString("N0");

    public string SubfolderCountText => SubfolderCount.ToString("N0");

    public string FileCountText => FileCount.ToString("N0");

    public string TotalSizeText => FormatSize(TotalBytes);

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanScan));
    }

    partial void OnIsDeletingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanScan));
    }

    partial void OnScannedFolderCountChanged(long value) => OnPropertyChanged(nameof(ScannedFolderCountText));

    partial void OnFolderCountChanged(long value) => OnPropertyChanged(nameof(FolderCountText));

    partial void OnSubfolderCountChanged(long value) => OnPropertyChanged(nameof(SubfolderCountText));

    partial void OnFileCountChanged(long value) => OnPropertyChanged(nameof(FileCountText));

    partial void OnTotalBytesChanged(long value) => OnPropertyChanged(nameof(TotalSizeText));

    public void BrowseSelected(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            FolderPath = folderPath;
        }
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var path = NetworkPathValidator.Normalize(FolderPath);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetError("Please browse to a folder or enter a path.");
            return;
        }

        var validationError = NetworkPathValidator.Validate(path);
        if (validationError != null)
        {
            SetError(validationError);
            return;
        }

        var reachabilityError = NetworkPathValidator.CheckReachability(path);
        if (reachabilityError != null)
        {
            SetError(reachabilityError);
            return;
        }

        ClearError();
        FolderPath = path;
        _scan = null;
        Rows.Clear();
        ResetTotals();
        HasResults = false;
        CanDelete = false;
        IsScanning = true;
        StatusText = "Scanning…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            void OnProgress(NoPdfScanProgress value) => _dispatcher.TryEnqueue(() =>
            {
                if (!IsScanning)
                {
                    return;
                }

                ScannedFolderCount = value.FoldersScanned;
                StatusText = $"{value.FoldersScanned:N0} folders scanned · {value.PdfFilesFound:N0} PDFs found…";
            });

            var result = await Task.Run(() => _scanner.Scan(path, cts.Token, OnProgress));

            await _dispatcher.EnqueueAsync(() =>
            {
                IsScanning = false;
                ApplyScanResult(result);
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                IsScanning = false;
                HasResults = false;
                StatusText = "Scan cancelled.";
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Scan failed: {ex.Message}"));
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() => IsScanning = false);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (IsBusy || _scan is null || Rows.Count == 0)
        {
            return;
        }

        ClearError();
        var folders = _scan.Folders.ToList();
        IsDeleting = true;
        CanDelete = false;
        StatusText = "Deleting…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            void OnProgress(int completed, int total) => _dispatcher.TryEnqueue(() =>
            {
                if (IsDeleting)
                {
                    StatusText = $"Deleting {completed:N0}/{total:N0}…";
                }
            });

            var result = await Task.Run(() => _deleter.Delete(folders, cts.Token, OnProgress));

            await _dispatcher.EnqueueAsync(() =>
            {
                IsDeleting = false;
                ApplyDeleteResult(result);
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                IsDeleting = false;
                StatusText = "Delete cancelled.";
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Delete failed: {ex.Message}"));
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() =>
            {
                IsDeleting = false;
                CanDelete = _scan is not null && Rows.Count > 0;
            });
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsBusy)
        {
            return;
        }

        StatusText = "Cancelling…";
        _cts?.Cancel();
    }

    private void ApplyScanResult(NoPdfScanResult result)
    {
        _scan = result;
        ScannedFolderCount = result.FoldersScanned;
        HasResults = true;

        foreach (var folder in result.Folders)
        {
            Rows.Add(new NoPdfFolderRow
            {
                FullPath = folder.FullPath,
                Name = folder.Name,
                Location = Path.GetDirectoryName(folder.FullPath) ?? string.Empty,
                SubfolderCountText = folder.SubfolderCount.ToString("N0"),
                FileCountText = folder.FileCount.ToString("N0"),
                SizeText = FormatSize(folder.TotalBytes),
            });
        }

        RefreshTotals();
        CanDelete = !result.IsCancelled && Rows.Count > 0;
        StatusText = BuildScanStatus(result);
    }

    private void ApplyDeleteResult(NoPdfDeleteResult result)
    {
        var byPath = result.Items
            .GroupBy(item => item.FolderPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var deletedPaths = new List<string>();

        for (var index = Rows.Count - 1; index >= 0; index--)
        {
            var row = Rows[index];
            if (!byPath.TryGetValue(row.FullPath, out var item))
            {
                continue;
            }

            switch (item.Status)
            {
                case NoPdfDeleteStatus.Deleted:
                    deletedPaths.Add(row.FullPath);
                    Rows.RemoveAt(index);
                    break;
                case NoPdfDeleteStatus.SkippedContainsPdf:
                    row.Status = "Skipped — now contains a PDF";
                    break;
                case NoPdfDeleteStatus.Failed:
                    row.Status = string.IsNullOrWhiteSpace(item.Note) ? "Failed" : $"Failed — {item.Note}";
                    break;
            }
        }

        if (_scan is not null && deletedPaths.Count > 0)
        {
            var removed = deletedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _scan.Folders.RemoveAll(folder => removed.Contains(folder.FullPath));
        }

        RefreshTotals();
        CanDelete = Rows.Count > 0;

        var freed = FormatSize(result.TotalBytesDeleted);
        var summary = result.IsCancelled
            ? $"Delete cancelled — {result.DeletedCount:N0} folder(s) removed, {result.TotalFilesDeleted:N0} file(s) deleted."
            : $"Deleted {result.DeletedCount:N0} folder(s) — {result.TotalFilesDeleted:N0} non-PDF file(s), {freed} freed.";

        if (result.SkippedCount > 0)
        {
            summary += $" {result.SkippedCount:N0} skipped because a PDF appeared.";
        }

        if (result.FailedCount > 0)
        {
            summary += $" {result.FailedCount:N0} could not be deleted.";
            SetError($"{result.FailedCount:N0} folder(s) could not be deleted. See the Status column for details.");
        }

        if (Rows.Count == 0)
        {
            summary += " No folders without PDFs remain.";
        }

        StatusText = summary;
    }

    private void RefreshTotals()
    {
        FolderCount = _scan?.FolderCount ?? 0;
        SubfolderCount = _scan?.SubfolderCount ?? 0;
        FileCount = _scan?.FileCount ?? 0;
        TotalBytes = _scan?.TotalBytes ?? 0;
    }

    private void ResetTotals()
    {
        ScannedFolderCount = 0;
        FolderCount = 0;
        SubfolderCount = 0;
        FileCount = 0;
        TotalBytes = 0;
    }

    private static string BuildScanStatus(NoPdfScanResult result)
    {
        var scanned = $"{result.FoldersScanned:N0} folders scanned";

        if (result.IsCancelled)
        {
            return $"Scan cancelled — {result.FolderCount:N0} candidate folder(s) found in {scanned}.";
        }

        if (result.FolderCount == 0)
        {
            return $"No folders without PDFs were found — {scanned}.";
        }

        var status = $"Done — {result.FolderCount:N0} folder(s) without PDFs · " +
                     $"{result.SubfolderCount:N0} subfolder(s) · " +
                     $"{result.FileCount:N0} non-PDF file(s) ({FormatSize(result.TotalBytes)}) · " +
                     $"{scanned}.";

        if (result.SkippedFolders > 0)
        {
            status += $" {result.SkippedFolders:N0} unreadable folder(s) were protected and not suggested.";
        }

        return status;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        >= 1024 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes:N0} B",
    };

    private void SetError(string message)
    {
        HasError = true;
        ErrorMessage = message;
    }

    private void ClearError()
    {
        HasError = false;
        ErrorMessage = string.Empty;
    }
}
