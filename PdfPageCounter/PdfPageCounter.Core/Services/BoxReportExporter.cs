using ClosedXML.Excel;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Writes a <see cref="BoxScanResult"/> to a styled .xlsx workbook (title, themed
/// table with banded rows, autofilter, frozen header, column totals).
/// </summary>
public sealed class BoxReportExporter
{
    private const string NoBoxLabel = "No box";

    public void Export(BoxScanResult result, string filePath)
    {
        ArgumentNullException.ThrowIfNull(result);

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Box Counts");

        // Title.
        var title = sheet.Cell(1, 1);
        title.Value = "PDF Box Count Report";
        title.Style.Font.Bold = true;
        title.Style.Font.FontSize = 16;
        title.Style.Font.FontColor = XLColor.FromHtml("#1F3864"); // dark blue

        var subtitle = sheet.Cell(2, 1);
        subtitle.Value = $"Folder: {result.RootPath}    Generated: {DateTime.Now:yyyy-MM-dd HH:mm}";
        subtitle.Style.Font.FontColor = XLColor.FromHtml("#595959");
        subtitle.Style.Font.FontSize = 10;

        // Header.
        const int headerRow = 4;
        const int columnCount = 5;
        sheet.Cell(headerRow, 1).Value = "Box Number";
        sheet.Cell(headerRow, 2).Value = "Folder Numbers";
        sheet.Cell(headerRow, 3).Value = "Total PDF Files";
        sheet.Cell(headerRow, 4).Value = "Total Pages";
        sheet.Cell(headerRow, 5).Value = "Excel Files";

        // Rows: boxes (sorted) then "No box".
        int row = headerRow + 1;
        foreach (var box in result.Boxes)
        {
            sheet.Cell(row, 1).Value = box.Label;
            sheet.Cell(row, 2).Value = string.Join(Environment.NewLine, box.Folders.Select(f => f.DisplayText));
            sheet.Cell(row, 3).Value = box.FileCount;
            sheet.Cell(row, 4).Value = box.PageCount;
            sheet.Cell(row, 5).Value = box.ExcelFileCount;
            row++;
        }
        sheet.Cell(row, 1).Value = NoBoxLabel;
        sheet.Cell(row, 2).Value = string.Join(Environment.NewLine, result.UnboxedFolders.Select(f => f.DisplayText));
        sheet.Cell(row, 3).Value = result.UnboxedFileCount;
        sheet.Cell(row, 4).Value = result.UnboxedPageCount;
        sheet.Cell(row, 5).Value = 0;
        int lastDataRow = row;

        // Themed table: banded rows, filter buttons, styled header.
        var table = sheet.Range(headerRow, 1, lastDataRow, columnCount).CreateTable("BoxCounts");
        table.Theme = XLTableTheme.TableStyleMedium2;
        table.ShowAutoFilter = true;

        // Tally row (outside the table) with grand totals.
        int totalRow = lastDataRow + 2;
        sheet.Cell(totalRow, 1).Value = "TOTAL";
        sheet.Cell(totalRow, 3).FormulaA1 = $"SUM(C{headerRow + 1}:C{lastDataRow})";
        sheet.Cell(totalRow, 4).FormulaA1 = $"SUM(D{headerRow + 1}:D{lastDataRow})";
        sheet.Cell(totalRow, 5).FormulaA1 = $"SUM(E{headerRow + 1}:E{lastDataRow})";
        var totalRange = sheet.Range(totalRow, 1, totalRow, columnCount);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
        totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;

        // Number format + widths + frozen header.
        var numberRange = sheet.Range(headerRow + 1, 3, totalRow, columnCount);
        numberRange.Style.NumberFormat.Format = "#,##0";
        numberRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Column(1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        sheet.Column(1).Width = 16;
        sheet.Column(2).Width = 46;
        sheet.Column(2).Style.Alignment.WrapText = true;
        sheet.Column(3).Width = 16;
        sheet.Column(4).Width = 14;
        sheet.Column(5).Width = 14;
        sheet.SheetView.FreezeRows(headerRow);

        workbook.SaveAs(filePath);
    }
}