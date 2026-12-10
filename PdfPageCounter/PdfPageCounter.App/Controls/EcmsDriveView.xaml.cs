using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PdfPageCounter_App.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace PdfPageCounter_App.Controls;

/// <summary>Hosts the ECMS Drive tab: remote tree, drag/drop, queue and history.</summary>
public sealed partial class EcmsDriveView : UserControl
{
    private int _dragDepth;

    public EcmsDriveView()
    {
        InitializeComponent();
    }

    private EcmsDriveViewModel? ViewModel => DataContext as EcmsDriveViewModel;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            await ViewModel.InitializeAsync();
        }
    }

    private async void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (ViewModel is not null)
        {
            await ViewModel.InitializeAsync();
        }
    }

    // --------------------------------------------------------------------
    // Remote tree
    // --------------------------------------------------------------------

    private async void RemoteTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (args.InvokedItem is EcmsRemoteFolderViewModel node)
        {
            await ViewModel.SelectRemoteFolderAsync(node);
        }
        else if (args.InvokedItem is TreeViewItem { DataContext: EcmsRemoteFolderViewModel itemNode })
        {
            await ViewModel.SelectRemoteFolderAsync(itemNode);
        }
        else if (args.InvokedItem is TreeViewNode { Content: EcmsRemoteFolderViewModel treeNode })
        {
            await ViewModel.SelectRemoteFolderAsync(treeNode);
        }
    }

    private async void RemoteTree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (args.Node.Content is EcmsRemoteFolderViewModel node)
        {
            await ViewModel.LoadRemoteChildrenAsync(node);
        }
    }

    private async void CopyAllPathsMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null ||
            sender is not MenuFlyoutItem { Tag: EcmsRemoteFolderViewModel node })
        {
            return;
        }

        await ViewModel.CopyAllFolderPathsAsync(node);
    }

    private async void DeleteAllFilesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null ||
            sender is not MenuFlyoutItem { Tag: EcmsRemoteFolderViewModel node })
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete all files",
            Content = $"Delete every document under:{Environment.NewLine}{node.Path}" +
                      Environment.NewLine + Environment.NewLine +
                      "This includes every document in all subfolders. The folders themselves " +
                      "stay in place, but the documents go to the ECMS trash. " +
                      "This cannot be undone from this app." +
                      Environment.NewLine + Environment.NewLine +
                      "Continue?",
            PrimaryButtonText = "Delete all files",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteAllFilesAsync(node);
        }
    }

    // --------------------------------------------------------------------
    // Drop handling
    // --------------------------------------------------------------------

    private static bool HasStorageItems(DragEventArgs e) =>
        e.DataView.Contains(StandardDataFormats.StorageItems);

    private void DropSurface_DragEnter(object sender, DragEventArgs e)
    {
        if (!HasStorageItems(e))
        {
            return;
        }

        _dragDepth++;
        DropOverlay.Visibility = Visibility.Visible;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Upload to ECMS";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
        e.Handled = true;
    }

    private void DropSurface_DragOver(object sender, DragEventArgs e)
    {
        if (!HasStorageItems(e))
        {
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Upload to ECMS";
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private void DropSurface_DragLeave(object sender, DragEventArgs e)
    {
        _dragDepth = Math.Max(0, _dragDepth - 1);
        if (_dragDepth == 0)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private async void DropSurface_Drop(object sender, DragEventArgs e)
    {
        _dragDepth = 0;
        DropOverlay.Visibility = Visibility.Collapsed;
        e.Handled = true;

        if (ViewModel is null || !HasStorageItems(e))
        {
            return;
        }

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items
                .Select(item => item.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();

            if (paths.Count == 0)
            {
                ViewModel.ShowError("The dropped item does not expose a filesystem path. Drop it from File Explorer instead.");
                return;
            }

            if (paths.Count < items.Count)
            {
                ViewModel.ShowError("Some dropped items did not expose a local path and were ignored.");
            }

            await ViewModel.AddDroppedPathsAsync(paths);
        }
        catch (Exception ex)
        {
            ViewModel.ShowError("Could not read the dropped item: " + ex.Message);
        }
    }

    // --------------------------------------------------------------------
    // Pickers
    // --------------------------------------------------------------------

    private async void ChooseFilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeFilter.Add(".pdf");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0)
        {
            await ViewModel.AddDroppedPathsAsync(files.Select(file => file.Path).ToList());
        }
    }

    private async void ChooseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            await ViewModel.AddDroppedPathsAsync([folder.Path]);
        }
    }

    // --------------------------------------------------------------------
    // Settings and reports
    // --------------------------------------------------------------------

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var dialog = new EcmsSettingsDialog
        {
            XamlRoot = XamlRoot,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await ViewModel.ReloadSettingsAndConnectAsync();
        }
    }

    private void OpenReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || string.IsNullOrWhiteSpace(ViewModel.LastReportPath))
        {
            return;
        }

        var path = ViewModel.LastReportPath;
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true,
                });
            }
            else
            {
                var folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = folder,
                        UseShellExecute = true,
                    });
                }
            }
        }
        catch
        {
            // Explorer is best-effort.
        }
    }

    private async void ImportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".csv");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            await ViewModel.ImportReportAsync(file.Path);
        }
    }

    private async void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"ECMS-Upload-History-{DateTime.Now:yyyyMMdd-HHmm}",
        };
        picker.FileTypeChoices.Add("CSV report", new List<string> { ".csv" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is not null)
        {
            await ViewModel.ExportHistoryAsync(file.Path);
        }
    }

    private void HistorySearch_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && ViewModel is not null)
        {
            ViewModel.RefreshHistoryCommand.Execute(null);
        }
    }

    private async void RetryHistoryRow_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not FrameworkElement { DataContext: EcmsHistoryRow row })
        {
            return;
        }

        await ViewModel.RetryHistoryRecordAsync(row.Record);
    }

    private void ErrorInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel?.DismissError();
    }

    private void ReportInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel?.DismissReportSummary();
    }

    private void WarningsInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel?.DismissWarnings();
    }

    private async void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var nameBox = new TextBox
        {
            PlaceholderText = "Folder name",
            Header = "New folder name",
            Text = string.Empty,
        };

        var dialog = new ContentDialog
        {
            Title = "New ECMS folder",
            Content = nameBox,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.CreateFolderAsync(nameBox.Text);
        }
    }

    private async void DeleteSelectedDocumentsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || ViewModel.SelectedDocumentCount <= 0)
        {
            return;
        }

        var warning = new TextBlock
        {
            Text =
                $"Delete {ViewModel.SelectedDocumentCount:N0} document(s) from:" +
                Environment.NewLine + Environment.NewLine +
                ViewModel.DestinationPath +
                Environment.NewLine + Environment.NewLine +
                "The ECMS delete API moves them to the DMS trash. This cannot be undone from this app.",
            TextWrapping = TextWrapping.Wrap,
        };
        var confirmBox = new TextBox
        {
            Header = "Type DELETE to confirm",
            PlaceholderText = "DELETE",
        };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(warning);
        panel.Children.Add(confirmBox);

        var dialog = new ContentDialog
        {
            Title = "Delete documents",
            Content = panel,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            XamlRoot = XamlRoot,
        };
        confirmBox.TextChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = string.Equals(
                confirmBox.Text.Trim(), "DELETE", StringComparison.Ordinal);
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.DeleteSelectedDocumentsAsync();
        }
    }
}
