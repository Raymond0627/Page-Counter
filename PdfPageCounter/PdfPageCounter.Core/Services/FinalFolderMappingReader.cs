using ClosedXML.Excel;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Reads the generated IC Manila mapping workbook. The Final Folder tab uses
/// Folder_Map for source → target rows and Final_Structure for the complete tree.
/// </summary>
public sealed class FinalFolderMappingReader
{
    public FinalFolderMappingDocument Read(string mappingPath)
    {
        if (!File.Exists(mappingPath))
        {
            throw new FileNotFoundException("Mapping workbook not found.", mappingPath);
        }

        // Excel keeps an exclusive lock on the workbook while it is open.
        // Read a temporary copy so the tab works without closing Excel.
        var tempCopy = Path.Combine(
            Path.GetTempPath(),
            "LumeedPcount-mapping-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            File.Copy(mappingPath, tempCopy, overwrite: true);
        }
        catch (Exception ex)
        {
            throw new IOException(
                "Cannot read the mapping workbook. Close it in Excel and try again.",
                ex);
        }

        try
        {
            return ReadWorkbook(tempCopy, mappingPath);
        }
        finally
        {
            try
            {
                if (File.Exists(tempCopy))
                {
                    File.Delete(tempCopy);
                }
            }
            catch
            {
                // Best effort temp cleanup.
            }
        }
    }

    private static FinalFolderMappingDocument ReadWorkbook(string workbookPath, string originalPath)
    {
        using var workbook = new XLWorkbook(workbookPath);
        var warnings = new List<string>();

        var mapSheet = workbook.Worksheets.FirstOrDefault(
            sheet => sheet.Name.Equals("Folder_Map", StringComparison.OrdinalIgnoreCase));
        if (mapSheet is null)
        {
            throw new InvalidDataException("The mapping workbook has no Folder_Map sheet.");
        }

        var headers = ReadHeaders(mapSheet);
        var sourceColumn = FindColumn(headers, "Source Folder (Full Path)", "Source Folder", "Source Folder Path");
        var targetColumn = FindColumn(headers, "Target Final Folder", "Target Folder", "Target");
        var reviewColumn = FindColumn(headers, "Review");
        var countColumn = FindColumn(headers, "Direct PDF Count", "PDF Count");

        if (sourceColumn is null || targetColumn is null)
        {
            throw new InvalidDataException(
                "Folder_Map must contain 'Source Folder (Full Path)' and 'Target Final Folder' columns.");
        }

        var rows = new List<FinalFolderMappingRow>();
        var lastRow = mapSheet.LastRowUsed()?.RowNumber() ?? 1;
        for (var rowNumber = 2; rowNumber <= lastRow; rowNumber++)
        {
            var source = ReadCell(mapSheet, rowNumber, sourceColumn.Value);
            if (string.IsNullOrWhiteSpace(source))
            {
                continue;
            }

            var target = ReadCell(mapSheet, rowNumber, targetColumn.Value);
            if (string.IsNullOrWhiteSpace(target))
            {
                warnings.Add($"Row {rowNumber}: empty Target Final Folder; row skipped.");
                continue;
            }

            var review = reviewColumn is null ? string.Empty : ReadCell(mapSheet, rowNumber, reviewColumn.Value);
            int? directCount = null;
            if (countColumn is not null)
            {
                var countText = ReadCell(mapSheet, rowNumber, countColumn.Value)
                    .Replace(",", string.Empty, StringComparison.Ordinal)
                    .Trim();
                if (int.TryParse(countText, out var parsedCount))
                {
                    directCount = parsedCount;
                }
            }

            rows.Add(new FinalFolderMappingRow
            {
                SourceFolder = source.Trim(),
                TargetFolder = NormalizeLogicalPath(target),
                Review = review.Trim(),
                DirectPdfCount = directCount,
            });
        }

        var structurePaths = new List<string>();
        var structureSheet = workbook.Worksheets.FirstOrDefault(
            sheet => sheet.Name.Equals("Final_Structure", StringComparison.OrdinalIgnoreCase));
        if (structureSheet is null)
        {
            warnings.Add("No Final_Structure sheet; only target folders used by mapping rows will be created.");
        }
        else
        {
            var structureHeaders = ReadHeaders(structureSheet);
            var pathColumn = FindColumn(structureHeaders, "Final Folder Path", "Target Final Folder", "Path");
            if (pathColumn is null)
            {
                warnings.Add("Final_Structure has no 'Final Folder Path' column.");
            }
            else
            {
                var lastStructureRow = structureSheet.LastRowUsed()?.RowNumber() ?? 1;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var rowNumber = 2; rowNumber <= lastStructureRow; rowNumber++)
                {
                    var path = ReadCell(structureSheet, rowNumber, pathColumn.Value);
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    var normalized = NormalizeLogicalPath(path);
                    if (seen.Add(normalized))
                    {
                        structurePaths.Add(normalized);
                    }
                }
            }
        }

        return new FinalFolderMappingDocument
        {
            MappingPath = Path.GetFullPath(originalPath),
            Rows = rows,
            FinalStructurePaths = structurePaths,
            Warnings = warnings,
        };
    }

    private static Dictionary<string, int> ReadHeaders(IXLWorksheet sheet)
    {
        var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var headerRow = sheet.Row(1);
        foreach (var cell in headerRow.CellsUsed())
        {
            var name = cell.GetString().Trim();
            if (name.Length > 0 && !headers.ContainsKey(name))
            {
                headers[name] = cell.Address.ColumnNumber;
            }
        }

        return headers;
    }

    private static int? FindColumn(IReadOnlyDictionary<string, int> headers, params string[] names)
    {
        foreach (var name in names)
        {
            if (headers.TryGetValue(name, out var column))
            {
                return column;
            }
        }

        return null;
    }

    private static string ReadCell(IXLWorksheet sheet, int row, int column) =>
        sheet.Cell(row, column).GetString().Trim();

    private static string NormalizeLogicalPath(string path) =>
        path.Replace('\\', '/').Trim().Trim('/');
}
