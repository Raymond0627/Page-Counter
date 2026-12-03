using System.Collections.Concurrent;
using System.Diagnostics;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Drives a complete ECMS upload run: ensure folders, upload PDFs with
/// retries, verify them by listing the ECMS folders, and write the CSV report.
/// </summary>
public sealed class EcmsUploadService
{
    private readonly EcmsApiClient _api;
    private readonly EcmsUploadLedger _ledger;
    private readonly EcmsUploadScanner _scanner;
    private readonly EcmsUploadPlanner _planner;
    private readonly EcmsUploadReportWriter _reportWriter;
    private readonly ConcurrentDictionary<string, Lazy<Task<EcmsFolderResult>>> _folderCache =
        new(StringComparer.OrdinalIgnoreCase);

    public EcmsUploadService(
        EcmsApiClient api,
        EcmsUploadLedger ledger,
        EcmsConnectionOptions options)
    {
        _api = api;
        _ledger = ledger;
        Options = options;
        _scanner = new EcmsUploadScanner();
        _planner = new EcmsUploadPlanner(ledger);
        _reportWriter = new EcmsUploadReportWriter();
    }

    public EcmsConnectionOptions Options { get; }

    public event Action<EcmsUploadWorkItem>? ItemChanged;

    public event Action<EcmsUploadProgress>? ProgressChanged;

    public event Action<string>? Warning;

    // --------------------------------------------------------------------
    // Preparation
    // --------------------------------------------------------------------

    public async Task<EcmsUploadRun> PrepareAsync(
        IReadOnlyList<string> droppedPaths,
        string destination,
        CancellationToken cancellationToken = default)
    {
        var scan = await Task.Run(
            () => _scanner.Scan(
                droppedPaths,
                destination,
                Options.PreserveDroppedFolderName,
                cancellationToken,
                progress => ProgressChanged?.Invoke(progress)),
            cancellationToken).ConfigureAwait(false);

        var run = new EcmsUploadRun
        {
            Destination = EcmsPath.Normalize(destination),
            DroppedPaths = scan.DroppedRoots,
            Warnings = scan.Warnings.ToList(),
        };

        foreach (var warning in scan.Warnings)
        {
            Warning?.Invoke(warning);
        }

        var items = await _planner.PlanAsync(
            scan.Candidates,
            run.Id,
            Options,
            new DelegateProgress<EcmsUploadProgress>(progress => ProgressChanged?.Invoke(progress)),
            cancellationToken).ConfigureAwait(false);

        run.Items.AddRange(items);
        await _ledger.CreateRunAsync(run, cancellationToken).ConfigureAwait(false);
        await PreflightExistingFilesAsync(run, cancellationToken).ConfigureAwait(false);
        return run;
    }

