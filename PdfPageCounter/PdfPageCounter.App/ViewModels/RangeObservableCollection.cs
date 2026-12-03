using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace PdfPageCounter_App.ViewModels;

/// <summary>
/// Observable collection with a bulk ReplaceAll operation that raises a single
/// Reset notification. Used for very large upload/document lists so WinUI is
/// not flooded with one CollectionChanged event per row.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
