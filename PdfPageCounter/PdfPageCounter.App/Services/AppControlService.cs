using Microsoft.UI.Dispatching;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter_App.Services;

public sealed class AccessStatusChangedEventArgs : EventArgs
{
    public AccessStatus Status { get; init; }

    public string Message { get; init; } = string.Empty;

    public DateTimeOffset CheckedAtUtc { get; init; }

    public string Error { get; init; } = string.Empty;

    public bool IsBlocked => Status != AccessStatus.Unlocked;
}

/// <summary>
/// Owns the control-plane polling loop and translates responses into an
/// <see cref="AccessStatus"/> for the window. Strict launch policy: the app is
/// blocked until one lookup succeeds. While running, three consecutive failures
/// block the session; a success recovers it automatically.
/// </summary>
public sealed class AppControlService : IDisposable
{
    private static readonly TimeSpan NormalInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BlockedInterval = TimeSpan.FromMinutes(2);
    private static readonly object LogLock = new();

    private readonly DispatcherQueue _dispatcher;
    private readonly AppControlClient _client;
    private readonly AccessGate _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly TaskCompletionSource<bool> _firstCheck =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task? _loop;
    private bool _started;
    private bool _disposed;
    private DateTimeOffset? _lastCheckedUtc;
    private string _lastError = string.Empty;

    public AppControlService(DispatcherQueue dispatcher, AppControlClient? client = null)
    {
        _dispatcher = dispatcher;
        _client = client ?? new AppControlClient();
    }

    public event EventHandler<AccessStatusChangedEventArgs>? StatusChanged;

    public AccessStatus Status => _gate.Status;

    public string Message => _gate.Message;

    public bool IsBlocked => _gate.IsBlocked;

    public DateTimeOffset? LastCheckedUtc => _lastCheckedUtc;

    public string LastError => _lastError;

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>
    /// Completes after the first control lookup succeeds or fails. The startup
    /// update check waits for this so a background dialog cannot appear over the
    /// access screen.
    /// </summary>
    public Task WaitForFirstCheckAsync() => _firstCheck.Task;

    public async Task CheckNowAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await CheckAsync(_cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Closing or retrying while a request is in flight.
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await CheckAsync(token).ConfigureAwait(false);

            var interval = _gate.Status == AccessStatus.Unlocked
                ? NormalInterval
                : BlockedInterval;

            try
            {
                await Task.Delay(interval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task CheckAsync(CancellationToken token)
    {
        try
        {
            await _checkLock.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }

            var result = await _client.GetStateAsync(token).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                _lastError = string.Empty;
                _gate.ApplySuccess(result.State);
                WriteLog("read", result, _gate);
            }
            else
            {
                _lastError = result.Error;
                _gate.ApplyFailure(result.Error);
                WriteLog("failed", result, _gate);
            }

            _lastCheckedUtc = DateTimeOffset.UtcNow;
            _firstCheck.TrySetResult(true);
            Notify();
        }
        catch (OperationCanceledException)
        {
            // The app is closing; leave the last known state untouched.
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _gate.ApplyFailure(ex.Message);
            _lastCheckedUtc = DateTimeOffset.UtcNow;
            WriteLogMessage($"failed error=\"{ex.Message}\"");
            _firstCheck.TrySetResult(true);
            Notify();
        }
        finally
        {
            _checkLock.Release();
        }
    }

    private void Notify()
    {
        var args = new AccessStatusChangedEventArgs
        {
            Status = _gate.Status,
            Message = _gate.Message,
            CheckedAtUtc = _lastCheckedUtc ?? DateTimeOffset.UtcNow,
            Error = _lastError,
        };

        if (_dispatcher.HasThreadAccess)
        {
            StatusChanged?.Invoke(this, args);
            return;
        }

        _dispatcher.TryEnqueue(() => StatusChanged?.Invoke(this, args));
    }

    private static void WriteLog(string result, AppControlFetchResult fetch, AccessGate gate)
    {
        var error = string.IsNullOrWhiteSpace(fetch.Error) ? string.Empty : $" error=\"{fetch.Error}\"";
        WriteLogMessage(
            $"result={result} status={gate.Status} locked={fetch.State.Locked} " +
            $"http={fetch.Status}{error}");
    }

    private static void WriteLogMessage(string line)
    {
        try
        {
            lock (LogLock)
            {
                var folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LumeedPcount");
                Directory.CreateDirectory(folder);

                var path = Path.Combine(folder, "access.log");
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 256 * 1024)
                {
                    File.Delete(path);
                }

                File.AppendAllText(
                    path,
                    $"[{DateTimeOffset.Now:O}] {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // Diagnostics must never affect the app.
        }
    }

    public void Stop()
    {
        if (!_cts.IsCancellationRequested)
        {
            _cts.Cancel();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _client.Dispose();
    }
}
