using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.ViewModels;

/// <summary>
/// Drives the Flatten tab: copies a folder tree to a sibling destination and
/// turns signed/structured PDFs into clean image-only PDFs for ECMS.
/// </summary>
public sealed partial class FlattenViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly PdfFlattenService _service = new();
    private CancellationTokenSource? _cts;

    public FlattenViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public ObservableCollection<string> Failures { get; } = new();

    [ObservableProperty]
    private string _sourceFolder = string.Empty;

    [ObservableProperty]
    private string _destinationFolder = string.Empty;

    [ObservableProperty]
    private bool _flattenAllPdfs;

    [ObservableProperty]
    private bool _copyNonPdfFiles = true;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasCompleted;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _statusText = "Choose a source folder, then start.";

    [ObservableProperty]
    private string _currentFile = string.Empty;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private long _totalFiles;

    [ObservableProperty]
    private long _processedFiles;

    [ObservableProperty]
    private long _flattenedCount;

    [ObservableProperty]
    private long _copiedCount;

    [ObservableProperty]
    private long _skippedCount;

    [ObservableProperty]
    private long _failedCount;

    public bool CanStart => !IsRunning;

    public bool CanCancel => IsRunning;

    public string ProgressText => $"{ProcessedFiles:N0} / {TotalFiles:N0}";

    public string FlattenedCountText => FlattenedCount.ToString("N0");

    public string CopiedCountText => CopiedCount.ToString("N0");

    public string SkippedCountText => SkippedCount.ToString("N0");

    public string FailedCountText => FailedCount.ToString("N0");

    partial void OnSourceFolderChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            (string.IsNullOrWhiteSpace(DestinationFolder) ||
             DestinationFolder.EndsWith("_FLATTENED", StringComparison.OrdinalIgnoreCase)))
        {
            DestinationFolder = BuildDefaultDestination(value);
        }
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanCancel));
    }

    partial void OnProcessedFilesChanged(long value) => OnPropertyChanged(nameof(ProgressText));

    partial void OnTotalFilesChanged(long value) => OnPropertyChanged(nameof(ProgressText));

    partial void OnFlattenedCountChanged(long value) => OnPropertyChanged(nameof(FlattenedCountText));

    partial void OnCopiedCountChanged(long value) => OnPropertyChanged(nameof(CopiedCountText));

    partial void OnSkippedCountChanged(long value) => OnPropertyChanged(nameof(SkippedCountText));

    partial void OnFailedCountChanged(long value) => OnPropertyChanged(nameof(FailedCountText));

    [RelayCommand]
    private async Task StartAsync()
    {
        if (IsRunning)
        {
            return;
        }

        ClearError();
        Failures.Clear();
        HasCompleted = false;
        FlattenedCount = 0;
        CopiedCount = 0;
        SkippedCount = 0;
        FailedCount = 0;
        ProcessedFiles = 0;
        TotalFiles = 0;
        Progress = 0;
        IsRunning = true;
        StatusText = "Preparing the copy…";

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var progress = new Progress<PdfFlattenProgress>(value =>
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (!IsRunning)
                    {
                        return;
                    }

                    ProcessedFiles = value.Processed;
                    TotalFiles = value.Total;
                    FlattenedCount = value.Flattened;
                    CopiedCount = value.Copied;
                    SkippedCount = value.Skipped;
                    FailedCount = value.Failed;
                    CurrentFile = value.CurrentFile;
                    Progress = value.Total > 0
                        ? value.Processed * 100.0 / value.Total
                        : 0;
                    StatusText = $"Flattening {value.Processed:N0}/{value.Total:N0} — " +
                                 $"{value.Flattened:N0} flattened";
                });
            });

            var result = await Task.Run(() => _service.Run(
                SourceFolder,
                DestinationFolder,
                FlattenAllPdfs,
                CopyNonPdfFiles,
                progress,
                cts.Token));

            await _dispatcher.EnqueueAsync(() =>
            {
                FlattenedCount = result.Flattened;
                CopiedCount = result.Copied;
                SkippedCount = result.Skipped;
                FailedCount = result.Failed;
                ProcessedFiles = result.TotalFiles;
                TotalFiles = result.TotalFiles;
                Progress = result.TotalFiles > 0 ? 100 : 0;
                HasCompleted = true;

                foreach (var failure in result.Failures.Take(200))
                {
                    Failures.Add($"{failure.RelativePath} — {failure.Error}");
                }

                if (result.IsCancelled)
                {
                    StatusText = $"Stopped — {result.Flattened:N0} flattened, " +
                                 $"{result.Copied:N0} copied.";
                }
                else
                {
                    StatusText = $"Done — {result.Flattened:N0} flattened, " +
                                 $"{result.Copied:N0} copied, {result.Skipped:N0} skipped, " +
                                 $"{result.Failed:N0} failed.";
                }

                if (result.Failed > 0)
                {
                    SetError($"{result.Failed:N0} file(s) could not be flattened; " +
                             "their original copies were kept in the destination.");
                }
            });
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                StatusText = "Flattening stopped.";
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                HasCompleted = false;
                SetError($"Flattening failed: {ex.Message}");
            });
        }
        finally
        {
            _cts = null;
            await _dispatcher.EnqueueAsync(() =>
            {
                IsRunning = false;
                CurrentFile = string.Empty;
            });
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsRunning)
        {
            return;
        }

        StatusText = "Cancelling…";
        _cts?.Cancel();
    }

    [RelayCommand]
    private void OpenDestination()
    {
        if (string.IsNullOrWhiteSpace(DestinationFolder))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{DestinationFolder}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            SetError($"Could not open the destination: {ex.Message}");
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

    private static string BuildDefaultDestination(string source)
    {
        try
        {
            var full = Path.GetFullPath(source.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full + "_FLATTENED";
        }
        catch
        {
            return source.TrimEnd('\\', '/') + "_FLATTENED";
        }
    }
}
