using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One row in the Final Folder preview table.</summary>
public sealed partial class FinalFolderRow : ObservableObject
{
    public string SourceFolder { get; init; } = string.Empty;

    public string TargetFolder { get; init; } = string.Empty;

    public string PdfCountText { get; init; } = "0";

    public string TransferCountText { get; init; } = "0";

    public string SkipCountText { get; init; } = "0";

    public bool IsReviewRow { get; init; }

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _notes = string.Empty;
}

/// <summary>
/// Drives the Final Folder tab: reads the mapping workbook, creates the final
/// tree, and copies or moves PDFs with duplicate protection.
/// </summary>
public sealed partial class FinalFolderViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly FinalFolderMappingReader _reader = new();
    private readonly FinalFolderPlanner _planner = new();
    private readonly FinalFolderService _service = new();

    private CancellationTokenSource? _cts;
    private FinalFolderPlan? _plan;

    public FinalFolderViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;

        var defaultMapping = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "IC_MANILA_Folder_Mapping.xlsx");
        if (File.Exists(defaultMapping))
        {
            MappingPath = defaultMapping;
        }

        if (Directory.Exists(@"E:\IC FILES"))
        {
            DestinationParentPath = @"E:\IC FILES";
        }
    }

    public ObservableCollection<FinalFolderRow> Rows { get; } = new();

    [ObservableProperty]
    private string _mappingPath = string.Empty;

    [ObservableProperty]
    private string _destinationParentPath = string.Empty;

    [ObservableProperty]
    private bool _copyFiles = true;

    [ObservableProperty]
    private bool _copyOneDuplicate;

    [ObservableProperty]
    private bool _includeReview = true;

    [ObservableProperty]
    private bool _createAllFolders = true;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _previewNote = string.Empty;

    [ObservableProperty]
    private bool _isPreviewing;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasPreview;

    [ObservableProperty]
    private bool _canStart;

    [ObservableProperty]
    private bool _canUndo;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasWarning;

    [ObservableProperty]
    private string _warningMessage = string.Empty;

    [ObservableProperty]
    private long _mappingRowCount;

    [ObservableProperty]
    private long _pdfCount;

    [ObservableProperty]
    private long _transferCount;

    [ObservableProperty]
    private long _skipCount;

    [ObservableProperty]
    private long _transferBytes;

    [ObservableProperty]
    private long _missingCount;

    [ObservableProperty]
    private long _reviewCount;

    [ObservableProperty]
    private string _finalRoot = string.Empty;

    [ObservableProperty]
    private string _reportPath = string.Empty;

    public bool IsBusy => IsPreviewing || IsRunning;

    public bool CanPreview => !IsBusy;

    public bool HasFinalRoot => !string.IsNullOrWhiteSpace(FinalRoot);

    public bool HasReport => !string.IsNullOrEmpty(ReportPath);

    public string ReportFolderPath => string.IsNullOrEmpty(ReportPath)
        ? string.Empty
        : Path.GetDirectoryName(ReportPath) ?? string.Empty;

    public string StartButtonText => CopyFiles ? "Copy files" : "Move files";

    public string MappingRowCountText => MappingRowCount.ToString("N0");

    public string PdfCountText => PdfCount.ToString("N0");

    public string TransferCountText => TransferCount.ToString("N0");

    public string SkipCountText => SkipCount.ToString("N0");

    public string TransferSizeText => FormatSize(TransferBytes);

    public string MissingCountText => MissingCount.ToString("N0");

    public string ReviewCountText => ReviewCount.ToString("N0");

    partial void OnMappingPathChanged(string value) => InvalidatePreview();

    partial void OnDestinationParentPathChanged(string value) => InvalidatePreview();

    partial void OnCopyFilesChanged(bool value)
    {
        OnPropertyChanged(nameof(StartButtonText));
        InvalidatePreview();
    }

    partial void OnCopyOneDuplicateChanged(bool value) => InvalidatePreview();

    partial void OnIncludeReviewChanged(bool value) => InvalidatePreview();

    partial void OnCreateAllFoldersChanged(bool value) => InvalidatePreview();

    partial void OnIsPreviewingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanPreview));
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanPreview));
    }

    partial void OnMappingRowCountChanged(long value) => OnPropertyChanged(nameof(MappingRowCountText));

    partial void OnPdfCountChanged(long value) => OnPropertyChanged(nameof(PdfCountText));

    partial void OnTransferCountChanged(long value) => OnPropertyChanged(nameof(TransferCountText));

    partial void OnSkipCountChanged(long value) => OnPropertyChanged(nameof(SkipCountText));

    partial void OnTransferBytesChanged(long value) => OnPropertyChanged(nameof(TransferSizeText));

    partial void OnMissingCountChanged(long value) => OnPropertyChanged(nameof(MissingCountText));

    partial void OnReviewCountChanged(long value) => OnPropertyChanged(nameof(ReviewCountText));

    partial void OnFinalRootChanged(string value) => OnPropertyChanged(nameof(HasFinalRoot));

    partial void OnReportPathChanged(string value)
    {
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(ReportFolderPath));
    }

    public void BrowseMapping(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            MappingPath = path;
        }
    }

    public void BrowseDestination(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            DestinationParentPath = path;
        }
    }

    [RelayCommand]
    private async Task PreviewAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(MappingPath))
        {
            SetError("Choose the mapping Excel file first.");
            return;
        }

        if (string.IsNullOrWhiteSpace(DestinationParentPath))
        {
            SetError("Choose the folder where FINAL FOLDER should be created.");
            return;
        }

        ClearError();
        ClearWarning();
        _plan = null;
        Rows.Clear();
        HasPreview = false;
        CanStart = false;
        CanUndo = false;
        IsPreviewing = true;
        StatusText = "Reading mapping workbook…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var mappingPath = Path.GetFullPath(MappingPath.Trim());
            var destinationParent = Path.GetFullPath(DestinationParentPath.Trim());

            var mapping = await Task.Run(() => _reader.Read(mappingPath), cts.Token);

            var progress = new Progress<FinalFolderProgress>(value =>
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (!IsPreviewing)
                    {
                        return;
                    }

                    StatusText = value.Total > 0
                        ? $"{value.Phase}… {value.Processed:N0}/{value.Total:N0}"
                        : value.Phase + "…";
                });
            });

            var plan = await Task.Run(() => _planner.BuildPlan(
                mapping,
                destinationParent,
                CopyFiles,
                CopyOneDuplicate,
                IncludeReview,
                CreateAllFolders,
                cts.Token,
                progress));

            var canUndo = await Task.Run(() => _service.HasUndo(plan.FinalRoot), cts.Token);

            await _dispatcher.EnqueueAsync(() =>
            {
                IsPreviewing = false;
                _plan = plan;
                FinalRoot = plan.FinalRoot;
                MappingRowCount = plan.MappingRowCount;
                PdfCount = plan.PdfCount;
                TransferCount = plan.TransferCount;
                TransferBytes = plan.TransferBytes;
                SkipCount = plan.SkipDuplicateCount
                    + plan.AlreadyExistsCount
                    + plan.NameCollisionCount
                    + plan.ExcludedReviewCount;
                MissingCount = plan.MissingRowCount + plan.ErrorCount;
                ReviewCount = plan.ReviewRowCount;
                CanStart = plan.TransferCount > 0;
                CanUndo = canUndo;
                HasPreview = true;
                BuildRows(plan);
                StatusText = BuildStatus(plan);

                if (plan.Warnings.Count > 0)
                {
                    SetWarning($"{plan.Warnings.Count:N0} mapping warning(s). See the preview notes/report for details.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                HasPreview = false;
                StatusText = "Preview cancelled.";
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Preview failed: {ex.Message}"));
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() => IsPreviewing = false);
        }
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (IsBusy || _plan is null || !CanStart)
        {
            return;
        }

        ClearError();
        var plan = _plan;
        CanStart = false;
        IsRunning = true;
        StatusText = plan.CopyMode ? "Copying files…" : "Moving files…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var progress = new Progress<FinalFolderProgress>(value =>
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (!IsRunning)
                    {
                        return;
                    }

                    StatusText = value.Total > 0
                        ? $"{value.Phase} {value.Processed:N0}/{value.Total:N0}"
                        : value.Phase + "…";
                });
            });

            var result = await Task.Run(() => _service.Apply(plan, progress, cts.Token));
            var canUndo = await Task.Run(() => _service.HasUndo(plan.FinalRoot), cts.Token);

            await _dispatcher.EnqueueAsync(() =>
            {
                IsRunning = false;
                ApplyRunResult(result);
                ReportPath = result.ReportPath ?? string.Empty;
                CanUndo = canUndo;
                TransferCount = 0;
                TransferBytes = 0;
                StatusText = result.IsCancelled
                    ? $"Cancelled — {result.CopiedCount:N0} copied, {result.MovedCount:N0} moved."
                    : $"Done — {result.CopiedCount:N0} copied, {result.MovedCount:N0} moved, " +
                      $"{result.SkippedCount:N0} skipped, {result.FailedCount:N0} failed.";

                PreviewNote = "Run complete. Open the report for the full file-level result.";
                if (result.FailedCount > 0)
                {
                    SetError($"{result.FailedCount:N0} file(s) failed. See the report.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() => StatusText = "Run cancelled.");
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Run failed: {ex.Message}"));
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() => IsRunning = false);
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (IsBusy || string.IsNullOrWhiteSpace(FinalRoot))
        {
            return;
        }

        ClearError();
        IsRunning = true;
        CanStart = false;
        StatusText = "Undoing last move…";

        try
        {
            var root = FinalRoot;
            var result = await Task.Run(() => _service.UndoLast(root));
            var canUndo = await Task.Run(() => _service.HasUndo(root));

            await _dispatcher.EnqueueAsync(() =>
            {
                IsRunning = false;
                _plan = null;
                Rows.Clear();
                HasPreview = false;
                TransferCount = 0;
                TransferBytes = 0;
                SkipCount = 0;
                PdfCount = 0;
                MappingRowCount = 0;
                MissingCount = 0;
                ReviewCount = 0;
                CanUndo = canUndo;
                CanStart = false;
                ReportPath = string.Empty;
                PreviewNote = "Undo complete. Preview again to rebuild the plan.";
                StatusText = result.RestoredCount == 0 && result.FailedCount == 0
                    ? "Nothing to undo."
                    : $"Undo — {result.RestoredCount:N0} restored, {result.SkippedCount:N0} skipped, {result.FailedCount:N0} failed.";
                if (result.FailedCount > 0)
                {
                    SetError($"{result.FailedCount:N0} file(s) could not be restored.");
                }
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => SetError($"Undo failed: {ex.Message}"));
        }
        finally
        {
            await _dispatcher.EnqueueAsync(() => IsRunning = false);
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

    private void BuildRows(FinalFolderPlan plan)
    {
        const int previewLimit = 2_000;
        Rows.Clear();

        foreach (var row in plan.Rows.Take(previewLimit))
        {
            Rows.Add(new FinalFolderRow
            {
                SourceFolder = row.SourceFolder,
                TargetFolder = row.TargetFolder,
                PdfCountText = row.PdfCount.ToString("N0"),
                TransferCountText = row.TransferCount.ToString("N0"),
                SkipCountText = row.SkipCount.ToString("N0"),
                Status = row.Status,
                Notes = row.Notes,
                IsReviewRow = row.IsReviewRow,
            });
        }

        PreviewNote = plan.Rows.Count > previewLimit
            ? $"Showing the first {previewLimit:N0} of {plan.Rows.Count:N0} source folders — {plan.TransferCount:N0} file(s), {FormatSize(plan.TransferBytes)} to transfer. Full detail is in the report after running."
            : BuildPreviewNote(plan);
    }

    private void ApplyRunResult(FinalFolderApplyResult result)
    {
        var byFolder = result.Items
            .GroupBy(item => item.SourceFolder, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var row in Rows)
        {
            if (!byFolder.TryGetValue(row.SourceFolder, out var items))
            {
                continue;
            }

            var transferred = items.Count(item =>
                item.Status is FinalFolderApplyStatus.Copied or FinalFolderApplyStatus.Moved);
            var failed = items.Count(item => item.Status == FinalFolderApplyStatus.Failed);
            var skipped = items.Count(item => item.Status == FinalFolderApplyStatus.Skipped);

            if (failed > 0 && transferred > 0)
            {
                row.Status = "Partial — some failed";
            }
            else if (failed > 0)
            {
                row.Status = "Failed";
            }
            else if (transferred > 0)
            {
                row.Status = "Done";
            }
            else if (skipped > 0)
            {
                row.Status = "Skipped";
            }
        }
    }

    private static string BuildStatus(FinalFolderPlan plan)
    {
        var action = plan.CopyMode ? "copy" : "move";
        return $"Preview ready — {plan.MappingRowCount:N0} mapping rows, {plan.PdfCount:N0} PDFs, " +
               $"{plan.TransferCount:N0} to {action} ({FormatSize(plan.TransferBytes)}), " +
               $"{plan.SkipDuplicateCount + plan.AlreadyExistsCount + plan.NameCollisionCount:N0} skipped.";
    }

    private static string BuildPreviewNote(FinalFolderPlan plan)
    {
        if (plan.Files.Count == 0)
        {
            return "No PDF files found in the mapped source folders.";
        }

        if (plan.TransferCount == 0)
        {
            return "No files are ready to transfer. Check duplicate/missing rows and the mapping.";
        }

        return plan.CopyMode
            ? $"{plan.TransferCount:N0} PDF(s) ({FormatSize(plan.TransferBytes)}) will be copied into FINAL FOLDER."
            : $"{plan.TransferCount:N0} PDF(s) ({FormatSize(plan.TransferBytes)}) will be moved into FINAL FOLDER.";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024 * 1024):N2} TB",
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        >= 1024 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes:N0} B",
    };

    private void InvalidatePreview()
    {
        if (IsPreviewing || IsRunning)
        {
            return;
        }

        _plan = null;
        CanStart = false;
        if (HasPreview)
        {
            PreviewNote = "Options changed — preview again before running.";
        }
    }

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

    private void SetWarning(string message)
    {
        HasWarning = true;
        WarningMessage = message;
    }

    private void ClearWarning()
    {
        HasWarning = false;
        WarningMessage = string.Empty;
    }
}
