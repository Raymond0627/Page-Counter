using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;
using PdfPageCounter_App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace PdfPageCounter_App.ViewModels;

/// <summary>
/// Drives the ECMS Drive tab: remote folder tree, drop queue, persisted
/// history, upload run and ECMS report reconciliation.
/// </summary>
public sealed partial class EcmsDriveViewModel : ObservableObject, IDisposable
{
    private static readonly string[] QueueFilterOptionsValue =
    [
        "All",
        "Needs attention",
        "Queued / uploading",
        "Uploaded / verified",
        "Skipped",
        "Failed",
    ];

    private static readonly string[] HistoryFilterOptionsValue =
    [
        "All",
        "Failed",
        "Interrupted",
        "Modified",
        "Verified",
        "Skipped",
        "Already in ECMS",
        "Uploaded",
    ];

    private readonly DispatcherQueue _dispatcher;
    private readonly SettingsStore _settingsStore = new();
    private readonly Dictionary<EcmsUploadWorkItem, EcmsQueueRow> _rowByItem = new();

    private AppSettings _settings;
    private EcmsConnectionOptions _options;
    private EcmsApiClient? _client;
    private EcmsUploadLedger? _ledger;
    private EcmsUploadService? _service;
    private EcmsReportImporter? _importer;
    private CancellationTokenSource? _cts;

    private CancellationTokenSource? _folderOperationCts;
    private EcmsUploadRun? _run;
    private DispatcherQueueTimer? _reportWatchTimer;
    private DateTime? _reportWatchAfterUtc;
    private int _reportWatchTicks;
    private bool _historyRefreshing;
    private bool _suppressDocumentSelection;
    private bool _suppressSettingsSave;
    private bool _initialized;

    public EcmsDriveViewModel(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _settings = _settingsStore.Load();
        _options = EcmsSettingsMapper.LoadOptions(_settings);

        _suppressSettingsSave = true;
        AutoStartUpload = _options.AutoStartUpload;
        PreserveFolderName = _options.PreserveDroppedFolderName;
        _suppressSettingsSave = false;

        IsConfigured = _options.IsConfigured;
        ConnectionSummary = IsConfigured
            ? $"{_options.BaseUrl} · {_options.User}"
            : "Not configured";
        StatusText = IsConfigured
            ? "Select an ECMS destination folder, then drop PDFs or folders."
            : "Configure the ECMS connection in Settings to begin.";
    }

    // --------------------------------------------------------------------
    // Collections and state
    // --------------------------------------------------------------------

    public ObservableCollection<EcmsRemoteFolderViewModel> RemoteRoots { get; } = new();

    public List<EcmsQueueRow> Queue { get; } = new();

    public RangeObservableCollection<EcmsQueueRow> VisibleQueue { get; } = new();

    public ObservableCollection<EcmsHistoryRow> History { get; } = new();

    public RangeObservableCollection<EcmsRemoteDocumentRow> RemoteDocuments { get; } = new();

    public ObservableCollection<string> Warnings { get; } = new();

    public IReadOnlyList<string> QueueFilterOptions => QueueFilterOptionsValue;

    public IReadOnlyList<string> HistoryFilterOptions => HistoryFilterOptionsValue;

    [ObservableProperty]
    private string _destinationPath = string.Empty;

    [ObservableProperty]
    private string _droppedFoldersText = string.Empty;

    [ObservableProperty]
    private bool _hasDroppedFolders;

    [ObservableProperty]
    private EcmsRemoteFolderViewModel? _selectedRemoteFolder;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isConfigured;

    [ObservableProperty]
    private string _connectionSummary = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _queueFilter = "All";

    [ObservableProperty]
    private string _historyFilter = "All";

    [ObservableProperty]
    private string _historySearch = string.Empty;

    [ObservableProperty]
    private bool _hasRun;

    [ObservableProperty]
    private bool _hasHistory;

    [ObservableProperty]
    private bool _isHistoryLoading;

    [ObservableProperty]
    private bool _isLoadingDocuments;

    [ObservableProperty]
    private bool _isFolderOperationRunning;

    [ObservableProperty]
    private string _folderOperationTitle = string.Empty;

    [ObservableProperty]
    private string _folderOperationText = string.Empty;

    [ObservableProperty]
    private bool _hasRemoteDocuments;

    [ObservableProperty]
    private bool _allDocumentsSelected;

    [ObservableProperty]
    private int _selectedDocumentCount;

    [ObservableProperty]
    private string _remoteDocumentsStatus = string.Empty;

    [ObservableProperty]
    private bool _isReportChecking;

    [ObservableProperty]
    private string _reportImportSummary = string.Empty;

    [ObservableProperty]
    private InfoBarSeverity _reportImportSeverity = InfoBarSeverity.Success;

    [ObservableProperty]
    private bool _hasReportImportSummary;

    [ObservableProperty]
    private string _lastReportPath = string.Empty;

    [ObservableProperty]
    private bool _hasReport;

    [ObservableProperty]
    private bool _autoStartUpload = true;

    [ObservableProperty]
    private bool _preserveFolderName = true;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _queuedCount;

    [ObservableProperty]
    private int _skippedCount;

    [ObservableProperty]
    private int _uploadedCount;

    [ObservableProperty]
    private int _verifiedCount;

    [ObservableProperty]
    private int _failedCount;

    [ObservableProperty]
    private int _modifiedCount;

    [ObservableProperty]
    private int _alreadyCount;

    [ObservableProperty]
    private long _totalBytes;

    public string TotalCountText => TotalCount.ToString("N0");

    public string QueuedCountText => QueuedCount.ToString("N0");

    public string SkippedCountText => SkippedCount.ToString("N0");

    public string UploadedCountText => UploadedCount.ToString("N0");

    public string VerifiedCountText => VerifiedCount.ToString("N0");

    public string FailedCountText => FailedCount.ToString("N0");

    public string ModifiedCountText => ModifiedCount.ToString("N0");

    public string AlreadyCountText => AlreadyCount.ToString("N0");

    public string TotalSizeText => FormatSize(TotalBytes);

    public string QueueSummary =>
        $"{UploadedCount:N0} uploaded · {SkippedCount:N0} skipped · {FailedCount:N0} failed";

    public bool HasWarnings => Warnings.Count > 0;

    public string WarningText => string.Join(Environment.NewLine, Warnings.TakeLast(4));

    public bool CanConnect => IsConfigured && !IsBusy;

    public bool CanRefresh => IsConnected && !IsBusy;

    public bool CanDrop => IsConfigured && IsConnected && !IsBusy && DestinationPath.Length > 0;

    public bool CanStart => HasRun && !IsBusy && _run is not null &&
                            _run.Items.Any(item =>
                                (item.NeedsUpload && item.Status == EcmsUploadStatus.Queued) ||
                                item.NeedsRemoteCheck);

    public bool CanCancel => IsBusy;

