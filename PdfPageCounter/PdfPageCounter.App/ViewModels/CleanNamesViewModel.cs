using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One row in the Clean Names preview table.</summary>
public sealed partial class CleanNameRow : ObservableObject
{
    public string SourcePath { get; init; } = string.Empty;

    public string CurrentName { get; init; } = string.Empty;

    public string ProposedName { get; init; } = string.Empty;

    public string Folder { get; init; } = string.Empty;

    public string SizeText { get; init; } = string.Empty;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _note = string.Empty;
}

/// <summary>
/// Drives the Clean Names tab: scans a folder tree for loose PDFs, previews
/// &amp; -> and, ñ -> n and optional special-character removal, applies them in
/// place, and can undo the latest run.
/// </summary>
public sealed partial class CleanNamesViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly PdfRenamePlanner _planner = new();
    private readonly PdfRenameService _service = new();

    private CancellationTokenSource? _cts;
    private RenamePlan? _plan;
    private string _lastRoot = string.Empty;

    public CleanNamesViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public ObservableCollection<CleanNameRow> Rows { get; } = new();

    [ObservableProperty]
    private string _folderPath = string.Empty;

    [ObservableProperty]
    private bool _removeSpecialCharacters = true;

    [ObservableProperty]
    private bool _leaveOnePdfExtension = true;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private bool _hasResults;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _canRename;

    [ObservableProperty]
    private bool _canUndo;

    [ObservableProperty]
    private long _pdfCount;

    [ObservableProperty]
    private long _readyCount;

    [ObservableProperty]
    private long _noChangeCount;

    [ObservableProperty]
    private long _duplicateCount;

    [ObservableProperty]
    private long _skippedCount;

    [ObservableProperty]
    private string _reportPath = string.Empty;

    public bool IsBusy => IsScanning || IsRenaming;

    public bool CanScan => !IsBusy;

    public bool HasReport => !string.IsNullOrEmpty(ReportPath);

    public string ReportFolderPath => string.IsNullOrEmpty(ReportPath)
        ? string.Empty
        : Path.GetDirectoryName(ReportPath) ?? string.Empty;

    public string PdfCountText => PdfCount.ToString("N0");

    public string ReadyCountText => ReadyCount.ToString("N0");

    public string NoChangeCountText => NoChangeCount.ToString("N0");

    public string DuplicateCountText => DuplicateCount.ToString("N0");

    public string SkippedCountText => SkippedCount.ToString("N0");

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanScan));
    }

    partial void OnIsRenamingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanScan));
    }

    partial void OnPdfCountChanged(long value) => OnPropertyChanged(nameof(PdfCountText));

    partial void OnReadyCountChanged(long value) => OnPropertyChanged(nameof(ReadyCountText));

    partial void OnNoChangeCountChanged(long value) => OnPropertyChanged(nameof(NoChangeCountText));

    partial void OnDuplicateCountChanged(long value) => OnPropertyChanged(nameof(DuplicateCountText));

    partial void OnSkippedCountChanged(long value) => OnPropertyChanged(nameof(SkippedCountText));

    partial void OnReportPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(ReportFolderPath));
    }

    partial void OnRemoveSpecialCharactersChanged(bool value)
    {
        InvalidatePreview("Special-character rule changed — scan again to refresh the preview.");
    }

    partial void OnLeaveOnePdfExtensionChanged(bool value)
    {
        InvalidatePreview("Extension rule changed — scan again to refresh the preview.");
    }

    private void InvalidatePreview(string message)
    {
        if (!HasResults || IsBusy)
        {
            return;
        }

        CanRename = false;
        StatusText = message;
    }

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
        _plan = null;
        _lastRoot = path;
        Rows.Clear();
        ResetCounts();
        HasResults = false;
        CanRename = false;
        CanUndo = false;
        ReportPath = string.Empty;
        IsScanning = true;
        StatusText = "Scanning…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var progress = new Progress<RenameProgress>(value =>
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (!IsScanning)
                    {
                        return;
                    }

                    PdfCount = value.PdfsFound;
                    StatusText = $"{value.DirectoriesSeen:N0} folders · {value.PdfsFound:N0} PDFs…";
                });
            });

            var plan = await Task.Run(() => _planner.BuildPlan(
                path,
                cts.Token,
                progress,
                RemoveSpecialCharacters,
                LeaveOnePdfExtension));
            var canUndo = await Task.Run(() => _service.HasUndo(path));

            await _dispatcher.EnqueueAsync(() =>
            {
                IsScanning = false;
                _plan = plan;
                _lastRoot = plan.RootPath;
                PdfCount = plan.PdfCount;
                ReadyCount = plan.ReadyCount;
                NoChangeCount = plan.NoChangeCount;
                DuplicateCount = plan.DuplicateCount;
                SkippedCount = plan.SkippedNonPdfCount;
                CanRename = plan.ReadyCount > 0;
                CanUndo = canUndo;
                HasResults = true;
                BuildRows(plan);
                StatusText = BuildScanStatus(plan);
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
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
    private async Task RenameAsync()
    {
        if (IsBusy || _plan is null || !CanRename)
        {
            return;
        }

        ClearError();
        var plan = _plan;
        _plan = null;
        CanRename = false;
        IsRenaming = true;
        StatusText = "Renaming…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var progress = new Progress<RenameApplyProgress>(value =>
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (!IsRenaming)
                    {
                        return;
                    }

                    StatusText = $"Renaming {value.Processed:N0}/{value.Total:N0} — {value.Renamed:N0} done";
                });
            });

            var result = await Task.Run(() => _service.Apply(plan, progress, cts.Token));
            var canUndo = await Task.Run(() => _service.HasUndo(plan.RootPath));

            await _dispatcher.EnqueueAsync(() =>
            {
                IsRenaming = false;
                ApplyRenameResult(result);
                CanUndo = canUndo;
                ReportPath = result.ReportPath ?? string.Empty;
                HasResults = true;

                StatusText = result.IsCancelled
                    ? $"Cancelled — {result.RenamedCount:N0} renamed."
                    : $"Done — {result.RenamedCount:N0} renamed, {result.SkippedCount:N0} skipped, {result.FailedCount:N0} failed.";

                if (result.FailedCount > 0)
                {
                    SetError($"{result.FailedCount:N0} file(s) could not be renamed. See the report.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                StatusText = "Rename cancelled.";
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Rename failed: {ex.Message}"));
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() => IsRenaming = false);
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var path = string.IsNullOrWhiteSpace(_lastRoot) ? FolderPath : _lastRoot;
        if (string.IsNullOrWhiteSpace(path))
        {
            SetError("Scan a folder first.");
            return;
        }

        ClearError();
        IsRenaming = true;
        CanRename = false;
        StatusText = "Undoing the last rename…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var result = await Task.Run(() => _service.UndoLast(path, cts.Token));
            var canUndo = await Task.Run(() => _service.HasUndo(path));

            await _dispatcher.EnqueueAsync(() =>
            {
                _plan = null;
                Rows.Clear();
                ResetCounts();
                HasResults = false;
                CanRename = false;
                CanUndo = canUndo;
                ReportPath = string.Empty;

                StatusText = result.IsCancelled
                    ? $"Undo cancelled — {result.RestoredCount:N0} restored."
                    : result.RestoredCount == 0 && result.FailedCount == 0
                        ? "Nothing to undo."
                        : $"Undo — {result.RestoredCount:N0} restored, {result.SkippedCount:N0} skipped, {result.FailedCount:N0} failed.";

                if (result.FailedCount > 0)
                {
                    SetError($"{result.FailedCount:N0} file(s) could not be restored. See the manifest folder.");
                }
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Undo failed: {ex.Message}"));
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() => IsRenaming = false);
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

    private void BuildRows(RenamePlan plan)
    {
        foreach (var candidate in plan.Candidates)
        {
            Rows.Add(new CleanNameRow
            {
                SourcePath = candidate.SourcePath,
                CurrentName = candidate.CurrentName,
                ProposedName = candidate.FinalName,
                Folder = candidate.DirectoryPath,
                SizeText = FormatSize(candidate.Size),
                Status = PlanStatusText(candidate.Status),
                Note = candidate.Note,
            });
        }
    }

    private void ApplyRenameResult(RenameApplyResult result)
    {
        var bySource = result.Items
            .GroupBy(item => item.SourcePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var row in Rows)
        {
            if (!bySource.TryGetValue(row.SourcePath, out var item))
            {
                continue;
            }

            row.Status = item.Status switch
            {
                RenameApplyStatus.Renamed => "Renamed",
                RenameApplyStatus.Skipped => row.Status,
                RenameApplyStatus.Failed => "Failed",
                RenameApplyStatus.Cancelled => "Cancelled",
                _ => row.Status,
            };

            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                row.Note = item.Note;
            }
        }

        ReadyCount = 0;
    }

    private void ResetCounts()
    {
        PdfCount = 0;
        ReadyCount = 0;
        NoChangeCount = 0;
        DuplicateCount = 0;
        SkippedCount = 0;
    }

    private static string BuildScanStatus(RenamePlan plan)
    {
        var parts = new List<string> { $"{plan.PdfCount:N0} PDFs" };
        if (plan.ReadyCount > 0)
        {
            parts.Add($"{plan.ReadyCount:N0} to rename");
        }
        if (plan.NoChangeCount > 0)
        {
            parts.Add($"{plan.NoChangeCount:N0} no change");
        }
        if (plan.DuplicateCount > 0)
        {
            parts.Add($"{plan.DuplicateCount:N0} duplicate");
        }
        if (plan.SkippedNonPdfCount > 0)
        {
            parts.Add($"{plan.SkippedNonPdfCount:N0} non-PDF skipped");
        }

        return "Done — " + string.Join(" · ", parts) + ".";
    }

    private static string PlanStatusText(RenameItemStatus status) => status switch
    {
        RenameItemStatus.Ready => "Ready",
        RenameItemStatus.NoChange => "No change",
        RenameItemStatus.Duplicate => "Duplicate",
        RenameItemStatus.ConflictResolved => "Conflict resolved",
        RenameItemStatus.Error => "Error",
        _ => status.ToString(),
    };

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
