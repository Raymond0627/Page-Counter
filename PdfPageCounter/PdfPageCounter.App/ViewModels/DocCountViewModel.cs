using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One row in the Renumber preview table.</summary>
public sealed partial class DocCountRow : ObservableObject
{
    public string SourcePath { get; init; } = string.Empty;

    public string CurrentName { get; init; } = string.Empty;

    public string ProposedName { get; init; } = string.Empty;

    public string Folder { get; init; } = string.Empty;

    public string SizeText { get; init; } = string.Empty;

    public string PageCountText { get; init; } = "—";

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _note = string.Empty;
}

/// <summary>
/// Drives the Renumber tab: groups PDFs by date/division/company, keeps unique
/// document counts, and renumbers only colliding counts.
/// </summary>
public sealed partial class DocCountViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly PdfRenameService _service;

    private CancellationTokenSource? _cts;
    private RenamePlan? _plan;
    private string _lastRoot = string.Empty;

    public DocCountViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _service = new PdfRenameService(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumeedPcount",
            "doc-counts"));
    }

    public ObservableCollection<DocCountRow> Rows { get; } = new();

    [ObservableProperty]
    private string _folderPath = string.Empty;

    /// <summary>
    /// Off = fast size + modified-time duplicate check. On = read sampled
    /// content fingerprints (slower, but better for non-backup folders).
    /// </summary>
    [ObservableProperty]
    private bool _verifyContent;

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

    [ObservableProperty]
    private string _previewNote = string.Empty;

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
        PreviewNote = string.Empty;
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
                    StatusText = value.Phase switch
                    {
                        "Fingerprinting" =>
                            $"Verifying duplicate candidates… {value.ProcessedGroups:N0}/{value.TotalGroups:N0} files",
                        "Analyzing" =>
                            $"Analyzing duplicate counts… {value.ProcessedGroups:N0}/{value.TotalGroups:N0} groups",
                        _ =>
                            $"{value.DirectoriesSeen:N0} folders · {value.PdfsFound:N0} PDFs…",
                    };
                });
            });

            var planner = new DocCountPlanner(VerifyContent);
            var plan = await Task.Run(() => planner.BuildPlan(path, cts.Token, progress));
            var canUndo = await Task.Run(() => _service.HasUndo(path));

            await _dispatcher.EnqueueAsync(() =>
            {
                IsScanning = false;
                _plan = plan;
                _lastRoot = plan.RootPath;
                PdfCount = plan.TotalPdfsSeen;
                ReadyCount = plan.ReadyCount;
                NoChangeCount = plan.NoChangeCount;
                DuplicateCount = plan.DuplicateCount;
                SkippedCount = plan.SkippedCount;
                CanRename = plan.ReadyCount > 0;
                CanUndo = canUndo;
                HasResults = true;
                BuildRows(plan);
                StatusText = BuildScanStatus(plan);

                if (plan.ErrorCount > 0)
                {
                    SetError($"{plan.ErrorCount:N0} file(s) could not be renumbered. See the preview and report.");
                }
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
        StatusText = "Renumbering…";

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

                    StatusText = $"Renumbering {value.Processed:N0}/{value.Total:N0} — {value.Renamed:N0} done";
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
                    ? $"Cancelled — {result.RenamedCount:N0} renumbered."
                    : $"Done — {result.RenamedCount:N0} renumbered, {result.SkippedCount:N0} skipped, {result.FailedCount:N0} failed.";

                if (result.FailedCount > 0)
                {
                    SetError($"{result.FailedCount:N0} file(s) could not be renumbered. See the report.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() => StatusText = "Renumber cancelled.");
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Renumber failed: {ex.Message}"));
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
        StatusText = "Undoing the last renumber…";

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
        const int previewLimit = 2_000;

        Rows.Clear();
        var changed = plan.Candidates
            .Where(candidate => candidate.Status != RenameItemStatus.NoChange)
            .ToList();

        foreach (var candidate in changed.Take(previewLimit))
        {
            Rows.Add(new DocCountRow
            {
                SourcePath = candidate.SourcePath,
                CurrentName = candidate.CurrentName,
                ProposedName = candidate.FinalName,
                Folder = candidate.DirectoryPath,
                SizeText = FormatSize(candidate.Size),
                PageCountText = candidate.PageCount >= 0
                    ? candidate.PageCount.ToString("N0")
                    : "—",
                Status = PlanStatusText(candidate.Status),
                Note = candidate.Note,
            });
        }

        PreviewNote = changed.Count == 0
            ? "No filename changes are needed."
            : changed.Count > previewLimit
                ? $"Showing the first {previewLimit:N0} of {changed.Count:N0} changed files. Summary counts are complete; the full list is written to the report after Renumber."
                : $"Showing all {changed.Count:N0} changed files.";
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
                RenameApplyStatus.Renamed => "Renumbered",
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
        var parts = new List<string> { $"{plan.TotalPdfsSeen:N0} PDFs seen" };
        if (plan.ReadyCount > 0)
        {
            parts.Add($"{plan.ReadyCount:N0} to renumber");
        }
        if (plan.NoChangeCount > 0)
        {
            parts.Add($"{plan.NoChangeCount:N0} no change");
        }
        if (plan.DuplicateCount > 0)
        {
            parts.Add($"{plan.DuplicateCount:N0} duplicate");
        }
        if (plan.SkippedCount > 0)
        {
            parts.Add($"{plan.SkippedCount:N0} skipped");
        }

        return "Done — " + string.Join(" · ", parts) + ".";
    }

    private static string PlanStatusText(RenameItemStatus status) => status switch
    {
        RenameItemStatus.Ready => "Renumber",
        RenameItemStatus.NoChange => "No change",
        RenameItemStatus.Duplicate => "Duplicate (skip)",
        RenameItemStatus.ConflictResolved => "Renumber",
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
