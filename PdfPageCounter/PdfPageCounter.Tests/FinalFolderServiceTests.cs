using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class FinalFolderServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _dataRoot;

    public FinalFolderServiceTests()
    {
        var id = Guid.NewGuid().ToString("N");
        _root = Path.Combine(Path.GetTempPath(), "pcount-final-service-" + id);
        _dataRoot = Path.Combine(Path.GetTempPath(), "pcount-final-data-" + id);
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "destination"));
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
            // Best effort.
        }
    }

    [Fact]
    public void Apply_Copy_CreatesFinalTreeAndReport_AndLeavesSource()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var sourceFile = Path.Combine(source, "same.pdf");
        File.WriteAllText(sourceFile, "pdf");

        var plan = Plan(source, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO", copyMode: true);
        var service = new FinalFolderService(_dataRoot);
        var result = service.Apply(plan);

        Assert.Equal(1, result.CopiedCount);
        Assert.True(File.Exists(sourceFile));

        var target = Path.Combine(
            plan.FinalRoot, "IC MANILA", "RECORDS", "OCOM", "DIVISION", "ACTUARIAL", "HMO", "same.pdf");
        Assert.True(File.Exists(target));
        Assert.True(Directory.Exists(Path.Combine(plan.FinalRoot, "IC MANILA", "RECORDS", "Batch 1")));
        Assert.NotNull(result.ReportPath);
        Assert.True(File.Exists(result.ReportPath));
        Assert.Contains("Copied", File.ReadAllText(result.ReportPath!));
        Assert.Null(result.ManifestPath);
    }

    [Fact]
    public void Apply_Move_CreatesManifest_AndUndoRestores()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var sourceFile = Path.Combine(source, "same.pdf");
        File.WriteAllText(sourceFile, "pdf");

        var plan = Plan(source, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO", copyMode: false);
        var service = new FinalFolderService(_dataRoot);
        var result = service.Apply(plan);

        Assert.Equal(1, result.MovedCount);
        Assert.False(File.Exists(sourceFile));
        Assert.True(File.Exists(Path.Combine(plan.FinalRoot, "IC MANILA", "RECORDS", "OCOM", "DIVISION", "ACTUARIAL", "HMO", "same.pdf")));
        Assert.NotNull(result.ManifestPath);
        Assert.True(service.HasUndo(plan.FinalRoot));

        var undo = service.UndoLast(plan.FinalRoot);

        Assert.Equal(1, undo.RestoredCount);
        Assert.True(File.Exists(sourceFile));
        Assert.False(service.HasUndo(plan.FinalRoot));
    }

    [Fact]
    public void Apply_SkipAllDuplicates_CopiesNothing()
    {
        var first = Directory.CreateDirectory(Path.Combine(_root, "source", "a")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_root, "source", "b")).FullName;
        File.WriteAllText(Path.Combine(first, "same.pdf"), "one");
        File.WriteAllText(Path.Combine(second, "same.pdf"), "two");

        var plan = Plan(
            new[] { first, second },
            "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO",
            copyMode: true,
            copyOneDuplicate: false);
        var service = new FinalFolderService(_dataRoot);
        var result = service.Apply(plan);

        Assert.Equal(0, result.CopiedCount);
        Assert.True(File.Exists(Path.Combine(first, "same.pdf")));
        Assert.True(File.Exists(Path.Combine(second, "same.pdf")));
        Assert.False(File.Exists(Path.Combine(
            plan.FinalRoot, "IC MANILA", "RECORDS", "OCOM", "DIVISION", "ACTUARIAL", "HMO", "same.pdf")));
    }

    [Fact]
    public void Apply_CopyOneDuplicate_CopiesFirstOnly()
    {
        var first = Directory.CreateDirectory(Path.Combine(_root, "source", "a")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_root, "source", "b")).FullName;
        File.WriteAllText(Path.Combine(first, "same.pdf"), "one");
        File.WriteAllText(Path.Combine(second, "same.pdf"), "two");

        var plan = Plan(
            new[] { first, second },
            "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO",
            copyMode: true,
            copyOneDuplicate: true);
        var service = new FinalFolderService(_dataRoot);
        var result = service.Apply(plan);

        Assert.Equal(1, result.CopiedCount);
        Assert.True(File.Exists(Path.Combine(first, "same.pdf")));
        Assert.True(File.Exists(Path.Combine(second, "same.pdf")));
        Assert.True(File.Exists(Path.Combine(
            plan.FinalRoot, "IC MANILA", "RECORDS", "OCOM", "DIVISION", "ACTUARIAL", "HMO", "same.pdf")));
    }

    [Fact]
    public void Apply_DoesNotOverwriteExistingTarget()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "same.pdf"), "source");

        var targetFolder = Path.Combine(
            _root, "destination", "FINAL FOLDER", "IC MANILA", "RECORDS", "OCOM", "DIVISION", "REPD", "NON-LIFE POLICY");
        Directory.CreateDirectory(targetFolder);
        File.WriteAllText(Path.Combine(targetFolder, "same.pdf"), "target");

        var plan = Plan(source, "IC MANILA/RECORDS/OCOM/DIVISION/REPD/NON-LIFE POLICY", copyMode: true);
        var service = new FinalFolderService(_dataRoot);
        var result = service.Apply(plan);

        Assert.Equal(0, result.CopiedCount);
        Assert.Equal("target", File.ReadAllText(Path.Combine(targetFolder, "same.pdf")));
        Assert.True(File.Exists(Path.Combine(source, "same.pdf")));
    }

    private FinalFolderPlan Plan(string source, string target, bool copyMode, bool copyOneDuplicate = false) =>
        Plan(new[] { source }, target, copyMode, copyOneDuplicate);

    private FinalFolderPlan Plan(
        IEnumerable<string> sources,
        string target,
        bool copyMode,
        bool copyOneDuplicate = false)
    {
        var document = new FinalFolderMappingDocument
        {
            MappingPath = "mapping.xlsx",
            Rows = sources.Select(source => new FinalFolderMappingRow
            {
                SourceFolder = source,
                TargetFolder = target,
                Review = "No",
            }).ToList(),
            FinalStructurePaths = new[]
            {
                "IC MANILA",
                "IC MANILA/RECORDS",
                "IC MANILA/RECORDS/Batch 1",
                "IC MANILA/RECORDS/OCOM",
                "IC MANILA/RECORDS/OCOM/DIVISION",
                "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL",
                "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO",
            },
        };

        return new FinalFolderPlanner().BuildPlan(
            document,
            Path.Combine(_root, "destination"),
            copyMode,
            copyOneDuplicate,
            includeReview: true,
            createAllFolders: true);
    }
}