    /// <summary>
    /// Lists each target ECMS folder once before uploading and marks filenames
    /// that are already present as AlreadyInEcms. This avoids one rejected
    /// upload request per existing document, especially when another laptop
    /// previously uploaded the same network folder.
    /// </summary>
    private async Task PreflightExistingFilesAsync(
        EcmsUploadRun run,
        CancellationToken cancellationToken)
    {
        var candidates = run.Items
            .Where(item => item.Decision is EcmsUploadDecision.Upload or EcmsUploadDecision.Retry)
            .ToList();
        if (candidates.Count == 0)
        {
            return;
        }

        var folders = candidates
            .GroupBy(item => item.Candidate.EcmsFolder, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var folderIndex = 0;

        foreach (var group in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            folderIndex++;
            ProgressChanged?.Invoke(new EcmsUploadProgress
            {
                Phase = "Checking ECMS",
                Processed = folderIndex,
                Total = folders.Count,
                CurrentFile = group.Key,
                Message = $"Checking ECMS folder {folderIndex:N0}/{folders.Count:N0}…",
            });

            IReadOnlyList<EcmsFolderEntry> entries;
            try
            {
                entries = await _api.ListFolderAsync(group.Key, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Missing folder or a transient listing failure: let the normal
                // upload path create/upload and handle any duplicate response.
                continue;
            }

            var existingNames = entries
                .Where(entry => entry.IsDocument)
                .Select(entry => entry.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (existingNames.Count == 0)
            {
                continue;
            }

            var newRecords = new List<EcmsUploadRecord>();
            var newRecordItems = new List<EcmsUploadWorkItem>();

            foreach (var item in group)
            {
                if (!existingNames.Contains(item.Candidate.FileName))
                {
                    continue;
                }

                item.Decision = EcmsUploadDecision.AlreadyInEcms;
                item.Status = EcmsUploadStatus.AlreadyInEcms;
                item.Progress = 100;
                item.Verification = "Found";
                item.Message = "Already present in ECMS — skipped before upload.";
                item.Remarks = string.Empty;
                RaiseItemChanged(item);

                if (item.LedgerId > 0)
                {
                    await UpdateLedgerAsync(
                        item,
                        run,
                        EcmsUploadStatus.AlreadyInEcms,
                        "Found",
                        item.Message,
                        string.Empty,
                        cancellationToken,
                        computeHashIfMissing: false).ConfigureAwait(false);
                }
                else
                {
                    // Batch the new rows per folder. Inserting one connection
                    // per document would dominate the check time on large drops.
                    newRecords.Add(CreateRecord(
                        item,
                        run,
                        EcmsUploadStatus.AlreadyInEcms,
                        "Found",
                        item.Message,
                        string.Empty,
                        computeHashIfMissing: false));
                    newRecordItems.Add(item);
                }
            }

            if (newRecords.Count > 0)
            {
                var ids = await _ledger.UpsertManyAsync(newRecords, cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < ids.Count; i++)
                {
                    newRecordItems[i].LedgerId = ids[i];
                }
            }
        }
    }

    public EcmsUploadRun CreateRetryRun(
        IEnumerable<EcmsUploadWorkItem> sourceItems,
        string destination)
    {
        var run = new EcmsUploadRun
        {
            Destination = EcmsPath.Normalize(destination),
            DroppedPaths = sourceItems
                .Select(item => item.Candidate.SourceRoot)
                .Where(root => !string.IsNullOrWhiteSpace(root))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };

        foreach (var item in sourceItems)
        {
            if (item.Status is not (EcmsUploadStatus.Failed or EcmsUploadStatus.Interrupted or EcmsUploadStatus.Cancelled))
            {
                continue;
            }

            var retry = new EcmsUploadWorkItem(item.Candidate)
            {
                LedgerId = item.LedgerId,
                Decision = EcmsUploadDecision.Retry,
                Status = EcmsUploadStatus.Queued,
                Progress = 0,
                Message = "Queued for retry.",
                Remarks = item.Remarks,
                Verification = item.Verification,
                EcmsReportStatus = item.EcmsReportStatus,
                EcmsReportRemarks = item.EcmsReportRemarks,
                ReportConflict = item.ReportConflict,
                Attempts = item.Attempts,
                UploadedUtc = item.UploadedUtc,
                VerifiedUtc = item.VerifiedUtc,
            };
            run.Items.Add(retry);
        }

        return run;
    }

    // --------------------------------------------------------------------
    // Run
    // --------------------------------------------------------------------

    public async Task<EcmsUploadSummary> StartAsync(
        EcmsUploadRun run,
        CancellationToken cancellationToken = default)
    {
        var cancelled = false;
        run.FinishedUtc = null;
        ResetFolderCache();
        await _ledger.CreateRunAsync(run, cancellationToken).ConfigureAwait(false);

        try
        {
            await VerifyPreviouslyUploadedAsync(run, cancellationToken).ConfigureAwait(false);
            await UploadQueuedAsync(run, cancellationToken).ConfigureAwait(false);
            if (Options.VerifyAfterUpload)
            {
                await VerifyFoldersAsync(run, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            cancelled = cancellationToken.IsCancellationRequested;
            Warning?.Invoke($"The upload run stopped: {ex.Message}");
        }

        MarkRemainingCancelled(run);
        run.FinishedUtc = DateTime.UtcNow;

        var summary = BuildSummary(run, cancelled);
        try
        {
            var reportPath = await _reportWriter.WriteAsync(run, CancellationToken.None).ConfigureAwait(false);
            run.ReportPath = reportPath;
            summary = BuildSummary(run, cancelled, reportPath);
        }
        catch (Exception ex)
        {
            Warning?.Invoke($"Could not write the upload report: {ex.Message}");
        }

        try
        {
            await _ledger.FinishRunAsync(run, summary, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // The report and ledger rows are already written; a run-summary
            // update failure must not hide the upload result.
        }

        return summary;
    }

    private async Task UploadQueuedAsync(EcmsUploadRun run, CancellationToken cancellationToken)
    {
        var queue = run.Items
            .Where(item => item.NeedsUpload && item.Status == EcmsUploadStatus.Queued)
            .ToList();

        if (queue.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(
            queue,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Options.Concurrency, 1, 8),
                CancellationToken = cancellationToken,
            },
            async (item, token) => await UploadOneAsync(run, item, token).ConfigureAwait(false))
            .ConfigureAwait(false);
    }

    private async Task UploadOneAsync(
        EcmsUploadRun run,
        EcmsUploadWorkItem item,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            await MarkCancelledAsync(item, run, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!File.Exists(item.Candidate.SourcePath))
        {
            await MarkFailedAsync(
                item,
                run,
                "Source file no longer exists.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        EcmsFolderResult folder;
        try
        {
            folder = await EnsureFolderCachedAsync(item.Candidate.EcmsFolder, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await MarkCancelledAsync(item, run, CancellationToken.None).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            await MarkFailedAsync(
                item,
                run,
                $"Could not create the ECMS folder: {ex.Message}",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!folder.Success)
        {
            await MarkFailedAsync(
                item,
                run,
                $"Could not create the ECMS folder: {folder.Message}",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(item.Candidate.Sha256))
        {
            item.Status = EcmsUploadStatus.Hashing;
            item.Progress = 0;
            item.Message = "Reading file fingerprint…";
            RaiseItemChanged(item);
            try
            {
                item.Candidate.Sha256 = await Task.Run(
                    () => ContentHasher.Sha256File(item.Candidate.SourcePath),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await MarkCancelledAsync(item, run, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await MarkFailedAsync(
                    item,
                    run,
                    $"Could not read the source file: {ex.Message}",
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        item.Status = EcmsUploadStatus.Uploading;
        item.Progress = 0;
        item.Message = "Uploading…";
        RaiseItemChanged(item);
        await UpdateLedgerAsync(item, run, EcmsUploadStatus.Uploading, string.Empty, string.Empty, string.Empty, cancellationToken)
            .ConfigureAwait(false);

        var retryWindow = TimeSpan.FromSeconds(Math.Max(30, Options.RetryWindowSeconds));
        var retryDeadline = DateTime.UtcNow.Add(retryWindow);
        var attempt = 0;
        var folderRetryCount = 0;

        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                await MarkCancelledAsync(item, run, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            attempt++;
            item.Attempts++;
            item.Progress = 0;
            var stopwatch = Stopwatch.StartNew();
            var lastProgress = -1.0;
            var lastProgressTick = Environment.TickCount64;

            try
            {
                var progress = new DelegateProgress<double>(value =>
                {
                    // Throttle the dispatcher traffic: a 50 MB file would
                    // otherwise emit hundreds of progress callbacks per second.
                    var now = Environment.TickCount64;
                    if (value < 100 && value - lastProgress < 2 && now - lastProgressTick < 250)
                    {
                        return;
                    }

                    lastProgress = value;
                    lastProgressTick = now;
                    item.Progress = value;
                    RaiseItemChanged(item);
                });

                var response = await _api.UploadAsync(
                    item.Candidate.EcmsFolder,
                    item.Candidate.SourcePath,
                    progress,
                    cancellationToken).ConfigureAwait(false);

                stopwatch.Stop();

                if (response.Success)
                {
                    item.Status = EcmsUploadStatus.Uploaded;
                    item.Progress = 100;
                    item.UploadedUtc = DateTime.UtcNow;
                    item.Message = response.Message is { Length: > 0 }
                        ? response.Message
                        : "Uploaded successfully.";
                    item.Remarks = response.Warning;
                    item.Verification = string.Empty;
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item,
                        run,
                        EcmsUploadStatus.Uploaded,
                        string.Empty,
                        item.Remarks,
                        string.Empty,
                        CancellationToken.None).ConfigureAwait(false);
                    await AddEventAsync(item, run, EcmsUploadStatus.Uploaded, item.Message, stopwatch.ElapsedMilliseconds, CancellationToken.None)
                        .ConfigureAwait(false);
                    return;
                }

                if (response.AlreadyExists)
                {
                    item.Status = EcmsUploadStatus.AlreadyInEcms;
                    item.Progress = 100;
                    item.Message = "The file already exists in this ECMS folder.";
                    item.Remarks = response.Reason;
                    item.Verification = "Found";
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item,
                        run,
                        EcmsUploadStatus.AlreadyInEcms,
                        "Found",
                        response.Reason,
                        string.Empty,
                        CancellationToken.None).ConfigureAwait(false);
                    await AddEventAsync(item, run, EcmsUploadStatus.AlreadyInEcms, response.Reason, stopwatch.ElapsedMilliseconds, CancellationToken.None)
                        .ConfigureAwait(false);
                    return;
                }

                var reason = response.Reason is { Length: > 0 }
                    ? response.Reason
                    : response.Message is { Length: > 0 }
                        ? response.Message
                        : "ECMS rejected the upload.";

                // A missing folder can be fixed by ensuring it again and
                // retrying; other logical failures will not improve.
                if (reason.Contains("path does not exist", StringComparison.OrdinalIgnoreCase) ||
                    reason.Contains("folder", StringComparison.OrdinalIgnoreCase) &&
                    reason.Contains("not exist", StringComparison.OrdinalIgnoreCase))
                {
                    folderRetryCount++;
                    _folderCache.TryRemove(item.Candidate.EcmsFolder, out _);
                    var retryFolder = await EnsureFolderCachedAsync(item.Candidate.EcmsFolder, cancellationToken)
                        .ConfigureAwait(false);
                    if (retryFolder.Success && folderRetryCount < 3)
                    {
                        continue;
                    }
                }

                await MarkFailedAsync(item, run, reason, cancellationToken).ConfigureAwait(false);
                await AddEventAsync(item, run, EcmsUploadStatus.Failed, reason, stopwatch.ElapsedMilliseconds, CancellationToken.None)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await MarkCancelledAsync(item, run, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                stopwatch.Stop();
                await MarkFailedAsync(item, run, $"Source file is no longer available: {ex.Message}", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsTransientFailure(ex))
            {
                stopwatch.Stop();
                var remaining = retryDeadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    var finalMessage =
                        $"Network unavailable for {retryWindow.TotalMinutes:0} minute(s): {ex.Message}";
                    await MarkFailedAsync(item, run, finalMessage, cancellationToken).ConfigureAwait(false);
                    await AddEventAsync(
                        item, run, EcmsUploadStatus.Failed, finalMessage, stopwatch.ElapsedMilliseconds, CancellationToken.None)
                        .ConfigureAwait(false);
                    return;
                }

                var delay = ComputeRetryDelay(attempt, remaining);
                item.Status = EcmsUploadStatus.Uploading;
                item.Progress = 0;
                item.Message =
                    $"Network error — retrying in {delay.TotalSeconds:0}s " +
                    $"({remaining.Minutes:00}:{remaining.Seconds:00} remaining).";
                RaiseItemChanged(item);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                await MarkFailedAsync(item, run, ex.Message, cancellationToken).ConfigureAwait(false);
                await AddEventAsync(item, run, EcmsUploadStatus.Failed, ex.Message, stopwatch.ElapsedMilliseconds, CancellationToken.None)
                    .ConfigureAwait(false);
                return;
            }
        }
    }

    private static bool IsTransientFailure(Exception exception)
    {
        if (exception is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return false;
        }

        if (exception is EcmsApiException apiException)
        {
            var message = apiException.Message;
            return message.Contains("Could not reach", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("non-JSON", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("HTTP 5", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("connection", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("network", StringComparison.OrdinalIgnoreCase);
        }

        return exception is HttpRequestException or
            IOException or
            System.Net.Sockets.SocketException or
            TaskCanceledException;
    }

    private static TimeSpan ComputeRetryDelay(int attempt, TimeSpan remaining)
    {
        var seconds = attempt switch
        {
            <= 1 => 2,
            2 => 5,
            3 => 10,
            4 => 20,
            _ => 30,
        };

        var remainingSeconds = Math.Max(1, (int)remaining.TotalSeconds);
        return TimeSpan.FromSeconds(Math.Min(seconds, remainingSeconds));
    }

    private async Task VerifyPreviouslyUploadedAsync(EcmsUploadRun run, CancellationToken cancellationToken)
    {
        var items = run.Items
            .Where(item => item.Decision == EcmsUploadDecision.VerifyThenSkip &&
                           item.Status == EcmsUploadStatus.Skipped)
            .ToList();

        foreach (var group in items.GroupBy(item => item.Candidate.EcmsFolder, StringComparer.OrdinalIgnoreCase))
        {
            var entries = await TryListFolderAsync(group.Key, cancellationToken).ConfigureAwait(false);
            if (entries is null)
            {
                foreach (var item in group)
                {
                    item.Verification = "ListFailed";
                    item.Message = "Could not re-check this file against ECMS right now.";
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item, run, EcmsUploadStatus.Skipped, "ListFailed",
                        item.Message, string.Empty, CancellationToken.None).ConfigureAwait(false);
                }

                continue;
            }

            var documents = BuildDocumentNames(entries);
            foreach (var item in group)
            {
                if (documents.Contains(item.Candidate.FileName))
                {
                    item.Decision = EcmsUploadDecision.SkipVerified;
                    item.Status = EcmsUploadStatus.Verified;
                    item.Verification = "Verified";
                    item.VerifiedUtc = DateTime.UtcNow;
                    item.Message = "Already uploaded and confirmed in ECMS.";
                    item.Progress = 100;
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item, run, EcmsUploadStatus.Verified, "Verified",
                        item.Message, string.Empty, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    item.Decision = EcmsUploadDecision.Retry;
                    item.Status = EcmsUploadStatus.Queued;
                    item.Verification = "NotFound";
                    item.Progress = 0;
                    item.Message = "Uploaded earlier but not found in ECMS — re-uploading.";
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item, run, EcmsUploadStatus.Interrupted, "NotFound",
                        item.Message, item.Message, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task VerifyFoldersAsync(EcmsUploadRun run, CancellationToken cancellationToken)
    {
        var items = run.Items
            .Where(item => item.Status is EcmsUploadStatus.Uploaded or EcmsUploadStatus.AlreadyInEcms)
            .ToList();

        foreach (var group in items.GroupBy(item => item.Candidate.EcmsFolder, StringComparer.OrdinalIgnoreCase))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var entries = await TryListFolderAsync(group.Key, cancellationToken).ConfigureAwait(false);
            if (entries is null)
            {
                foreach (var item in group)
                {
                    item.Verification = "ListFailed";
                    item.Message = "Uploaded, but the ECMS folder could not be listed for verification.";
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item, run, item.Status, "ListFailed", item.Message, string.Empty, CancellationToken.None)
                        .ConfigureAwait(false);
                }

                continue;
            }

            var documents = BuildDocumentNames(entries);
            foreach (var item in group)
            {
                if (documents.Contains(item.Candidate.FileName))
                {
                    var alreadyPresent = item.Status == EcmsUploadStatus.AlreadyInEcms;
                    if (!alreadyPresent)
                    {
                        item.Status = EcmsUploadStatus.Verified;
                        item.VerifiedUtc = DateTime.UtcNow;
                    }

                    item.Verification = "Verified";
                    item.Progress = 100;
                    item.Message = alreadyPresent
                        ? "A file with this name is present in ECMS."
                        : "Uploaded and confirmed in ECMS.";
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item, run, item.Status, "Verified",
                        item.Message, string.Empty, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    item.Verification = "NotFound";
                    item.Message = "ECMS accepted the upload, but the file is not listed yet.";
                    RaiseItemChanged(item);
                    await UpdateLedgerAsync(
                        item, run, item.Status, "NotFound", item.Message, string.Empty, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
        }
    }

    // --------------------------------------------------------------------
    // Manual re-check
    // --------------------------------------------------------------------

    public async Task<EcmsRecheckResult> RecheckAsync(
        IReadOnlyList<EcmsUploadRecord> records,
        CancellationToken cancellationToken = default)
    {
        var checkedCount = 0;
        var found = 0;
        var missing = 0;
        var failed = 0;

        foreach (var group in records.GroupBy(record => record.EcmsFolder, StringComparer.OrdinalIgnoreCase))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            IReadOnlyList<EcmsFolderEntry>? entries;
            try
            {
                entries = await TryListFolderAsync(group.Key, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (entries is null)
            {
                failed += group.Count();
                continue;
            }

            var names = BuildDocumentNames(entries);
            foreach (var record in group)
            {
                if (record.Status == EcmsUploadStatus.Modified)
                {
                    // A changed source file must stay flagged; a folder listing
                    // cannot tell us whether the ECMS copy is the old version.
                    continue;
                }

                checkedCount++;
                var exists = names.Contains(record.FileName);
                var status = record.Status;
                var verification = "Verified";
                var remarks = "Confirmed in ECMS.";
                string? error = null;

                if (exists)
                {
                    found++;
                    if (record.Status is EcmsUploadStatus.Failed or
                        EcmsUploadStatus.Interrupted or
                        EcmsUploadStatus.Cancelled)
                    {
                        status = EcmsUploadStatus.AlreadyInEcms;
                        verification = "Found";
                        remarks = "A file with this name exists in ECMS.";
                        error = null;
                    }
                    else if (record.Status == EcmsUploadStatus.AlreadyInEcms)
                    {
                        status = EcmsUploadStatus.AlreadyInEcms;
                        verification = "Found";
                        remarks = "A file with this name exists in ECMS.";
                        error = null;
                    }
                    else
                    {
                        status = EcmsUploadStatus.Verified;
                        record.VerifiedUtc = DateTime.UtcNow;
                    }
                }
                else
                {
                    missing++;
                    verification = "NotFound";
                    if (record.Status is EcmsUploadStatus.Verified or EcmsUploadStatus.Uploaded or EcmsUploadStatus.AlreadyInEcms)
                    {
                        status = EcmsUploadStatus.Interrupted;
                        remarks = "Not found during a manual ECMS re-check. It will be retried.";
                        error = remarks;
                    }
                    else
                    {
                        remarks = "Not found in ECMS.";
                    }
                }

                record.Status = status;
                record.Verification = verification;
                record.Remarks = remarks;
                record.LastError = error ?? record.LastError;
                record.UpdatedUtc = DateTime.UtcNow;
                await _ledger.UpdateStatusAsync(
                    record.Id,
                    status,
                    verification,
                    remarks,
                    record.LastError,
                    record.Attempts,
                    record.UploadedUtc,
                    record.VerifiedUtc,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return new EcmsRecheckResult
        {
            Checked = checkedCount,
            Found = found,
            Missing = missing,
            Failed = failed,
            Message = failed > 0
                ? $"Re-checked {checkedCount:N0} file(s): {found:N0} found, {missing:N0} missing, {failed:N0} folder(s) could not be listed."
                : $"Re-checked {checkedCount:N0} file(s): {found:N0} found, {missing:N0} missing.",
        };
    }

    // --------------------------------------------------------------------
    // Ledger updates
    // --------------------------------------------------------------------

    private async Task UpdateLedgerAsync(
        EcmsUploadWorkItem item,
        EcmsUploadRun run,
        EcmsUploadStatus status,
        string verification,
        string remarks,
        string lastError,
        CancellationToken cancellationToken,
        bool computeHashIfMissing = true)
    {
        if (item.LedgerId == 0)
        {
            var record = CreateRecord(
                item,
                run,
                status,
                verification,
                remarks,
                lastError,
                computeHashIfMissing);
            item.LedgerId = await _ledger.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _ledger.UpdateStatusAsync(
                item.LedgerId,
                status,
                verification,
                remarks,
                lastError,
                item.Attempts,
                item.UploadedUtc,
                item.VerifiedUtc,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static EcmsUploadRecord CreateRecord(
        EcmsUploadWorkItem item,
        EcmsUploadRun run,
        EcmsUploadStatus status,
        string verification,
        string remarks,
        string lastError,
        bool computeHashIfMissing)
    {
        var candidate = item.Candidate;
        if (computeHashIfMissing &&
            string.IsNullOrWhiteSpace(candidate.Sha256) &&
            File.Exists(candidate.SourcePath))
        {
            try
            {
                candidate.Sha256 = ContentHasher.Sha256File(candidate.SourcePath);
            }
            catch
            {
                candidate.Sha256 = string.Empty;
            }
        }

        return new EcmsUploadRecord
        {
            SourcePath = candidate.SourcePath,
            SourceSize = candidate.Size,
            SourceMtimeUtc = candidate.LastWriteUtc,
            Sha256 = candidate.Sha256,
            LocalRoot = candidate.SourceRoot,
            RelativePath = candidate.RelativePath,
            EcmsFolder = candidate.EcmsFolder,
            FileName = candidate.FileName,
            Status = status,
            Verification = verification,
            Remarks = remarks,
            LastError = lastError,
            Attempts = item.Attempts,
            RunId = run.Id,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            UploadedUtc = item.UploadedUtc,
            VerifiedUtc = item.VerifiedUtc,
        };
    }

    private async Task AddEventAsync(
        EcmsUploadWorkItem item,
        EcmsUploadRun run,
        EcmsUploadStatus status,
        string remarks,
        long durationMs,
        CancellationToken cancellationToken)
    {
        if (item.LedgerId <= 0)
        {
            return;
        }

        try
        {
            await _ledger.AddEventAsync(
                item.LedgerId, run.Id, status, remarks, durationMs, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Events are diagnostic only; never fail an upload over them.
        }
    }

    private async Task MarkFailedAsync(
        EcmsUploadWorkItem item,
        EcmsUploadRun run,
        string message,
        CancellationToken cancellationToken)
    {
        item.Status = EcmsUploadStatus.Failed;
        item.Progress = 0;
        item.Message = message;
        item.Remarks = message;
        RaiseItemChanged(item);
        await UpdateLedgerAsync(
            item, run, EcmsUploadStatus.Failed, item.Verification, message, message, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task MarkCancelledAsync(
        EcmsUploadWorkItem item,
        EcmsUploadRun run,
        CancellationToken cancellationToken)
    {
        item.Status = EcmsUploadStatus.Cancelled;
        item.Progress = 0;
        item.Message = "Cancelled.";
        RaiseItemChanged(item);
        await UpdateLedgerAsync(
            item, run, EcmsUploadStatus.Cancelled, item.Verification, "Cancelled.", string.Empty, cancellationToken)
            .ConfigureAwait(false);
    }

    private void MarkRemainingCancelled(EcmsUploadRun run)
    {
        foreach (var item in run.Items)
        {
            if (item.Status is EcmsUploadStatus.Queued or
                EcmsUploadStatus.Checking or
                EcmsUploadStatus.Hashing or
                EcmsUploadStatus.Uploading or
                EcmsUploadStatus.Verifying)
            {
                item.Status = EcmsUploadStatus.Cancelled;
                item.Message = "Cancelled.";
                RaiseItemChanged(item);
            }
        }
    }

    // --------------------------------------------------------------------
    // Helpers
    // --------------------------------------------------------------------

    private Task<EcmsFolderResult> EnsureFolderCachedAsync(string folder, CancellationToken cancellationToken)
    {
        var lazy = _folderCache.GetOrAdd(
            folder,
            key => new Lazy<Task<EcmsFolderResult>>(
                () => EnsureFolderWithRetryAsync(key, cancellationToken)));
        return lazy.Value;
    }

    private async Task<EcmsFolderResult> EnsureFolderWithRetryAsync(
        string folder,
        CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                return await _api.EnsureFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < 2)
                {
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return new EcmsFolderResult
        {
            Success = false,
            Path = folder,
            Message = last?.Message ?? "Folder creation failed.",
        };
    }

    private async Task<IReadOnlyList<EcmsFolderEntry>?> TryListFolderAsync(
        string folder,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                return await _api.ListFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                if (attempt < 2)
                {
                    try
                    {
                        await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                }
            }
        }

        return null;
    }

    private static HashSet<string> BuildDocumentNames(IReadOnlyList<EcmsFolderEntry> entries) =>
        entries
            .Where(entry => entry.IsDocument)
            .Select(entry => entry.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private EcmsUploadSummary BuildSummary(
        EcmsUploadRun run,
        bool cancelled,
        string reportPath = "")
    {
        var uploaded = run.Items.Count(item => item.Status is EcmsUploadStatus.Uploaded or EcmsUploadStatus.Verified);
        var verified = run.Items.Count(item => item.Status == EcmsUploadStatus.Verified);
        var skipped = run.Items.Count(item =>
            item.Decision is EcmsUploadDecision.SkipVerified or EcmsUploadDecision.VerifyThenSkip ||
            item.Status is EcmsUploadStatus.Skipped);
        var modified = run.Items.Count(item => item.Decision == EcmsUploadDecision.Modified);
        var already = run.Items.Count(item => item.Status == EcmsUploadStatus.AlreadyInEcms);
        var failed = run.Items.Count(item => item.Status == EcmsUploadStatus.Failed);
        var cancelledCount = run.Items.Count(item => item.Status == EcmsUploadStatus.Cancelled);

        var message = $"Uploaded {uploaded:N0} file(s)";
        if (verified > 0)
        {
            message += $", {verified:N0} verified";
        }

        if (skipped > 0)
        {
            message += $", {skipped:N0} skipped";
        }

        if (modified > 0)
        {
            message += $", {modified:N0} modified";
        }

        if (already > 0)
        {
            message += $", {already:N0} already in ECMS";
        }

        if (failed > 0)
        {
            message += $", {failed:N0} failed";
        }

        if (cancelledCount > 0)
        {
            message += $", {cancelledCount:N0} cancelled";
        }

        message += ".";

        return new EcmsUploadSummary
        {
            RunId = run.Id,
            Total = run.Items.Count,
            Uploaded = uploaded,
            Verified = verified,
            Skipped = skipped,
            Modified = modified,
            AlreadyInEcms = already,
            Failed = failed,
            Cancelled = cancelledCount,
            IsCancelled = cancelled,
            ReportPath = reportPath,
            Message = message,
        };
    }

    private void RaiseItemChanged(EcmsUploadWorkItem item) => ItemChanged?.Invoke(item);

    private void ResetFolderCache() => _folderCache.Clear();

    private sealed class DelegateProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;

        public DelegateProgress(Action<T> action) => _action = action;

        public void Report(T value) => _action(value);
    }
}
