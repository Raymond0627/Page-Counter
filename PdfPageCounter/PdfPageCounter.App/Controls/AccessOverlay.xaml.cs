using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PdfPageCounter_App.Services;

namespace PdfPageCounter_App.Controls;

/// <summary>
/// Full-window access screen. Shown while the control server is being queried,
/// when the administrator has locked the app, or when internet verification is
/// unavailable. The overlay intentionally covers every tab so no work can start.
/// </summary>
public sealed partial class AccessOverlay : UserControl
{
    public AccessOverlay()
    {
        InitializeComponent();
        VersionText.Text = $"Version {UpdateService.CurrentVersionText}";
        ShowVerifying();
    }

    public event EventHandler? CheckAgainRequested;

    public void ShowVerifying()
    {
        Visibility = Visibility.Visible;
        BusyRing.Visibility = Visibility.Visible;
        BusyRing.IsActive = true;
        StatusIcon.Visibility = Visibility.Collapsed;
        TitleText.Text = "Checking access…";
        MessageText.Text = "Verifying this copy of Lumeed Pcount with the Lumeed control service.";
        CheckAgainButton.Visibility = Visibility.Collapsed;
        CheckAgainButton.IsEnabled = true;
        DetailText.Text = string.Empty;
    }

    public void ShowLocked(string message)
    {
        Visibility = Visibility.Visible;
        BusyRing.IsActive = false;
        BusyRing.Visibility = Visibility.Collapsed;
        StatusIcon.Visibility = Visibility.Visible;
        StatusIcon.Glyph = "\uE72E"; // Lock
        TitleText.Text = "Application locked";
        MessageText.Text = message;
        CheckAgainButton.Visibility = Visibility.Visible;
        CheckAgainButton.IsEnabled = true;
        DetailText.Text = "Unlocking happens automatically after the administrator restores access.";
    }

    public void ShowUnverified(string error)
    {
        Visibility = Visibility.Visible;
        BusyRing.IsActive = false;
        BusyRing.Visibility = Visibility.Collapsed;
        StatusIcon.Visibility = Visibility.Visible;
        StatusIcon.Glyph = "\uE7BA"; // Warning
        TitleText.Text = "Unable to verify access";
        MessageText.Text = "Internet access is required to confirm this application's status. " +
                           "Connect to the network, then try again.";
        CheckAgainButton.Visibility = Visibility.Visible;
        CheckAgainButton.IsEnabled = true;
        DetailText.Text = string.IsNullOrWhiteSpace(error)
            ? "The control server could not be reached."
            : $"Last error: {error}";
    }

    public void ShowUnlocked()
    {
        Visibility = Visibility.Collapsed;
        BusyRing.IsActive = false;
        CheckAgainButton.IsEnabled = true;
    }

    public void SetChecking()
    {
        CheckAgainButton.IsEnabled = false;
        DetailText.Text = "Checking…";
    }

    private void CheckAgainButton_Click(object sender, RoutedEventArgs e)
    {
        SetChecking();
        CheckAgainRequested?.Invoke(this, EventArgs.Empty);
    }
}
