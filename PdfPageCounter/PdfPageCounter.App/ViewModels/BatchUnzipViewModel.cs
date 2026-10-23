using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One row in the Batch Unzip results table.</summary>
public sealed class BatchUnzipRow
{
    public string ZipName { get; init; } = string.Empty;

    public string FullPath { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;

    public string FilesText { get; init; } = string.Empty;

    public string SizeText { get; init; } = string.Empty;

    public string OutputFolder { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public bool IsFailed { get; init; }

    public bool IsSkipped { get; init; }
}

/// <summary>
/// Drives the Batch Unzip tab: scans a folder tree, extracts every .zip into a
/// uniquely named folder beside it, deletes the original on success, and
/// streams results in as each archive is processed.
/// </summary>
public sealed partial class BatchUnzipViewModel : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly BatchUnzipService _service = new();

    private CancellationTokenSource? _cts;
    private DispatcherQueueTimer? _timer;

    private long _found;
    private long _processed;
    private long _extracted;
    private long _failed;
    private long _skipped;
    private int _dotFrame;
    private int _dotTick;

    public BatchUnzipViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _service.ZipDiscovered += _ => Interlocked.Increment(ref _found);
        _service.ItemCompleted += OnItemCompleted;
        _service.Progress += (found, processed) =>
        {
            Interlocked.Exchange(ref _found, found);
            Interlocked.Exchange(ref _processed, processed);
        };
    }

    public ObservableCollection<BatchUnzipRow> Results { get; } = new();

    [ObservableProperty]
    private string _unzipPath = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _scanningLabel = string.Empty;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _hasResults;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private long _zipsFound;

    [ObservableProperty]
    private long _extractedCount;

    [ObservableProperty]
    private long _failedCount;

    [ObservableProperty]
    private long _skippedCount;

    public string ZipsFoundText => ZipsFound.ToString("N0");

    public string ExtractedCountText => ExtractedCount.ToString("N0");

    public string FailedCountText => FailedCount.ToString("N0");

    public string SkippedCountText => SkippedCount.ToString("N0");

    partial void OnZipsFoundChanged(long value) => OnPropertyChanged(nameof(ZipsFoundText));

    partial void OnExtractedCountChanged(long value) => OnPropertyChanged(nameof(ExtractedCountText));

    partial void OnFailedCountChanged(long value) => OnPropertyChanged(nameof(FailedCountText));

    partial void OnSkippedCountChanged(long value) => OnPropertyChanged(nameof(SkippedCountText));

    public void BrowseSelected(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            UnzipPath = folderPath;
        }
    }

    [RelayCommand]
    private async Task RunUnzipAsync()
    {
        if (IsScanning)
        {
            return;
        }

        var path = NetworkPathValidator.Normalize(UnzipPath);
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
        Results.Clear();
        HasResults = false;
        Interlocked.Exchange(ref _found, 0);
        Interlocked.Exchange(ref _processed, 0);
        Interlocked.Exchange(ref _extracted, 0);
        Interlocked.Exchange(ref _failed, 0);
        Interlocked.Exchange(ref _skipped, 0);
        ZipsFound = 0;
        ExtractedCount = 0;
        FailedCount = 0;
        SkippedCount = 0;
        _dotFrame = 0;
        _dotTick = 0;

        UnzipPath = path;
        IsScanning = true;
        ScanningLabel = "Working.";
        StatusText = "Looking for .zip files…";
        StartTimer();

        var cts = new CancellationTokenSource();
        _cts = cts;

        try
        {
            var result = await _service.RunAsync(path, cts.Token);

            await _dispatcher.EnqueueAsync(() =>
            {
                IsScanning = false;
                HasResults = true;

                if (result.IsCancelled)
                {
                    StatusText = $"Cancelled — {result.Items.Count:N0} zip(s) processed; running zips were left in place.";
                }
                else
                {
                    StatusText = $"Done — {result.Items.Count:N0} zip(s): {result.ExtractedCount:N0} extracted, " +
                                 $"{result.FailedCount:N0} failed, {result.SkippedCount:N0} skipped.";
                }

                ZipsFound = Interlocked.Read(ref _found);
                ExtractedCount = result.ExtractedCount;
                FailedCount = result.FailedCount;
                SkippedCount = result.SkippedCount;
            });
        }
        finally
        {
            StopTimer();
            await _dispatcher.EnqueueAsync(() => IsScanning = false);
        }
    }

    [RelayCommand]
    private void CancelUnzip()
    {
        if (IsScanning && _cts != null)
        {
            ScanningLabel = "Stopping.";
            StatusText = "Cancelling…";
            _cts.Cancel();
        }
    }

    private void OnItemCompleted(BatchUnzipItem item)
    {
        _dispatcher.TryEnqueue(() =>
        {
            Results.Add(new BatchUnzipRow
            {
                ZipName = item.ZipName,
                FullPath = item.ZipPath,
                Status = BatchUnzipResult.StatusText(item.Status),
                FilesText = item.FileCount.ToString("N0"),
                SizeText = FormatSize(item.SizeBytes),
                OutputFolder = item.OutputFolder ?? string.Empty,
                Error = item.Error ?? string.Empty,
                IsFailed = item.IsFailure,
                IsSkipped = item.IsSkipped,
            });
            HasResults = true;
        });

        if (item.Status is BatchUnzipStatus.Extracted or BatchUnzipStatus.ExtractedZipKept)
        {
            Interlocked.Increment(ref _extracted);
        }
        else if (item.Status == BatchUnzipStatus.Failed)
        {
            Interlocked.Increment(ref _failed);
        }
        else
        {
            Interlocked.Increment(ref _skipped);
        }
    }

    private void StartTimer()
    {
        _timer = _dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.IsRepeating = true;
        _timer.Tick += (_, _) => RefreshLive();
        _timer.Start();
    }

    private void StopTimer()
    {
        if (_timer != null)
        {
            _timer.Stop();
            _timer = null;
        }
    }

    private void RefreshLive()
    {
        if (!IsScanning)
        {
            return;
        }

        if (++_dotTick % 5 == 0)
        {
            _dotFrame = (_dotFrame + 1) % 3;
        }

        ScanningLabel = "Working" + new string('.', _dotFrame + 1);

        var found = Interlocked.Read(ref _found);
        var processed = Interlocked.Read(ref _processed);
        ZipsFound = found;
        ExtractedCount = Interlocked.Read(ref _extracted);
        FailedCount = Interlocked.Read(ref _failed);
        SkippedCount = Interlocked.Read(ref _skipped);
        StatusText = $"{found:N0} zip(s) found · {processed:N0} processed";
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
