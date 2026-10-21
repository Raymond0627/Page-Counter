using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Derives a <see cref="BoxScanResult"/> from an already-built folder tree,
/// replicating <see cref="BoxCounter"/>'s attribution rules without touching
/// the filesystem. Used to populate the Box Count tab from a completed
/// Scan-tab result.
/// </summary>
public static class BoxResultBuilder
{
    public static BoxScanResult Build(FolderNode root)
    {
        var normalizedRoot = root.FullPath.TrimEnd('\\');
        var result = new BoxScanResult { RootPath = normalizedRoot };

        var boxTotals = new Dictionary<int, (long Files, long Pages)>();
        var boxFolderStats = new Dictionary<int, Dictionary<string, (long Files, long Pages)>>();
        var boxExcel = new Dictionary<int, long>();
        var unboxedFolders = new Dictionary<string, (long Files, long Pages)>(StringComparer.OrdinalIgnoreCase);

        long unboxedFiles = 0;
        long unboxedPages = 0;
        long totalFiles = 0;
        long totalPages = 0;
        long totalExcel = 0;

        Walk(root, BoxCounter.TryParseBoxNumber(root.Name), null);

        var boxNumbers = new SortedSet<int>(boxTotals.Keys);
        foreach (var boxNumber in boxExcel.Keys)
        {
            boxNumbers.Add(boxNumber);
        }

        foreach (var boxNumber in boxNumbers)
        {
            boxTotals.TryGetValue(boxNumber, out var totals);
            var box = new BoxCount
            {
                BoxNumber = boxNumber,
                Label = BoxCounter.FormatLabel(boxNumber),
                FileCount = totals.Files,
                PageCount = totals.Pages,
                ExcelFileCount = boxExcel.TryGetValue(boxNumber, out var excel) ? excel : 0,
            };

            if (boxFolderStats.TryGetValue(boxNumber, out var stats))
            {
                foreach (var entry in stats.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
                {
                    box.Folders.Add(new FolderEntry
                    {
                        Text = entry.Key,
                        FileCount = entry.Value.Files,
                        PageCount = entry.Value.Pages,
                    });
                }
            }

            result.Boxes.Add(box);
        }

        foreach (var kvp in unboxedFolders.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            result.UnboxedFolders.Add(new FolderEntry
            {
                Text = kvp.Key,
                FileCount = kvp.Value.Files,
                PageCount = kvp.Value.Pages,
            });
        }

        result.UnboxedFileCount = unboxedFiles;
        result.UnboxedPageCount = unboxedPages;
        result.TotalFiles = totalFiles;
        result.TotalPages = totalPages;
        result.ExcelFileCount = totalExcel;
        return result;

        // Local functions ---------------------------------------------------

        // Mirrors BoxCounter's directory walk: the nearest box-numbered ancestor
        // wins, and a dotted folder number becomes the owning "folder" of its
        // subtree until the walk enters a different box.
        void Walk(FolderNode node, int? box, string? folder)
        {
            foreach (var child in node.Children)
            {
                var childBox = BoxCounter.TryParseBoxNumber(child.Name) ?? box;
                var childFolder = childBox == box ? folder : null;

                if (box.HasValue && BoxCounter.IsFolderNumber(child.Name))
                {
                    RegisterFolder(box.Value, child.Name);
                    childFolder = child.Name;
                }

                Walk(child, childBox, childFolder);
            }

            if (node.OwnExcelFileCount > 0)
            {
                totalExcel += node.OwnExcelFileCount;
                if (box.HasValue)
                {
                    boxExcel[box.Value] = boxExcel.GetValueOrDefault(box.Value) + node.OwnExcelFileCount;
                }
            }

            foreach (var file in node.Files)
            {
                var pages = file.IsError ? 0L : Math.Max(0, file.PageCount);
                CountPdf(node, box, folder, pages);
            }
        }

        void RegisterFolder(int boxNumber, string name)
        {
            if (!boxFolderStats.TryGetValue(boxNumber, out var stats))
            {
                stats = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
                boxFolderStats[boxNumber] = stats;
            }

            stats.TryAdd(name, (0, 0));
        }

        void CountPdf(FolderNode node, int? box, string? folder, long pageCount)
        {
            if (box.HasValue)
            {
                var totals = boxTotals.GetValueOrDefault(box.Value);
                boxTotals[box.Value] = (totals.Files + 1, totals.Pages + pageCount);

                if (folder is not null)
                {
                    var stats = boxFolderStats[box.Value];
                    var entry = stats.GetValueOrDefault(folder);
                    stats[folder] = (entry.Files + 1, entry.Pages + pageCount);
                }
            }
            else
            {
                unboxedFiles++;
                unboxedPages += pageCount;

                string key;
                if (ReferenceEquals(node, root))
                {
                    key = "(root)";
                }
                else if (BoxCounter.IsFolderNumber(node.Name))
                {
                    key = node.Name;
                }
                else
                {
                    key = Path.GetRelativePath(normalizedRoot, node.FullPath);
                    if (string.IsNullOrEmpty(key) || key == ".")
                    {
                        key = "(root)";
                    }
                }

                var entry = unboxedFolders.GetValueOrDefault(key);
                unboxedFolders[key] = (entry.Files + 1, entry.Pages + pageCount);
            }

            totalFiles++;
            totalPages += pageCount;
        }
    }
}
