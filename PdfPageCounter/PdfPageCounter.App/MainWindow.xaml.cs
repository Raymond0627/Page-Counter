using Microsoft.UI.Xaml;
using PdfPageCounter.Core.Services;
using PdfPageCounter_App.Services;

namespace PdfPageCounter_App;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    private AccessStatus _lastAccessStatus = AccessStatus.Verifying;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon("Assets/AppIcon.ico");

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));

        // Apply the persisted theme to the whole window on startup.
        App.ThemeManager.ApplyTo((FrameworkElement)Content);

        // The access layer is visible by default and starts in the verifying
        // state, so no work can begin before the control server answers.
        AccessLayer.CheckAgainRequested += AccessLayer_CheckAgainRequested;
        App.AccessControl.StatusChanged += AccessControl_StatusChanged;
        Closed += MainWindow_Closed;

        ApplyAccessStatus(
            App.AccessControl.Status,
            App.AccessControl.Message,
            suspendRunningWork: false);

        App.AccessControl.Start();
    }

    private void AccessControl_StatusChanged(object? sender, AccessStatusChangedEventArgs e)
    {
        var suspendRunningWork =
            _lastAccessStatus == AccessStatus.Unlocked && e.IsBlocked;

        _lastAccessStatus = e.Status;
        ApplyAccessStatus(e.Status, e.Message, suspendRunningWork);
    }

    private async void AccessLayer_CheckAgainRequested(object? sender, EventArgs e)
    {
        await App.AccessControl.CheckNowAsync();
    }

    private void ApplyAccessStatus(
        AccessStatus status,
        string message,
        bool suspendRunningWork)
    {
        switch (status)
        {
            case AccessStatus.Unlocked:
                AccessLayer.ShowUnlocked();
                SetContentBlocked(false);
                break;

            case AccessStatus.Locked:
                if (suspendRunningWork)
                {
                    SuspendMainPage();
                }
                AccessLayer.ShowLocked(message);
                SetContentBlocked(true);
                break;

            case AccessStatus.Unverified:
                if (suspendRunningWork)
                {
                    SuspendMainPage();
                }
                AccessLayer.ShowUnverified(App.AccessControl.LastError);
                SetContentBlocked(true);
                break;

            default:
                AccessLayer.ShowVerifying();
                SetContentBlocked(true);
                break;
        }
    }

    private void SetContentBlocked(bool blocked)
    {
        RootFrame.IsHitTestVisible = !blocked;
        RootFrame.IsEnabled = !blocked;
        RootFrame.Opacity = blocked ? 0.18 : 1;
    }

    private void SuspendMainPage()
    {
        if (RootFrame.Content is MainPage page)
        {
            page.SuspendForLock();
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        App.AccessControl.StatusChanged -= AccessControl_StatusChanged;
        App.AccessControl.Stop();
    }
}
