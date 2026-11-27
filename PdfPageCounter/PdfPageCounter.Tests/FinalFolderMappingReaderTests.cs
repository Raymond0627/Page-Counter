using ClosedXML.Excel;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class FinalFolderMappingReaderTests : IDisposable
{
    private readonly string _path;

    public FinalFolderMappingReaderTests()
    {
        _path = Path.Combine(Path.GetTempPath(), "pcount-mapping-" + Guid.NewGuid().ToString("N") + ".xlsx");
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    [Fact]
    public void Read_ReadsFolderMapAndFinalStructure()
    {
        using (var workbook = new XLWorkbook())
        {
            var map = workbook.AddWorksheet("Folder_Map");
            map.Cell(1, 1).Value = "Source Folder (Full Path)";
            map.Cell(1, 2).Value = "Target Final Folder";
            map.Cell(1, 3).Value = "Review";
            map.Cell(1, 4).Value = "Direct PDF Count";
            map.Cell(2, 1).Value = @"E:\IC FILES\BACKUP\Sample\HMO";
            map.Cell(2, 2).Value = "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO";
            map.Cell(2, 3).Value = "No";
            map.Cell(2, 4).Value = 3;

            var structure = workbook.AddWorksheet("Final_Structure");
            structure.Cell(1, 1).Value = "Final Folder Path";
            structure.Cell(2, 1).Value = "IC MANILA";
            structure.Cell(3, 1).Value = "IC MANILA/HUMAN RESOURCES/201 Files";
            workbook.SaveAs(_path);
        }

        var document = new FinalFolderMappingReader().Read(_path);

        var row = Assert.Single(document.Rows);
        Assert.Equal(@"E:\IC FILES\BACKUP\Sample\HMO", row.SourceFolder);
        Assert.Equal("IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO", row.TargetFolder);
        Assert.Equal("No", row.Review);
        Assert.Equal(3, row.DirectPdfCount);
        Assert.Contains("IC MANILA", document.FinalStructurePaths);
        Assert.Contains("IC MANILA/HUMAN RESOURCES/201 Files", document.FinalStructurePaths);
    }
}
