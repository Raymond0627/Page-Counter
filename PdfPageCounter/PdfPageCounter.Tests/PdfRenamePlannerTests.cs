using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class PdfRenamePlannerTests : IDisposable
{
    private readonly string _root;

    public PdfRenamePlannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pcount-rename-" + Guid.NewGuid().ToString("N"));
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
        }
        catch
        {
            // Best effort test cleanup.
        }
    }

    [Fact]
    public void BuildPlan_RenamesAmpersandAndEnye()
    {
        var path = Path.Combine(_root, "A&B Señor.pdf");
        File.WriteAllText(path, "one");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var candidate = Assert.Single(plan.Candidates);
        Assert.Equal("A and B Senor.pdf", candidate.ProposedName);
        Assert.Equal("A and B Senor.pdf", candidate.FinalName);
        Assert.Equal(RenameItemStatus.Ready, candidate.Status);
        Assert.Equal(1, plan.ReadyCount);
    }

    [Fact]
    public void BuildPlan_RemovesSpecialCharactersForEcms()
    {
        var path = Path.Combine(_root, "Agent's Advisory No. 10-2017,OnLine (Final).pdf");
        File.WriteAllText(path, "content");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var candidate = Assert.Single(plan.Candidates);
        Assert.Equal("Agents Advisory No. 10 2017 OnLine Final.pdf", candidate.ProposedName);
        Assert.Equal("Agents Advisory No. 10 2017 OnLine Final.pdf", candidate.FinalName);
        Assert.Equal(RenameItemStatus.Ready, candidate.Status);
    }

    [Fact]
    public void BuildPlan_LeavesOnePdfExtension()
    {
        File.WriteAllText(Path.Combine(_root, "Policy.docx.pdf"), "one");
        File.WriteAllText(Path.Combine(_root, "Annex.pdf.pdf"), "two");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "Policy.docx.pdf" &&
            c.FinalName == "Policy.pdf" &&
            c.Status == RenameItemStatus.Ready);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "Annex.pdf.pdf" &&
            c.FinalName == "Annex.pdf" &&
            c.Status == RenameItemStatus.Ready);
    }

    [Fact]
    public void BuildPlan_DoubleExtensionCollisionGetsSuffix()
    {
        File.WriteAllText(Path.Combine(_root, "Policy.pdf"), "one");
        File.WriteAllText(Path.Combine(_root, "Policy.docx.pdf"), "two");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var changing = Assert.Single(plan.Candidates.Where(c => c.CurrentName == "Policy.docx.pdf"));
        Assert.Equal(RenameItemStatus.ConflictResolved, changing.Status);
        Assert.Equal("Policy_1.pdf", changing.FinalName);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "Policy.pdf" && c.Status == RenameItemStatus.NoChange);
    }

    [Fact]
    public void BuildPlan_CanPreserveSpecialCharacters()
    {
        var path = Path.Combine(_root, "Agent's Policy.pdf");
        File.WriteAllText(path, "content");

        var plan = new PdfRenamePlanner().BuildPlan(_root, removeSpecialCharacters: false);

        var candidate = Assert.Single(plan.Candidates);
        Assert.Equal("Agent's Policy.pdf", candidate.ProposedName);
        Assert.Equal(RenameItemStatus.NoChange, candidate.Status);
    }

    [Fact]
    public void BuildPlan_KeepsCleanFileAndSkipsNonPdf()
    {
        File.WriteAllText(Path.Combine(_root, "Clean.pdf"), "clean");
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "notes");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var candidate = Assert.Single(plan.Candidates);
        Assert.Equal(RenameItemStatus.NoChange, candidate.Status);
        Assert.Single(plan.SkippedFiles);
        Assert.EndsWith("notes.txt", plan.SkippedFiles[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildPlan_ExistingDifferentContent_GetsUnderscoreSuffix()
    {
        File.WriteAllText(Path.Combine(_root, "A&B.pdf"), "one");
        File.WriteAllText(Path.Combine(_root, "A and B.pdf"), "two");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var changing = Assert.Single(plan.Candidates.Where(c => c.CurrentName == "A&B.pdf"));
        Assert.Equal(RenameItemStatus.ConflictResolved, changing.Status);
        Assert.Equal("A and B_1.pdf", changing.FinalName);
        Assert.Contains(plan.Candidates, c =>
            c.CurrentName == "A and B.pdf" && c.Status == RenameItemStatus.NoChange);
    }

    [Fact]
    public void BuildPlan_ExistingIdenticalContent_IsMarkedDuplicate()
    {
        File.WriteAllText(Path.Combine(_root, "Copy&B.pdf"), "same");
        File.WriteAllText(Path.Combine(_root, "Copy and B.pdf"), "same");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var duplicate = Assert.Single(plan.Candidates.Where(c => c.CurrentName == "Copy&B.pdf"));
        Assert.Equal(RenameItemStatus.Duplicate, duplicate.Status);
        Assert.Equal(1, plan.DuplicateCount);
        Assert.Equal(0, plan.ReadyCount);
    }

    [Fact]
    public void BuildPlan_CaseOnlyChange_IsReady()
    {
        File.WriteAllText(Path.Combine(_root, "SEÑOR.pdf"), "content");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        var candidate = Assert.Single(plan.Candidates);
        Assert.Equal("SENOR.pdf", candidate.FinalName);
        Assert.Equal(RenameItemStatus.Ready, candidate.Status);
    }

    [Fact]
    public void BuildPlan_SubfoldersAreHandledIndependently()
    {
        var first = Path.Combine(_root, "one");
        var second = Path.Combine(_root, "two");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "A&B.pdf"), "one");
        File.WriteAllText(Path.Combine(second, "A&B.pdf"), "two");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        Assert.Equal(2, plan.ReadyCount);
        Assert.All(plan.Candidates, c => Assert.Equal("A and B.pdf", c.FinalName));
    }

    [Fact]
    public void BuildPlan_NoPdfs_ReturnsEmptyPlan()
    {
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "notes");

        var plan = new PdfRenamePlanner().BuildPlan(_root);

        Assert.Empty(plan.Candidates);
        Assert.Single(plan.SkippedFiles);
    }

    [Fact]
    public void BuildPlan_HonoursCancellation()
    {
        File.WriteAllText(Path.Combine(_root, "A&B.pdf"), "one");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            new PdfRenamePlanner().BuildPlan(_root, cts.Token));
    }
}
