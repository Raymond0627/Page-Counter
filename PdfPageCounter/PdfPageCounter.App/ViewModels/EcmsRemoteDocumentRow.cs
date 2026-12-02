using CommunityToolkit.Mvvm.ComponentModel;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter_App.ViewModels;

/// <summary>One document in the selected remote ECMS folder.</summary>
public sealed partial class EcmsRemoteDocumentRow : ObservableObject
{
    public EcmsRemoteDocumentRow(EcmsFolderEntry entry)
    {
        Entry = entry;
    }

    public EcmsFolderEntry Entry { get; }

    public long Id => Entry.Id;

    public string Name => Entry.Name;

    public string SizeText => string.IsNullOrWhiteSpace(Entry.Size) || Entry.Size == "-"
        ? string.Empty
        : Entry.Size;

    public string PageCountText => string.IsNullOrWhiteSpace(Entry.PageCount) || Entry.PageCount == "-"
        ? string.Empty
        : Entry.PageCount;

    public string CreatedText
    {
        get
        {
            var date = Entry.CreatedDate;
            var time = Entry.CreatedTime;
            if (string.IsNullOrWhiteSpace(date) || date == "-")
            {
                return string.Empty;
            }

            return string.IsNullOrWhiteSpace(time) ? date : $"{date} {time}";
        }
    }

    public string CreatedBy => Entry.CreatedName == "-" ? string.Empty : Entry.CreatedName;

    public string Category => Entry.Category == "-" ? string.Empty : Entry.Category;

    public string DataEntryStatus => Entry.DataEntryStatus == "-" ? string.Empty : Entry.DataEntryStatus;

    [ObservableProperty]
    private bool _isSelected;
}