    public bool CanRetry => !IsBusy && _run is not null &&
                            _run.Items.Any(item => item.Status is
                                EcmsUploadStatus.Failed or
                                EcmsUploadStatus.Interrupted or
                                EcmsUploadStatus.Cancelled);

    public bool CanClear => !IsBusy && Queue.Count > 0;

    public bool CanRecheck => !IsBusy && HasHistory;

    public bool CanCheckReports => !IsBusy && !IsReportChecking;

    public bool CanChangeSettings => !IsBusy;

    public bool CanCreateFolder => !IsBusy && IsConnected && DestinationPath.Length > 0;

    public bool CanRefreshDocuments => !IsBusy && IsConnected && DestinationPath.Length > 0;

    public bool CanDeleteSelectedDocuments => !IsBusy && SelectedDocumentCount > 0;

    public bool HasNoRemoteDocuments => !HasRemoteDocuments;

    public string SelectedDocumentCountText => SelectedDocumentCount == 0
        ? "None selected"
        : $"{SelectedDocumentCount:N0} selected";

    public string DatabasePath => _ledger?.DatabasePath ?? EcmsUploadLedger.DefaultDatabasePath;

    public string ReportFolder => _options.ReportFolder;

    public EcmsConnectionOptions Options => _options;

    // --------------------------------------------------------------------
    // Lifecycle
    // --------------------------------------------------------------------

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try
        {
            EnsureLedger();
            var interrupted = await _ledger!.MarkInterruptedAsync();
            if (interrupted > 0)
            {
                AddWarning($"{interrupted:N0} interrupted upload(s) were recovered. Re-drop the folder or retry them from History.");
            }

            await RefreshHistoryAsync();

            if (IsConfigured)
            {
                await ConnectAsync();
            }
        }
        catch (Exception ex)
        {
            SetError($"Could not open the ECMS upload ledger: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (App.AccessControl.IsBlocked)
        {
            return;
        }

        if (!IsConfigured)
        {
            SetError("Configure the ECMS connection first.");
            return;
        }

        if (IsBusy)
        {
            return;
        }

        ClearError();
        IsBusy = true;
        _cts = new CancellationTokenSource();
        StatusText = "Connecting to ECMS…";

        try
        {
            EnsureClientAndService();
            var result = await _client!.TestConnectionAsync(_cts.Token);
            if (!result.Success)
            {
                IsConnected = false;
                SetError(result.Message);
                StatusText = "ECMS connection failed.";
                return;
            }

            IsConnected = true;
            ConnectionSummary = $"{_options.BaseUrl} · {_options.User}";
            StatusText = result.Message;
            await LoadRemoteTreeAsync(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Connection cancelled.";
        }
        catch (Exception ex)
        {
            IsConnected = false;
            SetError(ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private async Task RefreshTreeAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (!IsConnected)
        {
            await ConnectAsync();
            return;
        }

        try
        {
            IsBusy = true;
            _cts = new CancellationTokenSource();
            StatusText = "Refreshing ECMS folders…";
            await LoadRemoteTreeAsync(_cts.Token);
            StatusText = "ECMS folder tree refreshed.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Refresh cancelled.";
        }
        catch (Exception ex)
        {
            SetError($"Could not refresh the ECMS tree: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async Task LoadRemoteTreeAsync(CancellationToken cancellationToken)
    {
        RemoteRoots.Clear();
        SelectedRemoteFolder = null;
        var cabinets = _options.Cabinets
            .Where(cabinet => !string.IsNullOrWhiteSpace(cabinet))
            .Select(EcmsPath.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var cabinet in cabinets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = new EcmsRemoteFolderViewModel(cabinet, cabinet);
            root.Children.Add(EcmsRemoteFolderViewModel.Placeholder());
            RemoteRoots.Add(root);
            await LoadRemoteChildrenAsync(root, cancellationToken);
        }

        if (RemoteRoots.Count == 0)
        {
            AddWarning("No ECMS cabinets are configured. Add them in Settings.");
        }
    }

    public async Task LoadRemoteChildrenAsync(
        EcmsRemoteFolderViewModel node,
        CancellationToken cancellationToken = default)
    {
        if (node.IsPlaceholder || node.IsLoading || node.IsLoaded || _client is null)
        {
            return;
        }

        node.IsLoading = true;
        node.Error = string.Empty;

        try
        {
            var entries = await _client.ListFolderAsync(node.Path, cancellationToken);
            PopulateRemoteChildren(node, entries);
            node.IsLoaded = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            node.Error = ex.Message;
        }
        finally
        {
            node.IsLoading = false;
        }
    }

    /// <summary>
    /// Copies every folder path under the selected tree node, including folders
    /// that have not been expanded yet. The visible tree is not required to be
    /// fully loaded; missing branches are read from ECMS with limited parallelism.
    /// </summary>
    public async Task CopyAllFolderPathsAsync(
        EcmsRemoteFolderViewModel node,
        CancellationToken cancellationToken = default)
    {
        if (node.IsPlaceholder)
        {
            return;
        }

        if (_client is null)
        {
            SetError("Connect to ECMS before copying folder paths.");
            return;
        }

        if (!BeginFolderOperation(
                "Copying folder paths",
                $"Collecting folder paths under {node.Path}…"))
        {
            return;
        }

        ClearError();
        StatusText = $"Collecting folder paths under {node.Path}…";
        var paths = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var failedFolders = 0;
        using var gate = new SemaphoreSlim(6);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _folderOperationCts!.Token);
        var token = linked.Token;

        try
        {
            async Task WalkAsync(EcmsRemoteFolderViewModel current)
            {
                token.ThrowIfCancellationRequested();
                if (!paths.TryAdd(current.Path, 0))
                {
                    return;
                }

                var found = paths.Count;
                if (found == 1 || found % 25 == 0)
                {
                    _dispatcher.TryEnqueue(() =>
                        FolderOperationText = $"Collecting folder paths… {found:N0} found");
                }

                var children = new List<EcmsRemoteFolderViewModel>();
                if (current.IsLoaded)
                {
                    children.AddRange(current.Children.Where(child => !child.IsPlaceholder));
                }
                else
                {
                    await gate.WaitAsync(token);
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        IReadOnlyList<EcmsFolderEntry> entries;
                        try
                        {
                            entries = await _client.ListFolderAsync(current.Path, timeout.Token);
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            Interlocked.Increment(ref failedFolders);
                            _dispatcher.TryEnqueue(() =>
                                AddWarning($"Timed out listing {current.Path}."));
                            return;
                        }

                        foreach (var folder in entries
                                     .Where(entry => entry.IsFolder)
                                     .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            var childPath = EcmsPath.Combine(current.Path, folder.Name);
                            children.Add(new EcmsRemoteFolderViewModel(folder.Name, childPath));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failedFolders);
                        _dispatcher.TryEnqueue(() =>
                            AddWarning($"Could not list {current.Path}: {ex.Message}"));
                        return;
                    }
                    finally
                    {
                        gate.Release();
                    }
                }

                await Task.WhenAll(children.Select(WalkAsync));
            }

            await WalkAsync(node);

            if (paths.IsEmpty)
            {
                SetError("No folder paths found.");
                return;
            }

            var ordered = paths.Keys
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var text = string.Join(
                Environment.NewLine,
                ordered.Select(path => path.Replace(" / ", "/", StringComparison.Ordinal)));

            try
            {
                var package = new DataPackage();
                package.SetText(text);
                Clipboard.SetContent(package);
            }
            catch (Exception ex)
            {
                SetError($"Could not copy folder paths: {ex.Message}");
                return;
            }

            StatusText = $"Copied {ordered.Count:N0} folder path(s) to the clipboard.";
            FolderOperationText = $"Copied {ordered.Count:N0} folder path(s).";
            if (failedFolders > 0)
            {
                AddWarning($"{failedFolders:N0} folder(s) could not be listed; " +
                           "the paths that were available were copied.");
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Copy folder paths cancelled.";
        }
        catch (Exception ex)
        {
            SetError($"Could not copy folder paths: {ex.Message}");
        }
        finally
        {
            EndFolderOperation();
        }
    }

    /// <summary>
    /// Deletes every document under the selected folder and all of its
    /// subfolders. Folder objects stay in place; documents go to ECMS trash.
    /// </summary>
    public async Task DeleteAllFilesAsync(
        EcmsRemoteFolderViewModel node,
        CancellationToken cancellationToken = default)
    {
        if (node.IsPlaceholder)
        {
            return;
        }

        if (_client is null)
        {
            SetError("Connect to ECMS before deleting files.");
            return;
        }

        if (IsBusy)
        {
            SetError("Wait for the current ECMS operation to finish before deleting files.");
            return;
        }

        if (!BeginFolderOperation(
                "Deleting all files",
                $"Scanning {node.Path}…"))
        {
            return;
        }

        ClearError();
        StatusText = $"Deleting files under {node.Path}…";
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long deleted = 0;
        long failed = 0;
        long scannedFolders = 0;
        using var gate = new SemaphoreSlim(3);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _folderOperationCts!.Token);
        var token = linked.Token;

        try
        {
            EnsureLedger();

            async Task WalkAsync(EcmsRemoteFolderViewModel current)
            {
                token.ThrowIfCancellationRequested();
                if (!visited.Add(current.Path))
                {
                    return;
                }

                var foldersScanned = Interlocked.Increment(ref scannedFolders);
                if (foldersScanned == 1 || foldersScanned % 10 == 0)
                {
                    _dispatcher.TryEnqueue(() =>
                        FolderOperationText =
                            $"Deleting… {Interlocked.Read(ref deleted):N0} file(s) deleted · " +
                            $"{foldersScanned:N0} folder(s) scanned");
                }

                IReadOnlyList<EcmsFolderEntry> entries;
                await gate.WaitAsync(token);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    try
                    {
                        entries = await _client.ListFolderAsync(current.Path, timeout.Token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref failed);
                        _dispatcher.TryEnqueue(() =>
                            AddWarning($"Timed out listing {current.Path}."));
                        return;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    _dispatcher.TryEnqueue(() =>
                        AddWarning($"Could not list {current.Path}: {ex.Message}"));
                    return;
                }
                finally
                {
                    gate.Release();
                }

                foreach (var document in entries.Where(entry => entry.IsDocument))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        await gate.WaitAsync(token);
                        EcmsDeleteResult result;
                        try
                        {
                            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                            timeout.CancelAfter(TimeSpan.FromSeconds(60));
                            try
                            {
                                result = await _client.DeleteDocumentAsync(
                                    current.Path,
                                    document.Name,
                                    timeout.Token);
                            }
                            catch (OperationCanceledException) when (!token.IsCancellationRequested)
                            {
                                Interlocked.Increment(ref failed);
                                _dispatcher.TryEnqueue(() =>
                                    AddWarning($"{document.Name}: timed out deleting."));
                                continue;
                            }
                        }
                        finally
                        {
                            gate.Release();
                        }

                        if (!result.Success)
                        {
                            Interlocked.Increment(ref failed);
                            _dispatcher.TryEnqueue(() =>
                                AddWarning($"{document.Name}: " +
                                           $"{(result.Reason.Length > 0 ? result.Reason : result.Message)}"));
                            continue;
                        }

                        var totalDeleted = Interlocked.Increment(ref deleted);
                        if (_ledger is not null)
                        {
                            await _ledger.MarkDeletedAsync(current.Path, document.Name);
                        }

                        if (totalDeleted % 10 == 0)
                        {
                            _dispatcher.TryEnqueue(() =>
                                FolderOperationText =
                                    $"Deleting… {totalDeleted:N0} file(s) deleted · " +
                                    $"{foldersScanned:N0} folder(s) scanned");
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failed);
                        _dispatcher.TryEnqueue(() =>
                            AddWarning($"{document.Name}: {ex.Message}"));
                    }
                }

                var children = entries
                    .Where(entry => entry.IsFolder)
                    .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(entry => new EcmsRemoteFolderViewModel(
                        entry.Name,
                        EcmsPath.Combine(current.Path, entry.Name)))
                    .ToList();

                await Task.WhenAll(children.Select(WalkAsync));
            }

            await WalkAsync(node);

            StatusText = failed == 0
                ? $"Deleted {deleted:N0} file(s) in {scannedFolders:N0} folder(s)."
                : $"Deleted {deleted:N0} file(s); {failed:N0} failed.";
            FolderOperationText = StatusText;
            if (failed > 0)
            {
                AddWarning($"{failed:N0} file(s) or folder(s) could not be processed.");
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = $"Delete cancelled — {deleted:N0} file(s) deleted.";
        }
        catch (Exception ex)
        {
            SetError($"Could not delete the files: {ex.Message}");
        }
        finally
        {
            EndFolderOperation();
        }

        try
        {
            if (IsConnected && !string.IsNullOrWhiteSpace(DestinationPath))
            {
                await LoadRemoteDocumentsAsync();
            }
        }
        catch
        {
            // The deletion result is already reported.
        }
    }

    /// <summary>
    /// Lists a folder once and fills both the child-folder tree and the document
    /// contents. This avoids the old double list call when selecting a folder.
    /// </summary>
    public async Task LoadRemoteFolderAsync(EcmsRemoteFolderViewModel node)
    {
        if (node.IsPlaceholder || node.IsLoading || _client is null)
        {
            return;
        }

        node.IsLoading = true;
        node.Error = string.Empty;
        IsLoadingDocuments = true;
        RemoteDocumentsStatus = "Loading documents…";

        try
        {
            var entries = await _client.ListFolderAsync(node.Path, CancellationToken.None);
            PopulateRemoteChildren(node, entries);
            ApplyRemoteDocuments(entries);
            node.IsLoaded = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            node.Error = ex.Message;
            ClearRemoteDocuments($"Could not list the folder: {ex.Message}");
        }
        finally
        {
            node.IsLoading = false;
            IsLoadingDocuments = false;
            RefreshDerivedState();
        }
    }

    private static void PopulateRemoteChildren(
        EcmsRemoteFolderViewModel node,
        IReadOnlyList<EcmsFolderEntry> entries)
    {
        node.Children.Clear();
        foreach (var folder in entries
                     .Where(entry => entry.IsFolder)
                     .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase))
        {
            var childPath = EcmsPath.Combine(node.Path, folder.Name);
            var child = new EcmsRemoteFolderViewModel(folder.Name, childPath);
            child.Children.Add(EcmsRemoteFolderViewModel.Placeholder());
            node.Children.Add(child);
        }
    }

    public async Task SelectRemoteFolderAsync(EcmsRemoteFolderViewModel node)
    {
        if (node.IsPlaceholder)
        {
            return;
        }

        SelectedRemoteFolder = node;
        DestinationPath = node.Path;
        StatusText = "Destination: " + node.Path;

        if (!node.IsLoaded)
        {
            await LoadRemoteFolderAsync(node);
        }
        else
        {
            await LoadRemoteDocumentsAsync();
        }
    }

    [RelayCommand]
    private async Task RefreshFolderContentsAsync()
    {
        await LoadRemoteDocumentsAsync();
    }

    public async Task LoadRemoteDocumentsAsync()
    {
        if (_client is null || !IsConnected || string.IsNullOrWhiteSpace(DestinationPath))
        {
            ClearRemoteDocuments("Select an ECMS folder to view its documents.");
            return;
        }

        IsLoadingDocuments = true;
        RemoteDocumentsStatus = "Loading documents…";
        try
        {
            var entries = await _client.ListFolderAsync(DestinationPath, CancellationToken.None);
            ApplyRemoteDocuments(entries);
        }
        catch (Exception ex)
        {
            ClearRemoteDocuments($"Could not list the folder: {ex.Message}");
        }
        finally
        {
            IsLoadingDocuments = false;
            RefreshDerivedState();
        }
    }

    private void ApplyRemoteDocuments(IReadOnlyList<EcmsFolderEntry> entries)
    {
        var documents = entries
            .Where(entry => entry.IsDocument)
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var existing in RemoteDocuments)
        {
            existing.PropertyChanged -= OnRemoteDocumentPropertyChanged;
        }

        var rows = new List<EcmsRemoteDocumentRow>(documents.Count);
        foreach (var entry in documents)
        {
            var row = new EcmsRemoteDocumentRow(entry);
            row.PropertyChanged += OnRemoteDocumentPropertyChanged;
            rows.Add(row);
        }

        RemoteDocuments.ReplaceAll(rows);

        HasRemoteDocuments = RemoteDocuments.Count > 0;
        _suppressDocumentSelection = true;
        AllDocumentsSelected = false;
        SelectedDocumentCount = 0;
        _suppressDocumentSelection = false;
        RemoteDocumentsStatus = documents.Count == 0
            ? "No documents in this folder."
            : $"{documents.Count:N0} document(s) in {DestinationPath}";
        RefreshDerivedState();
    }

    private void ClearRemoteDocuments(string status)
    {
        foreach (var existing in RemoteDocuments)
        {
            existing.PropertyChanged -= OnRemoteDocumentPropertyChanged;
        }

        RemoteDocuments.Clear();
        HasRemoteDocuments = false;
        _suppressDocumentSelection = true;
        AllDocumentsSelected = false;
        SelectedDocumentCount = 0;
        _suppressDocumentSelection = false;
        RemoteDocumentsStatus = status;
        RefreshDerivedState();
    }

    public async Task CreateFolderAsync(string folderName)
    {
        if (IsBusy)
        {
            return;
        }

        if (!IsConnected)
        {
            await ConnectAsync();
            if (!IsConnected)
            {
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            SetError("Select an ECMS folder first.");
            return;
        }

        var trimmed = (folderName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            SetError("Enter a folder name.");
            return;
        }

        var sanitized = EcmsPath.SanitizeSegment(trimmed);
        var path = EcmsPath.Combine(DestinationPath, sanitized);
        IsBusy = true;
        StatusText = "Creating folder…";
        try
        {
            EnsureClientAndService();
            var result = await _client!.EnsureFolderAsync(path, CancellationToken.None);
            if (!result.Success)
            {
                SetError($"Could not create the folder: {result.Message}");
                return;
            }

            StatusText = result.AlreadyExisted
                ? $"Folder already existed: {path}"
                : $"Folder created: {path}";

            if (!string.Equals(sanitized, trimmed, StringComparison.Ordinal))
            {
                AddWarning($"Folder name adjusted from \"{trimmed}\" to \"{sanitized}\" because ECMS rejects some characters.");
            }

            if (SelectedRemoteFolder is not null)
            {
                SelectedRemoteFolder.IsLoaded = false;
                await LoadRemoteFolderAsync(SelectedRemoteFolder);
            }
        }
        catch (Exception ex)
        {
            SetError($"Could not create the folder: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DeleteSelectedDocumentsAsync()
    {
        if (IsBusy || _client is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            SetError("Select an ECMS folder first.");
            return;
        }

        var selected = RemoteDocuments.Where(row => row.IsSelected).ToList();
        if (selected.Count == 0)
        {
            StatusText = "Select at least one document first.";
            return;
        }

        IsBusy = true;
        StatusText = $"Deleting {selected.Count:N0} document(s)…";
        var deleted = new List<EcmsRemoteDocumentRow>();
        var failures = new List<string>();

        try
        {
            EnsureLedger();
            foreach (var row in selected)
            {
                try
                {
                    var result = await _client.DeleteDocumentAsync(
                        DestinationPath, row.Name, CancellationToken.None);
                    if (!result.Success)
                    {
                        failures.Add($"{row.Name}: {(result.Reason.Length > 0 ? result.Reason : result.Message)}");
                        continue;
                    }

                    deleted.Add(row);
                    if (_ledger is not null)
                    {
                        await _ledger.MarkDeletedAsync(DestinationPath, row.Name);
                    }
                }
                catch (Exception ex)
                {
                    failures.Add($"{row.Name}: {ex.Message}");
                }
            }

            foreach (var row in deleted)
            {
                row.PropertyChanged -= OnRemoteDocumentPropertyChanged;
                RemoteDocuments.Remove(row);
            }

            HasRemoteDocuments = RemoteDocuments.Count > 0;
            _suppressDocumentSelection = true;
            AllDocumentsSelected = false;
            SelectedDocumentCount = 0;
            _suppressDocumentSelection = false;
            RemoteDocumentsStatus = RemoteDocuments.Count == 0
                ? "No documents in this folder."
                : $"{RemoteDocuments.Count:N0} document(s) in {DestinationPath}";
            StatusText = failures.Count == 0
                ? $"Deleted {deleted.Count:N0} document(s)."
                : $"Deleted {deleted.Count:N0} document(s); {failures.Count:N0} failed.";

            if (failures.Count > 0)
            {
                SetError(string.Join(" | ", failures.Take(5)));
            }
        }
        catch (Exception ex)
        {
            SetError($"Could not delete the selected documents: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            RefreshDerivedState();
        }
    }

    private void OnRemoteDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EcmsRemoteDocumentRow.IsSelected) || _suppressDocumentSelection)
        {
            return;
        }

        UpdateSelectedDocumentCount();
    }

    private void UpdateSelectedDocumentCount()
    {
        var count = RemoteDocuments.Count(row => row.IsSelected);
        _suppressDocumentSelection = true;
        SelectedDocumentCount = count;
        AllDocumentsSelected = RemoteDocuments.Count > 0 && count == RemoteDocuments.Count;
        _suppressDocumentSelection = false;
        OnPropertyChanged(nameof(SelectedDocumentCountText));
        OnPropertyChanged(nameof(CanDeleteSelectedDocuments));
    }

    // --------------------------------------------------------------------
    // Drop / queue
    // --------------------------------------------------------------------

    public async Task AddDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        if (App.AccessControl.IsBlocked)
        {
            return;
        }

        if (IsBusy)
        {
            SetError("An upload or connection is already running. Wait for it to finish or cancel it.");
            return;
        }

        if (!IsConfigured)
        {
            SetError("Configure the ECMS connection in Settings first.");
            return;
        }

        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            SetError("Select an ECMS destination folder before dropping files.");
            return;
        }

        if (!IsConnected)
        {
            await ConnectAsync();
            if (!IsConnected)
            {
                return;
            }
        }

        ClearError();
        Warnings.Clear();
        RaiseWarningState();
        ResetRun();
        IsBusy = true;
        _cts = new CancellationTokenSource();

        try
        {
            EnsureClientAndService();
            StatusText = "Scanning the dropped folder…";
            _run = await _service!.PrepareAsync(paths, DestinationPath, _cts.Token);
            BuildQueueRows(_run);
            HasRun = _run.Items.Count > 0;
            UpdateCounts();
            StatusText = BuildPreparedStatus(_run);
            if (_run.AlreadyInEcmsCount > 0)
            {
                await RefreshHistoryAsync();
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            SetError($"Could not prepare the upload: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }

        if (_run is not null && AutoStartUpload &&
            (_run.UploadCount > 0 || _run.Items.Any(item => item.NeedsRemoteCheck)))
        {
            await StartUploadAsync();
        }
    }

    [RelayCommand]
    private async Task StartUploadAsync()
    {
        if (App.AccessControl.IsBlocked)
        {
            return;
        }

        if (IsBusy || _run is null || _service is null)
        {
            return;
        }

        if (_run.UploadCount == 0 && !_run.Items.Any(item => item.NeedsRemoteCheck))
        {
            StatusText = "Nothing to upload. Every file is already recorded or skipped.";
            return;
        }

        if (!_run.Items.Any(item =>
                (item.NeedsUpload && item.Status == EcmsUploadStatus.Queued) ||
                item.NeedsRemoteCheck))
        {
            StatusText = "Nothing left to upload in this queue.";
            return;
        }

        ClearError();
        IsBusy = true;
        _cts = new CancellationTokenSource();
        StatusText = $"Uploading {_run.UploadCount:N0} file(s)…";

        try
        {
            var summary = await _service.StartAsync(_run, _cts.Token);
            StatusText = summary.Message;
            LastReportPath = summary.ReportPath;
            HasReport = !string.IsNullOrWhiteSpace(summary.ReportPath);
            UpdateCounts();
            await RefreshHistoryAsync();

            if (Options.AutoImportReports)
            {
                await CheckReportsInternalAsync(_run.StartedUtc, silent: true);
                StartReportWatch(_run.StartedUtc);
            }

            if (SelectedRemoteFolder is not null)
            {
                SelectedRemoteFolder.IsLoaded = false;
                await LoadRemoteFolderAsync(SelectedRemoteFolder);
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Upload cancelled.";
        }
        catch (Exception ex)
        {
            SetError($"Upload stopped: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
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

    /// <summary>
    /// Cancels an active ECMS operation when the remote lock arrives. The
    /// overlay blocks all new drag/drop, connect and upload actions.
    /// </summary>
    public void SuspendForLock()
    {
        if (IsBusy)
        {
            StatusText = "Cancelling — application locked.";
            _cts?.Cancel();
        }

        if (IsFolderOperationRunning)
        {
            FolderOperationText = "Cancelling — application locked.";
            _folderOperationCts?.Cancel();
        }
    }

    [RelayCommand]
    private void CancelFolderOperation()
    {
        if (!IsFolderOperationRunning)
        {
            return;
        }

        FolderOperationText = "Cancelling…";
        _folderOperationCts?.Cancel();
    }

    [RelayCommand]
    private async Task RetryFailedAsync()
    {
        if (IsBusy || _service is null || _run is null)
        {
            return;
        }

        var failed = _run.Items.Where(item => item.Status is
            EcmsUploadStatus.Failed or
            EcmsUploadStatus.Interrupted or
            EcmsUploadStatus.Cancelled).ToList();
        if (failed.Count == 0)
        {
            StatusText = "There are no failed files to retry.";
            return;
        }

        var retryRun = _service.CreateRetryRun(failed, _run.Destination);
        if (retryRun.Items.Count == 0)
        {
            return;
        }

        _run = retryRun;
        BuildQueueRows(_run);
        HasRun = true;
        UpdateCounts();
        await StartUploadAsync();
    }

    [RelayCommand]
    private void ClearFinished()
    {
        if (IsBusy)
        {
            return;
        }

        Queue.Clear();
        VisibleQueue.Clear();
        _rowByItem.Clear();
        _run = null;
        HasRun = false;
        DroppedFoldersText = string.Empty;
        HasDroppedFolders = false;
        StopReportWatch();
        UpdateCounts();
        StatusText = "Queue cleared. The upload history is still available.";
    }

    private void BuildQueueRows(EcmsUploadRun run)
    {
        Queue.Clear();
        VisibleQueue.Clear();
        _rowByItem.Clear();

        foreach (var item in run.Items)
        {
            var row = new EcmsQueueRow(item);
            Queue.Add(row);
            _rowByItem[item] = row;
        }

        var roots = run.DroppedPaths.Count > 0
            ? run.DroppedPaths
            : run.Items
                .Select(item => item.Candidate.SourceRoot)
                .Where(root => !string.IsNullOrWhiteSpace(root))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        DroppedFoldersText = string.Join("   ·   ", roots);
        HasDroppedFolders = roots.Count > 0;

        RebuildVisibleQueue();
    }

    private void RebuildVisibleQueue()
    {
        var visible = new List<EcmsQueueRow>(Queue.Count);
        foreach (var row in Queue)
        {
            if (MatchesQueueFilter(row.Item))
            {
                visible.Add(row);
            }
        }

        VisibleQueue.ReplaceAll(visible);
    }

    private bool MatchesQueueFilter(EcmsUploadWorkItem item) => QueueFilter switch
    {
        "Needs attention" => item.Status is EcmsUploadStatus.Failed or
            EcmsUploadStatus.Interrupted or
            EcmsUploadStatus.Modified or
            EcmsUploadStatus.Cancelled ||
            item.ReportConflict,
        "Queued / uploading" => item.Status is EcmsUploadStatus.Queued or
            EcmsUploadStatus.Checking or
            EcmsUploadStatus.Hashing or
            EcmsUploadStatus.Uploading or
            EcmsUploadStatus.Verifying,
        "Uploaded / verified" => item.Status is EcmsUploadStatus.Uploaded or EcmsUploadStatus.Verified,
        "Skipped" => item.Status is EcmsUploadStatus.Skipped or EcmsUploadStatus.AlreadyInEcms,
        "Failed" => item.Status is EcmsUploadStatus.Failed or EcmsUploadStatus.Interrupted,
        _ => true,
    };

    // --------------------------------------------------------------------
    // History and reports
    // --------------------------------------------------------------------

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        if (_ledger is null || _historyRefreshing)
        {
            return;
        }

        _historyRefreshing = true;
        IsHistoryLoading = true;
        try
        {
            var status = ParseHistoryFilter();
            var records = await _ledger.GetHistoryAsync(
                1000,
                status,
                string.IsNullOrWhiteSpace(HistorySearch) ? null : HistorySearch);
            History.Clear();
            foreach (var record in records)
            {
                History.Add(new EcmsHistoryRow(record));
            }

            HasHistory = History.Count > 0;
            ApplyRecordsToQueue(records);
        }
        catch (Exception ex)
        {
            SetError($"Could not load upload history: {ex.Message}");
        }
        finally
        {
            IsHistoryLoading = false;
            _historyRefreshing = false;
            RefreshDerivedState();
        }
    }

    [RelayCommand]
    private async Task RecheckAsync()
    {
        if (IsBusy || _ledger is null)
        {
            return;
        }

        if (!IsConnected)
        {
            await ConnectAsync();
            if (!IsConnected)
            {
                return;
            }
        }

        try
        {
            EnsureClientAndService();
        }
        catch (Exception ex)
        {
            SetError($"Could not open the ECMS upload service: {ex.Message}");
            return;
        }

        if (_service is null)
        {
            return;
        }

        IsBusy = true;
        _cts = new CancellationTokenSource();
        StatusText = "Re-checking uploaded files against ECMS…";

        try
        {
            var records = await _ledger.GetHistoryAsync(5000, null, null, _cts.Token);
            var result = await _service.RecheckAsync(records, _cts.Token);
            StatusText = result.Message;
            await RefreshHistoryAsync();
            UpdateCounts();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Re-check cancelled.";
        }
        catch (Exception ex)
        {
            SetError($"Re-check failed: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private async Task CheckReportsAsync()
    {
        if (IsReportChecking)
        {
            return;
        }

        await CheckReportsInternalAsync(_run?.StartedUtc ?? DateTime.UtcNow.AddDays(-2), silent: false);
    }

    private void StartReportWatch(DateTime? afterUtc)
    {
        StopReportWatch();
        if (_importer is null || string.IsNullOrWhiteSpace(_options.ReportFolder))
        {
            return;
        }

        _reportWatchAfterUtc = afterUtc;
        _reportWatchTicks = 0;
        _reportWatchTimer = _dispatcher.CreateTimer();
        _reportWatchTimer.Interval = TimeSpan.FromSeconds(15);
        _reportWatchTimer.IsRepeating = true;
        _reportWatchTimer.Tick += async (_, _) =>
        {
            _reportWatchTicks++;
            if (_reportWatchTicks > 8)
            {
                StopReportWatch();
                return;
            }

            await CheckReportsInternalAsync(_reportWatchAfterUtc, silent: true);
        };
        _reportWatchTimer.Start();
    }

    private void StopReportWatch()
    {
        if (_reportWatchTimer is not null)
        {
            _reportWatchTimer.Stop();
            _reportWatchTimer = null;
        }
    }

    private async Task CheckReportsInternalAsync(DateTime? afterUtc, bool silent)
    {
        if (IsReportChecking)
        {
            return;
        }

        if (_importer is null || string.IsNullOrWhiteSpace(_options.ReportFolder))
        {
            return;
        }

        IsReportChecking = true;
        if (!silent)
        {
            StatusText = "Checking for new ECMS reports…";
        }

        try
        {
            var result = await _importer.ImportNewAsync(
                _options.ReportFolder,
                afterUtc,
                _run?.Id,
                CancellationToken.None);

            if (result.Files.Count > 0)
            {
                ReportImportSummary = result.Message;
                ReportImportSeverity = result.Conflicts > 0
                    ? InfoBarSeverity.Error
                    : result.Unmatched > 0
                        ? InfoBarSeverity.Warning
                        : InfoBarSeverity.Success;
                HasReportImportSummary = true;
            }
            else if (!silent)
            {
                ReportImportSummary = result.Message;
                ReportImportSeverity = InfoBarSeverity.Informational;
                HasReportImportSummary = true;
            }

            if (!silent)
            {
                StatusText = result.Message;
            }

            if (result.Conflicts > 0)
            {
                AddWarning($"{result.Conflicts:N0} ECMS report row(s) conflict with verified uploads. Review History.");
            }

            await RefreshHistoryAsync();
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                SetError($"Could not import ECMS reports: {ex.Message}");
            }
        }
        finally
        {
            IsReportChecking = false;
        }
    }

    public async Task ImportReportAsync(string path)
    {
        try
        {
            if (_importer is null)
            {
                EnsureLedger();
            }
        }
        catch (Exception ex)
        {
            SetError($"Could not open the upload ledger: {ex.Message}");
            return;
        }

        if (_importer is null)
        {
            return;
        }

        try
        {
            var result = await _importer.ImportFileAsync(path, _run?.Id);
            ReportImportSummary = result.Message;
            ReportImportSeverity = result.Conflicts > 0
                ? InfoBarSeverity.Error
                : result.Unmatched > 0
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Success;
            HasReportImportSummary = true;
            StatusText = result.Message;
            if (result.Conflicts > 0)
            {
                AddWarning($"{result.Conflicts:N0} report row(s) conflict with verified uploads.");
            }

            await RefreshHistoryAsync();
        }
        catch (Exception ex)
        {
            SetError($"Could not import the ECMS report: {ex.Message}");
        }
    }

    public async Task ExportHistoryAsync(string path)
    {
        if (_ledger is null)
        {
            return;
        }

        try
        {
            var status = ParseHistoryFilter();
            var records = await _ledger.GetHistoryAsync(
                5000,
                status,
                string.IsNullOrWhiteSpace(HistorySearch) ? null : HistorySearch);
            await EcmsUploadReportWriter.WriteRecordsAsync(records, path);
            StatusText = $"Exported {records.Count:N0} row(s) to {path}.";
        }
        catch (Exception ex)
        {
            SetError($"Could not export the report: {ex.Message}");
        }
    }

    // --------------------------------------------------------------------
    // Settings
    // --------------------------------------------------------------------

    public void DismissError() => ClearError();

    public void DismissWarnings()
    {
        Warnings.Clear();
        RaiseWarningState();
    }

    public void DismissReportSummary() => HasReportImportSummary = false;

    public void ShowError(string message) => SetError(message);

    public async Task RetryHistoryRecordAsync(EcmsUploadRecord record)
    {
        if (IsBusy)
        {
            return;
        }

        if (!IsConnected)
        {
            await ConnectAsync();
            if (!IsConnected)
            {
                return;
            }
        }

        try
        {
            EnsureClientAndService();
        }
        catch (Exception ex)
        {
            SetError($"Could not open the ECMS upload service: {ex.Message}");
            return;
        }

        if (_service is null)
        {
            return;
        }

        if (record.Status is not (EcmsUploadStatus.Failed or
            EcmsUploadStatus.Interrupted or
            EcmsUploadStatus.Cancelled))
        {
            return;
        }

        if (!File.Exists(record.SourcePath))
        {
            SetError("The source file no longer exists: " + record.SourcePath);
            return;
        }

        var info = new FileInfo(record.SourcePath);
        if (info.Length != record.SourceSize)
        {
            SetError("The source file changed since the failed attempt. Re-drop the folder so it can be re-checked.");
            return;
        }

        var candidate = new EcmsUploadCandidate
        {
            SourcePath = record.SourcePath,
            SourceRoot = record.LocalRoot,
            RelativePath = record.RelativePath,
            EcmsFolder = record.EcmsFolder,
            FileName = record.FileName,
            Size = record.SourceSize,
            LastWriteUtc = record.SourceMtimeUtc,
            Sha256 = record.Sha256,
        };

        var item = new EcmsUploadWorkItem(candidate)
        {
            LedgerId = record.Id,
            Decision = EcmsUploadDecision.Retry,
            Status = EcmsUploadStatus.Queued,
            Message = "Queued for retry from history.",
            Attempts = record.Attempts,
        };

        var run = new EcmsUploadRun
        {
            Destination = record.EcmsFolder,
            DroppedPaths = new[] { record.SourcePath },
        };
        run.Items.Add(item);

        _run = run;
        BuildQueueRows(run);
        HasRun = true;
        UpdateCounts();
        await StartUploadAsync();
    }

    public async Task ReloadSettingsAndConnectAsync()
    {
        if (IsBusy)
        {
            SetError("Finish or cancel the current upload before changing the ECMS connection.");
            return;
        }

        _settings = _settingsStore.Load();
        _options = EcmsSettingsMapper.LoadOptions(_settings);

        _suppressSettingsSave = true;
        AutoStartUpload = _options.AutoStartUpload;
        PreserveFolderName = _options.PreserveDroppedFolderName;
        _suppressSettingsSave = false;

        StopReportWatch();
        IsConfigured = _options.IsConfigured;
        ConnectionSummary = IsConfigured
            ? $"{_options.BaseUrl} · {_options.User}"
            : "Not configured";
        IsConnected = false;
        RemoteRoots.Clear();
        DestinationPath = string.Empty;
        SelectedRemoteFolder = null;
        ClearRemoteDocuments("Select an ECMS folder to view its documents.");

        _client?.Dispose();
        _client = null;
        _service = null;
        _importer = null;

        if (IsConfigured)
        {
            await ConnectAsync();
        }
        else
        {
            StatusText = "Configure the ECMS connection in Settings.";
        }
    }

    private void EnsureLedger()
    {
        _ledger ??= new EcmsUploadLedger();
        _importer ??= new EcmsReportImporter(_ledger);
    }

    private void EnsureClientAndService()
    {
        EnsureLedger();
        _client ??= new EcmsApiClient(_options.Clone());
        if (_service is null)
        {
            _service = new EcmsUploadService(_client, _ledger!, _options.Clone());
            _service.ItemChanged += OnItemChanged;
            _service.ProgressChanged += OnProgressChanged;
            _service.Warning += OnWarning;
        }
    }

    private void ApplyRecordsToQueue(IReadOnlyList<EcmsUploadRecord> records)
    {
        if (_run is null || records.Count == 0)
        {
            return;
        }

        var byId = records
            .GroupBy(record => record.Id)
            .ToDictionary(group => group.Key, group => group.First());
        foreach (var item in _run.Items)
        {
            if (item.LedgerId <= 0 || !byId.TryGetValue(item.LedgerId, out var record))
            {
                continue;
            }

            item.EcmsReportStatus = record.EcmsReportStatus;
            item.EcmsReportRemarks = record.EcmsRemarks;
            item.ReportConflict = record.ReportConflict;
            item.Verification = record.Verification;
            if (record.Status != item.Status && !item.IsActive)
            {
                item.Status = record.Status;
            }

            if (!string.IsNullOrWhiteSpace(record.Remarks) && !item.IsActive)
            {
                item.Remarks = record.Remarks;
            }

            if (_rowByItem.TryGetValue(item, out var row))
            {
                row.Refresh();
            }
        }
    }

    // --------------------------------------------------------------------
    // Events from the service
    // --------------------------------------------------------------------

    private void OnItemChanged(EcmsUploadWorkItem item)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_rowByItem.TryGetValue(item, out var row))
            {
                row.Refresh();
            }

            UpdateCounts();
        });
    }

    private void OnProgressChanged(EcmsUploadProgress progress)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (!string.IsNullOrWhiteSpace(progress.Message))
            {
                StatusText = progress.Message;
            }
        });
    }

    private void OnWarning(string message)
    {
        _dispatcher.TryEnqueue(() => AddWarning(message));
    }

    // --------------------------------------------------------------------
    // Counts and state
    // --------------------------------------------------------------------

    private void UpdateCounts()
    {
        if (_run is null)
        {
            TotalCount = 0;
            QueuedCount = 0;
            SkippedCount = 0;
            UploadedCount = 0;
            VerifiedCount = 0;
            FailedCount = 0;
            ModifiedCount = 0;
            AlreadyCount = 0;
            TotalBytes = 0;
        }
        else
        {
            TotalCount = _run.Items.Count;
            QueuedCount = _run.Items.Count(item => item.Status is EcmsUploadStatus.Queued or
                EcmsUploadStatus.Checking or
                EcmsUploadStatus.Hashing or
                EcmsUploadStatus.Uploading or
                EcmsUploadStatus.Verifying);
            SkippedCount = _run.Items.Count(item =>
                item.Decision is EcmsUploadDecision.SkipVerified or EcmsUploadDecision.VerifyThenSkip ||
                item.Status is EcmsUploadStatus.Skipped or EcmsUploadStatus.AlreadyInEcms);
            UploadedCount = _run.Items.Count(item => item.Status is EcmsUploadStatus.Uploaded or EcmsUploadStatus.Verified);
            VerifiedCount = _run.Items.Count(item => item.Status == EcmsUploadStatus.Verified);
            FailedCount = _run.Items.Count(item => item.Status == EcmsUploadStatus.Failed);
            ModifiedCount = _run.Items.Count(item => item.Status == EcmsUploadStatus.Modified);
            AlreadyCount = _run.Items.Count(item => item.Status == EcmsUploadStatus.AlreadyInEcms);
            TotalBytes = _run.Items.Sum(item => item.Candidate.Size);
        }

        OnPropertyChanged(nameof(TotalCountText));
        OnPropertyChanged(nameof(QueuedCountText));
        OnPropertyChanged(nameof(SkippedCountText));
        OnPropertyChanged(nameof(UploadedCountText));
        OnPropertyChanged(nameof(VerifiedCountText));
        OnPropertyChanged(nameof(FailedCountText));
        OnPropertyChanged(nameof(ModifiedCountText));
        OnPropertyChanged(nameof(AlreadyCountText));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(QueueSummary));
        RefreshDerivedState();
    }

    private void RefreshDerivedState()
    {
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanDrop));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(CanRecheck));
        OnPropertyChanged(nameof(CanCheckReports));
        OnPropertyChanged(nameof(CanChangeSettings));
        OnPropertyChanged(nameof(CanCreateFolder));
        OnPropertyChanged(nameof(CanRefreshDocuments));
        OnPropertyChanged(nameof(CanDeleteSelectedDocuments));
        OnPropertyChanged(nameof(HasNoRemoteDocuments));
        OnPropertyChanged(nameof(SelectedDocumentCountText));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningText));
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(HasReportImportSummary));
    }

    private void ResetRun()
    {
        StopReportWatch();
        Queue.Clear();
        VisibleQueue.Clear();
        _rowByItem.Clear();
        _run = null;
        HasRun = false;
        DroppedFoldersText = string.Empty;
        HasDroppedFolders = false;
        LastReportPath = string.Empty;
        HasReport = false;
        ReportImportSummary = string.Empty;
        HasReportImportSummary = false;
        UpdateCounts();
    }

    private EcmsUploadStatus? ParseHistoryFilter() => HistoryFilter switch
    {
        "Failed" => EcmsUploadStatus.Failed,
        "Interrupted" => EcmsUploadStatus.Interrupted,
        "Modified" => EcmsUploadStatus.Modified,
        "Verified" => EcmsUploadStatus.Verified,
        "Skipped" => EcmsUploadStatus.Skipped,
        "Already in ECMS" => EcmsUploadStatus.AlreadyInEcms,
        "Uploaded" => EcmsUploadStatus.Uploaded,
        _ => null,
    };

    private static string BuildPreparedStatus(EcmsUploadRun run)
    {
        if (run.Items.Count == 0)
        {
            return "No PDF files were found in the dropped item(s).";
        }

        var parts = new List<string> { $"{run.Items.Count:N0} PDF(s) found" };
        if (run.UploadCount > 0)
        {
            parts.Add($"{run.UploadCount:N0} to upload");
        }

        if (run.SkippedCount > 0)
        {
            parts.Add($"{run.SkippedCount:N0} already recorded");
        }

        if (run.ModifiedCount > 0)
        {
            parts.Add($"{run.ModifiedCount:N0} modified");
        }

        if (run.AlreadyInEcmsCount > 0)
        {
            parts.Add($"{run.AlreadyInEcmsCount:N0} already in ECMS");
        }

        return string.Join(" · ", parts) + ".";
    }

    private void AddWarning(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        Warnings.Add(message);
        while (Warnings.Count > 20)
        {
            Warnings.RemoveAt(0);
        }

        RaiseWarningState();
    }

    private bool BeginFolderOperation(string title, string text)
    {
        if (IsFolderOperationRunning)
        {
            return false;
        }

        _folderOperationCts?.Dispose();
        _folderOperationCts = new CancellationTokenSource();
        FolderOperationTitle = title;
        FolderOperationText = text;
        IsFolderOperationRunning = true;
        return true;
    }

    private void EndFolderOperation()
    {
        IsFolderOperationRunning = false;
        _folderOperationCts?.Dispose();
        _folderOperationCts = null;
    }

    private void RaiseWarningState()
    {
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningText));
    }

    private void SetError(string message)
    {
        HasError = true;
        ErrorMessage = message;
        StatusText = message;
    }

    private void ClearError()
    {
        HasError = false;
        ErrorMessage = string.Empty;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):N2} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        >= 1024 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes:N0} B",
    };

    // --------------------------------------------------------------------
    // Property change hooks
    // --------------------------------------------------------------------

    partial void OnIsBusyChanged(bool value) => RefreshDerivedState();

    partial void OnIsConnectedChanged(bool value) => RefreshDerivedState();

    partial void OnIsConfiguredChanged(bool value) => RefreshDerivedState();

    partial void OnDestinationPathChanged(string value) => RefreshDerivedState();

    partial void OnHasRunChanged(bool value) => RefreshDerivedState();

    partial void OnHasHistoryChanged(bool value) => RefreshDerivedState();

    partial void OnHasRemoteDocumentsChanged(bool value) =>
        OnPropertyChanged(nameof(HasNoRemoteDocuments));

    partial void OnSelectedDocumentCountChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedDocumentCountText));
        OnPropertyChanged(nameof(CanDeleteSelectedDocuments));
    }

    partial void OnIsLoadingDocumentsChanged(bool value) => RefreshDerivedState();

    partial void OnAllDocumentsSelectedChanged(bool value)
    {
        if (_suppressDocumentSelection)
        {
            return;
        }

        _suppressDocumentSelection = true;
        foreach (var row in RemoteDocuments)
        {
            row.IsSelected = value;
        }

        _suppressDocumentSelection = false;
        UpdateSelectedDocumentCount();
    }

    partial void OnIsReportCheckingChanged(bool value) => RefreshDerivedState();

    partial void OnQueueFilterChanged(string value) => RebuildVisibleQueue();

    partial void OnHistoryFilterChanged(string value)
    {
        _ = RefreshHistoryAsync();
    }

    partial void OnAutoStartUploadChanged(bool value)
    {
        if (_suppressSettingsSave)
        {
            return;
        }

        _settings.EcmsAutoStartUpload = value;
        _options.AutoStartUpload = value;
        _settingsStore.Save(_settings);
    }

    partial void OnPreserveFolderNameChanged(bool value)
    {
        if (_suppressSettingsSave)
        {
            return;
        }

        _settings.EcmsPreserveDroppedFolderName = value;
        _options.PreserveDroppedFolderName = value;
        if (_service is not null)
        {
            _service.Options.PreserveDroppedFolderName = value;
        }

        _settingsStore.Save(_settings);
    }

    public void Dispose()
    {
        try
        {
            StopReportWatch();
            _cts?.Cancel();
            _cts?.Dispose();
            _folderOperationCts?.Cancel();
            _folderOperationCts?.Dispose();
            _client?.Dispose();
        }
        catch
        {
        }
    }
}
