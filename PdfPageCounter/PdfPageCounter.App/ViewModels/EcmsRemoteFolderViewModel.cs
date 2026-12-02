using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PdfPageCounter_App.ViewModels;

/// <summary>
/// One cabinet/folder in the remote ECMS tree. Children are loaded lazily when
/// the user expands the node.
/// </summary>
public sealed partial class EcmsRemoteFolderViewModel : ObservableObject
{
    public EcmsRemoteFolderViewModel(string name, string path, bool isPlaceholder = false)
    {
        Name = name;
        Path = path;
        IsPlaceholder = isPlaceholder;
    }

    public string Name { get; }

    public string Path { get; }

    public bool IsPlaceholder { get; }

    public ObservableCollection<EcmsRemoteFolderViewModel> Children { get; } = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isLoaded;

    [ObservableProperty]
    private string _error = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    public string Tooltip => IsPlaceholder ? string.Empty : Path;

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    partial void OnErrorChanged(string value) => OnPropertyChanged(nameof(HasError));

    public static EcmsRemoteFolderViewModel Placeholder() =>
        new("Loading…", string.Empty, isPlaceholder: true);
}
