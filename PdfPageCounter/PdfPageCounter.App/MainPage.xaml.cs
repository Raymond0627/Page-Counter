using System.Diagnostics;
using System.IO;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;
using PdfPageCounter_App.Controls;
using PdfPageCounter_App.Services;
using PdfPageCounter_App.ViewModels;
using Windows.Storage.Pickers;
using Windows.Storage;

namespace PdfPageCounter_App;

public sealed partial class MainPage : Page
{
    private readonly MainViewModel _viewModel;
    private readonly UpdateService _updateService = new();

    // Suppresses the theme handler while the radio buttons are initialized from
    // the saved theme, so startup does not re-save settings.
    private bool _applyingInitialTheme = true;

    public MainPage()
    {
        InitializeComponent();

        _viewModel = new MainViewModel(DispatcherQueue.GetForCurrentThread());
        DataContext = _viewModel;

        var current = App.ThemeManager.Current;
        ThemeSystem.IsChecked = current == AppTheme.System;
        ThemeLight.IsChecked = current == AppTheme.Light;
        ThemeDark.IsChecked = current == AppTheme.Dark;

        _viewModel.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_viewModel.Settings.ShowDuplicateCount) or
                                  nameof(_viewModel.Settings.ShowDuplicatePages) or
                                  nameof(_viewModel.Settings.ShowUniquePageCount))
            {
                UpdateCardColumnVisibilities();
            }
        };
        UpdateCardColumnVisibilities();
        _applyingInitialTheme = false;
        Loaded += MainPage_Loaded;
    }

    private void UpdateCardColumnVisibilities()
    {
        if (CardColDuplicateFiles != null)
            CardColDuplicateFiles.Width = _viewModel.Settings.ShowDuplicateCount ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (CardColDuplicatePages != null)
            CardColDuplicatePages.Width = _viewModel.Settings.ShowDuplicatePages ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        if (CardColUniquePages != null)
            CardColUniquePages.Width = _viewModel.Settings.ShowUniquePageCount ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    // Interactive Drag-to-Resize Splitter for Folder Pane
    private bool _isDraggingSplitter;
    private double _dragStartPointerX;
    private double _dragStartColumnWidth;

    private void FolderSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsLeftButtonPressed)
        {
            _isDraggingSplitter = true;
            _dragStartPointerX = pt.Position.X;
            _dragStartColumnWidth = FolderColumn.ActualWidth;
            ((UIElement)sender).CapturePointer(e.Pointer);
            e.Handled = true;
        }
    }

    private void FolderSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingSplitter)
        {
            var currentX = e.GetCurrentPoint(this).Position.X;
            var delta = currentX - _dragStartPointerX;
            var newWidth = Math.Clamp(_dragStartColumnWidth + delta, FolderColumn.MinWidth, FolderColumn.MaxWidth);
            FolderColumn.Width = new GridLength(newWidth);
            e.Handled = true;
        }
    }

    private void FolderSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingSplitter)
        {
            _isDraggingSplitter = false;
            ((UIElement)sender).ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }
    }

    private void FolderSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitter = false;
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_applyingInitialTheme)
        {
            return;
        }

        if (sender is RadioButton { Tag: string tag } &&
            Enum.TryParse<AppTheme>(tag, out var theme))
        {
            App.ThemeManager.SetTheme(theme);
            if (App.MainAppWindow?.Content is FrameworkElement root)
            {
                App.ThemeManager.ApplyTo(root);
            }
        }
    }

    private async void IsolateDuplicatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanIsolate || _viewModel.IsolatableFileCount <= 0)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Isolate duplicates",
            Content = $"Move {_viewModel.IsolatableFileCount:N0} duplicate file(s) from {_viewModel.DuplicateGroupCount:N0} " +
                      $"group(s) into \"{_viewModel.CurrentIsolationRoot}\\duplicates\", keeping one original per group? " +
                      "You can revert this afterwards.",
            PrimaryButtonText = "Isolate",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.IsolateDuplicatesCommand.ExecuteAsync(null);
        }
    }

    private async void RevertIsolationButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanRevert)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Revert isolation",
            Content = "Move every isolated duplicate file out of the \"duplicates\" folder back to its original location?",
            PrimaryButtonText = "Revert",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.RevertIsolationCommand.ExecuteAsync(null);
        }
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        // For unpackaged (non-MSIX) WinUI apps the picker needs a window handle.
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.BrowseSelected(folder.Path);
        }
    }

    private void PathTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            if (_viewModel.ScanCommand.CanExecute(null))
            {
                _viewModel.ScanCommand.Execute(null);
            }
        }
    }

    private void FolderTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderNodeViewModel vm)
        {
            _viewModel.SelectedFolder = vm;
        }
    }

    // Only one Folder Number popup open at a time; clicking the same cell again closes it.
    private Flyout? _openFolderFlyout;
    private object? _openFolderButton;

    private void FolderNumberButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not BoxCountRow row)
        {
            return;
        }

        if (_openFolderFlyout is not null)
        {
            var sameButton = ReferenceEquals(_openFolderButton, sender);
            _openFolderFlyout.Hide();
            _openFolderFlyout = null;
            _openFolderButton = null;
            if (sameButton)
            {
                return; // toggle closed
            }
        }

        var panel = new StackPanel { Spacing = 3, MinWidth = 200 };
        panel.Children.Add(new TextBlock
        {
            Text = row.IsNoBox ? "Folders (no box)" : "Folder Numbers",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        });

        foreach (var folder in row.Folders)
        {
            panel.Children.Add(new TextBlock { Text = folder.DisplayText, TextWrapping = TextWrapping.NoWrap });
        }

        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.Bottom,
            Content = new ScrollViewer { MaxHeight = 320, Content = panel },
        };
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openFolderFlyout, flyout))
            {
                _openFolderFlyout = null;
                _openFolderButton = null;
            }
        };

        _openFolderFlyout = flyout;
        _openFolderButton = sender;
        flyout.ShowAt(element);
    }

    private void CopyPathsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is PdfFileRecord record)
        {
            _viewModel.CopyGroupPaths(record);
        }
    }

    private async void BoxBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.Boxes.BrowseSelected(folder.Path);
        }
    }

    private void BoxPathTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && _viewModel.Boxes.ScanBoxesCommand.CanExecute(null))
        {
            _viewModel.Boxes.ScanBoxesCommand.Execute(null);
        }
    }

    private async void ExportMonthlyCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.Monthly.HasRows)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"MonthlyScanSummary-{DateTime.Now:yyyyMMdd-HHmm}",
        };
        picker.FileTypeChoices.Add("CSV file", new List<string> { ".csv" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        try
        {
            _viewModel.Monthly.ExportCsv(file.Path);
            _viewModel.Summary.ProgressText = $"Monthly summary exported to {file.Path}.";
        }
        catch (Exception ex)
        {
            _viewModel.ReportError($"Could not export the monthly summary: {ex.Message}");
        }
    }

    private async void BoxExportButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker();
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.FileTypeChoices.Add("Excel Workbook", new List<string> { ".xlsx" });
        picker.SuggestedFileName = $"BoxCounts-{DateTime.Now:yyyyMMdd-HHmm}";

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file != null)
        {
            await _viewModel.Boxes.ExportToAsync(file.Path);
        }
    }

    private async void CleanBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.CleanNames.BrowseSelected(folder.Path);
        }
    }

    private void CleanPathTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter
            && _viewModel.CleanNames.ScanCommand.CanExecute(null))
        {
            _viewModel.CleanNames.ScanCommand.Execute(null);
        }
    }

    private async void CleanRenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CleanNames.CanRename)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Rename PDF files",
            Content = $"Apply the Clean Names rules to {_viewModel.CleanNames.ReadyCount:N0} PDF file(s) in " +
                      $"\"{_viewModel.CleanNames.FolderPath}\"?" +
                      Environment.NewLine + Environment.NewLine +
                      "Only filenames change; PDF contents are not modified. You can undo this afterwards.",
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.CleanNames.RenameCommand.ExecuteAsync(null);
        }
    }

    private async void CleanUndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CleanNames.CanUndo)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Undo last rename",
            Content = "Restore the files changed by the last Clean Names run for this folder?" +
                      Environment.NewLine + Environment.NewLine +
                      "Files whose original name is occupied will be left in place and reported.",
            PrimaryButtonText = "Undo",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.CleanNames.UndoCommand.ExecuteAsync(null);
        }
    }

    private void CleanOpenReportButton_Click(object sender, RoutedEventArgs e)
    {
        var folder = _viewModel.CleanNames.ReportFolderPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true,
        });
    }

    private async void FlattenBrowseSourceButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.Flatten.SourceFolder = folder.Path;
        }
    }

    private async void FlattenBrowseDestinationButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.Flatten.DestinationFolder = folder.Path;
        }
    }

    private async void FlattenStartButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.Flatten.CanStart)
        {
            return;
        }

        var destination = _viewModel.Flatten.DestinationFolder;
        var dialog = new ContentDialog
        {
            Title = "Flatten PDFs for ECMS",
            Content = $"Create a new copy at:{Environment.NewLine}{destination}" +
                      Environment.NewLine + Environment.NewLine +
                      "PDFs with forms or signatures will be flattened into page images. " +
                      "The source folder is not changed. Visible signatures remain, but the " +
                      "original digital signature will no longer be cryptographically valid." +
                      Environment.NewLine + Environment.NewLine +
                      "Continue?",
            PrimaryButtonText = "Start",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.Flatten.StartCommand.ExecuteAsync(null);
        }
    }

    private async void RenumberBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.Renumber.BrowseSelected(folder.Path);
        }
    }

    private void RenumberPathTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter
            && _viewModel.Renumber.ScanCommand.CanExecute(null))
        {
            _viewModel.Renumber.ScanCommand.Execute(null);
        }
    }

    private async void RenumberButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.Renumber.CanRename)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Renumber PDF files",
            Content = $"Apply unique document counts to {_viewModel.Renumber.ReadyCount:N0} PDF file(s) in " +
                      $"\"{_viewModel.Renumber.FolderPath}\"?" +
                      Environment.NewLine + Environment.NewLine +
                      "Existing unique counts are kept. Only colliding counts are renumbered. " +
                      "Exact duplicates are skipped and left in place. You can undo this afterwards.",
            PrimaryButtonText = "Renumber",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.Renumber.RenameCommand.ExecuteAsync(null);
        }
    }

    private async void RenumberUndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.Renumber.CanUndo)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Undo last renumber",
            Content = "Restore the files changed by the last Renumber run for this folder?" +
                      Environment.NewLine + Environment.NewLine +
                      "Files whose original name is occupied will be left in place and reported.",
            PrimaryButtonText = "Undo",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.Renumber.UndoCommand.ExecuteAsync(null);
        }
    }

    private void RenumberOpenReportButton_Click(object sender, RoutedEventArgs e)
    {
        var folder = _viewModel.Renumber.ReportFolderPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true,
        });
    }

    private async void FinalMappingBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.SuggestedStartLocation = PickerLocationId.Downloads;
        picker.FileTypeFilter.Add(".xlsx");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            _viewModel.FinalFolder.BrowseMapping(file.Path);
        }
    }

    private async void FinalDestinationBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.FinalFolder.BrowseDestination(folder.Path);
        }
    }

    private async void FinalStartButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.FinalFolder.CanStart)
        {
            return;
        }

        var copyMode = _viewModel.FinalFolder.CopyFiles;
        var dialog = new ContentDialog
        {
            Title = copyMode ? "Copy to FINAL FOLDER" : "Move to FINAL FOLDER",
            Content =
                $"{(copyMode ? "Copy" : "Move")} {_viewModel.FinalFolder.TransferCount:N0} PDF file(s) " +
                $"({_viewModel.FinalFolder.TransferSizeText}) into:" +
                Environment.NewLine + _viewModel.FinalFolder.FinalRoot +
                Environment.NewLine + Environment.NewLine +
                "Duplicates and existing target files will not be overwritten. " +
                (_viewModel.FinalFolder.CopyOneDuplicate
                    ? "One copy of each duplicate name will be transferred; the rest stay in source."
                    : "All duplicate target names will be skipped.") +
                Environment.NewLine + Environment.NewLine +
                (copyMode ? "Source files remain untouched." : "Source files will be removed after verified transfer."),
            PrimaryButtonText = copyMode ? "Copy" : "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.FinalFolder.RunCommand.ExecuteAsync(null);
        }
    }

    private void FinalOpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var folder = _viewModel.FinalFolder.FinalRoot;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true,
        });
    }

    private void FinalOpenReportButton_Click(object sender, RoutedEventArgs e)
    {
        var folder = _viewModel.FinalFolder.ReportFolderPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = folder,
            UseShellExecute = true,
        });
    }

    private async void FinalUndoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.FinalFolder.CanUndo)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Undo last move",
            Content = "Move the files from the last Final Folder run back to their original source folders?" +
                      Environment.NewLine + Environment.NewLine +
                      "Files whose original path is occupied will be left in place and reported.",
            PrimaryButtonText = "Undo",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.FinalFolder.UndoCommand.ExecuteAsync(null);
        }
    }

    private async void UnzipBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.Unzip.BrowseSelected(folder.Path);
        }
    }

    private async void UnzipPathTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            await StartBatchUnzipAsync();
        }
    }

    private async void UnzipStartButton_Click(object sender, RoutedEventArgs e)
    {
        await StartBatchUnzipAsync();
    }

    private async Task StartBatchUnzipAsync()
    {
        if (_viewModel.Unzip.IsScanning)
        {
            return;
        }

        var path = _viewModel.Unzip.UnzipPath?.Trim();
        if (!string.IsNullOrEmpty(path))
        {
            var dialog = new ContentDialog
            {
                Title = "Batch unzip",
                Content = $"Scan \"{path}\" for .zip files, extract each into a new folder beside it, " +
                          "and delete the original .zip after a successful extract?" +
                          Environment.NewLine + Environment.NewLine +
                          "This cannot be undone.",
                PrimaryButtonText = "Extract",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        await _viewModel.Unzip.RunUnzipCommand.ExecuteAsync(null);
    }

    private async void NoPdfBrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _viewModel.NoPdf.BrowseSelected(folder.Path);
        }
    }

    private void NoPdfPathTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter
            && _viewModel.NoPdf.ScanCommand.CanExecute(null))
        {
            _viewModel.NoPdf.ScanCommand.Execute(null);
        }
    }

    private async void NoPdfDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        var vm = _viewModel.NoPdf;
        if (!vm.CanDelete || vm.FolderCount <= 0)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete folders without PDFs",
            Content =
                $"Permanently delete {vm.FolderCount:N0} folder(s)?" +
                Environment.NewLine + Environment.NewLine +
                $"This also removes {vm.SubfolderCount:N0} subfolder(s) and " +
                $"{vm.FileCount:N0} non-PDF file(s) ({vm.TotalSizeText}) inside them." +
                Environment.NewLine + Environment.NewLine +
                "No PDF files are inside these folders now. This action cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await vm.DeleteCommand.ExecuteAsync(null);
        }
    }

    private void NoPdfList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is ListView { SelectedItem: NoPdfFolderRow row }
            && Directory.Exists(row.FullPath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = row.FullPath,
                UseShellExecute = true,
            });
        }
    }

    private async void EcmsSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new EcmsSettingsDialog
        {
            XamlRoot = XamlRoot,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await _viewModel.EcmsDrive.ReloadSettingsAndConnectAsync();
        }
    }

    private async void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainPage_Loaded;

        // Wait for the access check so the startup update prompt cannot appear
        // over the control-plane screen. If verification is still pending after
        // the timeout, skip the automatic prompt; the user can check manually.
        var firstCheck = App.AccessControl.WaitForFirstCheckAsync();
        var timeout = Task.Delay(TimeSpan.FromSeconds(15));
        if (await Task.WhenAny(firstCheck, timeout) != firstCheck)
        {
            return;
        }

        if (App.AccessControl.Status != AccessStatus.Unlocked)
        {
            return;
        }

        await _updateService.CheckOnStartupAsync(XamlRoot, IsAppBusy);
    }

    /// <summary>
    /// Called by the window when a remote lock or verification failure arrives.
    /// Cancels the running scan and ECMS work immediately.
    /// </summary>
    public void SuspendForLock()
    {
        _viewModel.SuspendForLock();
        _viewModel.EcmsDrive.SuspendForLock();
    }

    private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        await _updateService.CheckManuallyAsync(XamlRoot, IsAppBusy);
    }

    private bool IsAppBusy() => _viewModel.Summary.IsScanning || _viewModel.EcmsDrive.IsBusy;
}
