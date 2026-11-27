using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class FinalFolderPlannerTests : IDisposable
{
    private readonly string _root;

    public FinalFolderPlannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pcount-final-" + Guid.NewGuid().ToString("N"));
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
        }
        catch
        {
            // Best effort.
        }
    }

    [Fact]
    public void BuildPlan_TransfersUniquePdfToFinalRoot()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source", "HMO")).FullName;
        File.WriteAllText(Path.Combine(source, "0001_017_MALAYAN INS CO INC.pdf"), "pdf");

        var document = Mapping(
            new FinalFolderMappingRow
            {
                SourceFolder = source,
                TargetFolder = "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO",
                Review = "No",
                DirectPdfCount = 1,
            });

        var plan = new FinalFolderPlanner().BuildPlan(
            document,
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: false,
            includeReview: true,
            createAllFolders: true);

        Assert.Equal(1, plan.TransferCount);
        Assert.Equal(0, plan.SkipDuplicateCount);
        var file = Assert.Single(plan.Files);
        Assert.Equal(FinalFolderFileAction.Transfer, file.Action);
        Assert.StartsWith(
            Path.Combine(_root, "destination", "FINAL FOLDER", "IC MANILA"),
            file.TargetPath,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildPlan_SkipAllDuplicates_LeavesBothUntransferred()
    {
        var first = Directory.CreateDirectory(Path.Combine(_root, "source", "a")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_root, "source", "b")).FullName;
        File.WriteAllText(Path.Combine(first, "same.pdf"), "one");
        File.WriteAllText(Path.Combine(second, "same.pdf"), "two");

        var document = Mapping(
            Row(first, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO"),
            Row(second, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO"));

        var plan = new FinalFolderPlanner().BuildPlan(
            document,
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: false,
            includeReview: true,
            createAllFolders: true);

        Assert.Equal(0, plan.TransferCount);
        Assert.Equal(2, plan.SkipDuplicateCount);
    }

    [Fact]
    public void BuildPlan_CopyOneDuplicate_TransfersFirstOnly()
    {
        var first = Directory.CreateDirectory(Path.Combine(_root, "source", "a")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_root, "source", "b")).FullName;
        File.WriteAllText(Path.Combine(first, "same.pdf"), "one");
        File.WriteAllText(Path.Combine(second, "same.pdf"), "two");

        var document = Mapping(
            Row(first, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO"),
            Row(second, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO"));

        var plan = new FinalFolderPlanner().BuildPlan(
            document,
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: true,
            includeReview: true,
            createAllFolders: true);

        Assert.Equal(1, plan.TransferCount);
        Assert.Equal(1, plan.SkipDuplicateCount);
        Assert.Contains(plan.Files, file =>
            file.SourceFolder.Equals(first, StringComparison.OrdinalIgnoreCase)
            && file.Action == FinalFolderFileAction.Transfer);
        Assert.Contains(plan.Files, file =>
            file.SourceFolder.Equals(second, StringComparison.OrdinalIgnoreCase)
            && file.Action == FinalFolderFileAction.SkipDuplicate);
    }

    [Fact]
    public void BuildPlan_ExistingIdenticalTarget_IsAlreadyExists()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var content = "same";
        var sourceFile = Path.Combine(source, "same.pdf");
        File.WriteAllText(sourceFile, content);

        var finalRoot = Path.Combine(_root, "destination", "FINAL FOLDER");
        var targetFolder = Path.Combine(finalRoot, "IC MANILA", "RECORDS", "OCOM", "DIVISION", "ACTUARIAL", "HMO");
        Directory.CreateDirectory(targetFolder);
        File.WriteAllText(Path.Combine(targetFolder, "same.pdf"), content);

        var plan = new FinalFolderPlanner().BuildPlan(
            Mapping(Row(source, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO")),
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: false,
            includeReview: true,
            createAllFolders: true);

        Assert.Equal(0, plan.TransferCount);
        Assert.Equal(1, plan.AlreadyExistsCount);
    }

    [Fact]
    public void BuildPlan_ExistingDifferentTarget_IsNameCollision()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "same.pdf"), "source");

        var targetFolder = Path.Combine(
            _root, "destination", "FINAL FOLDER", "IC MANILA", "RECORDS", "OCOM", "DIVISION", "REPD", "NON-LIFE POLICY");
        Directory.CreateDirectory(targetFolder);
        File.WriteAllText(Path.Combine(targetFolder, "same.pdf"), "target");

        var plan = new FinalFolderPlanner().BuildPlan(
            Mapping(Row(source, "IC MANILA/RECORDS/OCOM/DIVISION/REPD/NON-LIFE POLICY")),
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: true,
            includeReview: true,
            createAllFolders: true);

        Assert.Equal(0, plan.TransferCount);
        Assert.Equal(1, plan.NameCollisionCount);
    }

    [Fact]
    public void BuildPlan_ReviewRowsCanBeExcluded()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "review.pdf"), "review");

        var document = Mapping(new FinalFolderMappingRow
        {
            SourceFolder = source,
            TargetFolder = "IC MANILA/RECORDS/OCOM/DIVISION/VARIOUS/VARIOUS GENERAL DOCS",
            Review = "Yes",
        });

        var plan = new FinalFolderPlanner().BuildPlan(
            document,
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: false,
            includeReview: false,
            createAllFolders: true);

        Assert.Equal(0, plan.TransferCount);
        Assert.Equal(1, plan.ExcludedReviewCount);
    }

    [Fact]
    public void BuildPlan_MissingSource_IsReported()
    {
        var plan = new FinalFolderPlanner().BuildPlan(
            Mapping(Row(Path.Combine(_root, "missing"), "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO")),
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: false,
            includeReview: true,
            createAllFolders: true);

        Assert.Equal(1, plan.MissingRowCount);
        Assert.Contains(plan.Rows, row => row.Status == "Missing source");
    }

    [Fact]
    public void BuildPlan_IgnoresNonPdfFiles()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "notes.txt"), "notes");
        File.WriteAllText(Path.Combine(source, "doc.pdf"), "pdf");

        var plan = new FinalFolderPlanner().BuildPlan(
            Mapping(Row(source, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO")),
            Path.Combine(_root, "destination"),
            copyMode: true,
            copyOneDuplicate: false,
            includeReview: true,
            createAllFolders: true);

        Assert.Single(plan.Files);
        Assert.Equal(1, plan.TransferCount);
    }

    [Fact]
    public void BuildPlan_RefusesFinalRootInsideSource()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;

        Assert.Throws<InvalidOperationException>(() =>
            new FinalFolderPlanner().BuildPlan(
                Mapping(Row(source, "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO")),
                source,
                copyMode: true,
                copyOneDuplicate: false,
                includeReview: true,
                createAllFolders: true));
    }

    private static FinalFolderMappingRow Row(string source, string target) => new()
    {
        SourceFolder = source,
        TargetFolder = target,
        Review = "No",
    };

    private static FinalFolderMappingDocument Mapping(params FinalFolderMappingRow[] rows) => new()
    {
        MappingPath = "mapping.xlsx",
        Rows = rows,
        FinalStructurePaths = new[]
        {
            "IC MANILA",
            "IC MANILA/RECORDS",
            "IC MANILA/RECORDS/OCOM",
            "IC MANILA/RECORDS/OCOM/DIVISION",
            "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL",
            "IC MANILA/RECORDS/OCOM/DIVISION/ACTUARIAL/HMO",
        },
    };
}
