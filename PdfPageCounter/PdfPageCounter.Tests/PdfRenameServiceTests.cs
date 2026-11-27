using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class PdfRenameServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _dataRoot;

    public PdfRenameServiceTests()
    {
        var id = Guid.NewGuid().ToString("N");
        _root = Path.Combine(Path.GetTempPath(), "pcount-service-" + id);
        _dataRoot = Path.Combine(Path.GetTempPath(), "pcount-data-" + id);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
            if (Directory.Exists(_dataRoot))
            {
                Directory.Delete(_dataRoot, recursive: true);
            }
        }
        catch
        {
            // Best effort test cleanup.
        }
    }

    [Fact]
    public void Apply_RenamesFiles_WritesManifestAndReport_AndUndoRestores()
    {
        File.WriteAllText(Path.Combine(_root, "A&B.pdf"), "one");
        File.WriteAllText(Path.Combine(_root, "Señor.pdf"), "two");
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "notes");

        var service = new PdfRenameService(_dataRoot);
        var plan = new PdfRenamePlanner().BuildPlan(_root);
        var result = service.Apply(plan);

        Assert.Equal(2, result.RenamedCount);
        Assert.False(result.IsCancelled);
        Assert.True(File.Exists(Path.Combine(_root, "A and B.pdf")));
        Assert.True(File.Exists(Path.Combine(_root, "Senor.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "A&B.pdf")));
        Assert.NotNull(result.ManifestPath);
        Assert.True(File.Exists(result.ManifestPath));
        Assert.NotNull(result.ReportPath);
        Assert.True(File.Exists(result.ReportPath));

        var report = File.ReadAllText(result.ReportPath!);
        Assert.Contains("A&B.pdf", report);
        Assert.Contains("A and B.pdf", report);
        Assert.Contains("notes.txt", report);
        Assert.Contains("Skipped (not PDF)", report);

        Assert.True(service.HasUndo(_root));
        var undo = service.UndoLast(_root);

        Assert.Equal(2, undo.RestoredCount);
        Assert.Equal(0, undo.FailedCount);
        Assert.True(File.Exists(Path.Combine(_root, "A&B.pdf")));
        Assert.True(File.Exists(Path.Combine(_root, "Señor.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "A and B.pdf")));
        Assert.False(service.HasUndo(_root));
    }

    [Fact]
    public void Apply_KeepsBothFiles_WhenCleanNamesCollide()
    {
        File.WriteAllText(Path.Combine(_root, "A&B.pdf"), "one");
        File.WriteAllText(Path.Combine(_root, "A and B.pdf"), "two");

        var service = new PdfRenameService(_dataRoot);
        var plan = new PdfRenamePlanner().BuildPlan(_root);
        var result = service.Apply(plan);

        Assert.Equal(1, result.RenamedCount);
        Assert.True(File.Exists(Path.Combine(_root, "A and B.pdf")));
        Assert.True(File.Exists(Path.Combine(_root, "A and B_1.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "A&B.pdf")));

        var undo = service.UndoLast(_root);
        Assert.Equal(1, undo.RestoredCount);
        Assert.True(File.Exists(Path.Combine(_root, "A&B.pdf")));
        Assert.True(File.Exists(Path.Combine(_root, "A and B.pdf")));
        Assert.False(File.Exists(Path.Combine(_root, "A and B_1.pdf")));
    }

    [Fact]
    public void Apply_DoesNotRenameIdenticalDuplicate()
    {
        File.WriteAllText(Path.Combine(_root, "Copy&B.pdf"), "same");
        File.WriteAllText(Path.Combine(_root, "Copy and B.pdf"), "same");

        var service = new PdfRenameService(_dataRoot);
        var plan = new PdfRenamePlanner().BuildPlan(_root);
        var result = service.Apply(plan);

        Assert.Equal(0, result.RenamedCount);
        Assert.Null(result.ManifestPath);
        Assert.True(File.Exists(Path.Combine(_root, "Copy&B.pdf")));
        Assert.True(File.Exists(Path.Combine(_root, "Copy and B.pdf")));
        Assert.False(service.HasUndo(_root));
    }

    [Fact]
    public void Apply_AndUndo_HandleCaseOnlyRename()
    {
        File.WriteAllText(Path.Combine(_root, "SEÑOR.pdf"), "content");

        var service = new PdfRenameService(_dataRoot);
        var plan = new PdfRenamePlanner().BuildPlan(_root);
        var result = service.Apply(plan);

        Assert.Equal(1, result.RenamedCount);
        Assert.Contains("SENOR.pdf", ExactPdfNames(_root));
        Assert.DoesNotContain("SEÑOR.pdf", ExactPdfNames(_root));

        var undo = service.UndoLast(_root);

        Assert.Equal(1, undo.RestoredCount);
        Assert.Contains("SEÑOR.pdf", ExactPdfNames(_root));
        Assert.DoesNotContain("SENOR.pdf", ExactPdfNames(_root));
    }

    [Fact]
    public void Undo_DoesNotOverwriteOccupiedOriginalPath()
    {
        File.WriteAllText(Path.Combine(_root, "A&B.pdf"), "one");

        var service = new PdfRenameService(_dataRoot);
        var plan = new PdfRenamePlanner().BuildPlan(_root);
        service.Apply(plan);

        File.WriteAllText(Path.Combine(_root, "A&B.pdf"), "blocker");
        var undo = service.UndoLast(_root);

        Assert.Equal(0, undo.RestoredCount);
        Assert.Equal(1, undo.FailedCount);
        Assert.Equal("blocker", File.ReadAllText(Path.Combine(_root, "A&B.pdf")));
        Assert.True(File.Exists(Path.Combine(_root, "A and B.pdf")));
        Assert.True(service.HasUndo(_root));
    }

    private static string[] ExactPdfNames(string root) =>
        Directory.GetFiles(root, "*.pdf")
            .Select(path => Path.GetFileName(path))
            .ToArray();
}
