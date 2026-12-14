using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;
using PdfPageCounter_App.Services;

namespace PdfPageCounter_App.Services;

/// <summary>
/// Checks the public GitHub release feed, prompts for updates, downloads the
/// installer and hands off to a small hidden updater that installs silently and
/// restarts the app. Updates are never installed without user consent.
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan PromptCooldown = TimeSpan.FromHours(24);

    private readonly SettingsStore _store = new();
    private readonly Version _currentVersion;
    private bool _promptOpen;

    public UpdateService()
    {
        _currentVersion = typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);
    }

    public static string CurrentVersionText
    {
        get
        {
            var version = typeof(App).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }

    public string UpdatesFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumeedPcount",
        "updates");

    public async Task CheckOnStartupAsync(XamlRoot xamlRoot, Func<bool> isBusy)
    {
        try
        {
            if (App.AccessControl.IsBlocked)
            {
                return;
            }

            var settings = _store.Load();
            if (!settings.CheckForUpdatesOnStartup)
            {
                return;
            }

            if (settings.LastUpdateCheckUtc is { } lastCheck &&
                DateTime.UtcNow - lastCheck.ToUniversalTime() < CheckInterval)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(8));
            if (isBusy())
            {
                return;
            }

            var update = await FetchAsync(CancellationToken.None);
            settings = _store.Load();
            settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _store.Save(settings);

            if (update is null)
            {
                return;
            }

            if (IsSkippedRecently(settings, update))
            {
                return;
            }

            await PromptAsync(update, xamlRoot, isBusy);
        }
        catch
        {
            // An update check must never affect normal app startup.
        }
    }

    public async Task CheckManuallyAsync(XamlRoot xamlRoot, Func<bool> isBusy)
    {
        if (App.AccessControl.IsBlocked)
        {
            return;
        }

        if (isBusy())
        {
            await ShowMessageAsync(
                xamlRoot,
                "Update check",
                "Finish the current scan or upload before checking for updates.");
            return;
        }

        try
        {
            var update = await FetchAsync(CancellationToken.None);
            var settings = _store.Load();
            settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _store.Save(settings);

            if (update is null)
            {
                await ShowMessageAsync(
                    xamlRoot,
                    "You're up to date",
                    $"Version {CurrentVersionText} is the latest release.");
                return;
            }

            await PromptAsync(update, xamlRoot, isBusy);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync(xamlRoot, "Update check failed", ex.Message);
        }
    }

    private async Task<AppUpdateInfo?> FetchAsync(CancellationToken cancellationToken)
    {
        using var client = new GitHubUpdateClient();
        return await client.GetLatestAsync(_currentVersion, cancellationToken);
    }

    private async Task PromptAsync(AppUpdateInfo update, XamlRoot xamlRoot, Func<bool> isBusy)
    {
        if (App.AccessControl.IsBlocked)
        {
            return;
        }

        if (_promptOpen)
        {
            return;
        }

        _promptOpen = true;
        try
        {
            var notes = (update.Notes ?? string.Empty).Trim();
            if (notes.Length > 1200)
            {
                notes = notes[..1200] + "…";
            }

            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = $"A new version is available: {update.Version}",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock
            {
                Text = "The app will download the update, close, install silently and restart. " +
                       "Windows may ask for administrator permission.",
                TextWrapping = TextWrapping.Wrap,
            });
            if (notes.Length > 0)
            {
                panel.Children.Add(new ScrollViewer
                {
                    MaxHeight = 190,
                    Content = new TextBlock
                    {
                        Text = notes,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                    },
                });
            }

            var dialog = new ContentDialog
            {
                Title = $"Update available — v{update.Version}",
                Content = panel,
                PrimaryButtonText = "Download & install",
                SecondaryButtonText = "Release page",
                CloseButtonText = "Later",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = xamlRoot,
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                await DownloadAndInstallAsync(update, xamlRoot, isBusy);
                return;
            }

            RecordSkip(update);
            if (result == ContentDialogResult.Secondary)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = update.ReleaseUrl,
                    UseShellExecute = true,
                });
            }
        }
        catch
        {
            // Another dialog may already be open; never crash the app over this.
        }
        finally
        {
            _promptOpen = false;
        }
    }

    private async Task DownloadAndInstallAsync(AppUpdateInfo update, XamlRoot xamlRoot, Func<bool> isBusy)
    {
        if (App.AccessControl.IsBlocked)
        {
            return;
        }

        if (isBusy())
        {
            await ShowMessageAsync(
                xamlRoot,
                "Update",
                "Finish the current scan or upload before installing the update.");
            return;
        }

        Directory.CreateDirectory(UpdatesFolder);
        var installerPath = Path.Combine(UpdatesFolder, Path.GetFileName(update.AssetName));
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        var status = new TextBlock { Text = "Preparing download…", TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(status);
        panel.Children.Add(progressBar);

        using var cancellation = new CancellationTokenSource();
        var progressDialog = new ContentDialog
        {
            Title = $"Downloading v{update.Version}",
            Content = panel,
            CloseButtonText = "Cancel",
            XamlRoot = xamlRoot,
        };
        progressDialog.CloseButtonClick += (_, args) =>
        {
            args.Cancel = true;
            cancellation.Cancel();
            status.Text = "Cancelling…";
        };

        _ = progressDialog.ShowAsync();
        try
        {
            using var client = new GitHubUpdateClient();
            var progress = new Progress<double>(value =>
            {
                progressBar.Value = value;
                status.Text = $"Downloading update… {value:0}%";
            });
            await client.DownloadAsync(update, installerPath, progress, cancellation.Token);
            progressDialog.Hide();
        }
        catch (OperationCanceledException)
        {
            progressDialog.Hide();
            return;
        }
        catch (Exception ex)
        {
            progressDialog.Hide();
            await ShowMessageAsync(xamlRoot, "Update download failed", ex.Message);
            return;
        }

        try
        {
            LaunchUpdater(installerPath);
            Application.Current.Exit();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync(xamlRoot, "Update installer failed to start", ex.Message);
        }
    }

    private void LaunchUpdater(string installerPath)
    {
        var appPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(appPath))
        {
            throw new InvalidOperationException("Could not determine the installed application path.");
        }

        Directory.CreateDirectory(UpdatesFolder);
        var scriptPath = Path.Combine(UpdatesFolder, "apply-update.ps1");
        var logPath = Path.Combine(UpdatesFolder, "update.log");
        File.WriteAllText(scriptPath, """
            param(
                [Parameter(Mandatory = $true)][string]$Installer,
                [Parameter(Mandatory = $true)][string]$AppPath,
                [Parameter(Mandatory = $true)][int]$WaitPid
            )

            $log = Join-Path $env:LOCALAPPDATA 'LumeedPcount\updates\update.log'
            try {
                $deadline = (Get-Date).AddSeconds(60)
                while ((Get-Process -Id $WaitPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
                    Start-Sleep -Milliseconds 500
                }
                Start-Sleep -Seconds 1
                Add-Content -Path $log -Value "$(Get-Date -Format o) running setup"
                $setup = Start-Process -FilePath $Installer `
                    -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/FORCECLOSEAPPLICATIONS' `
                    -Verb RunAs -PassThru -Wait
                Add-Content -Path $log -Value "$(Get-Date -Format o) setup exit $($setup.ExitCode)"
            }
            catch {
                Add-Content -Path $log -Value "$(Get-Date -Format o) update error: $($_.Exception.Message)"
            }
            finally {
                Start-Process -FilePath $AppPath
            }
            """);

        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-Installer");
        startInfo.ArgumentList.Add(installerPath);
        startInfo.ArgumentList.Add("-AppPath");
        startInfo.ArgumentList.Add(appPath);
        startInfo.ArgumentList.Add("-WaitPid");
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString());

        Process.Start(startInfo);
    }

    private void RecordSkip(AppUpdateInfo update)
    {
        var settings = _store.Load();
        settings.SkippedUpdateVersion = update.Version.ToString();
        settings.SkippedUpdateAtUtc = DateTime.UtcNow;
        _store.Save(settings);
    }

    private static bool IsSkippedRecently(AppSettings settings, AppUpdateInfo update)
    {
        if (!string.Equals(settings.SkippedUpdateVersion, update.Version.ToString(), StringComparison.OrdinalIgnoreCase) ||
            settings.SkippedUpdateAtUtc is not { } skippedAt)
        {
            return false;
        }

        return DateTime.UtcNow - skippedAt.ToUniversalTime() < PromptCooldown;
    }

    private async Task ShowMessageAsync(XamlRoot xamlRoot, string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "OK",
                XamlRoot = xamlRoot,
            };
            await dialog.ShowAsync();
        }
        catch
        {
            // A different dialog may be open; ignore.
        }
    }
}
