using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class EcmsPathTests
{
    [Fact]
    public void Normalize_TrimsSegmentsAndJoinsWithEcmsSeparator()
    {
        Assert.Equal("IC MANILA / HUMAN RESOURCES / 201 Files",
            EcmsPath.Normalize(" IC MANILA /  HUMAN RESOURCES\\201 Files "));
    }

    [Fact]
    public void SanitizeSegment_ReplacesAmpersandAndBannedCharacters()
    {
        Assert.Equal("R and D", EcmsPath.SanitizeSegment("R&D"));
        Assert.Equal("O_Brien", EcmsPath.SanitizeSegment("O'Brien"));
        Assert.Equal("A_B", EcmsPath.SanitizeSegment("A?B"));
        Assert.Equal("_", EcmsPath.SanitizeSegment("???"));
    }

    [Fact]
    public void SanitizePath_ReportsChanges()
    {
        var (path, changed, note) = EcmsPath.SanitizePath("Records / R&D / A?B");

        Assert.Equal("Records / R and D / A_B", path);
        Assert.True(changed);
        Assert.Contains("R&D -> R and D", note);
        Assert.Contains("A?B -> A_B", note);
    }

    [Fact]
    public void GetParentAndLeaf_WorkAtEveryDepth()
    {
        Assert.Equal("IC MANILA / HUMAN RESOURCES", EcmsPath.GetParent("IC MANILA / HUMAN RESOURCES / 201 Files"));
        Assert.Equal("201 Files", EcmsPath.GetLeaf("IC MANILA / HUMAN RESOURCES / 201 Files"));
        Assert.Equal(string.Empty, EcmsPath.GetParent("IC MANILA"));
    }

    [Fact]
    public void SanitizeSegment_ShortensLongFolderNamesToEcmsLimit()
    {
        const string longName = "2017 BROKERS BILLING RECEIVING FOLDERS VOL 1 (OLD DRS) output";

        var cleaned = EcmsPath.SanitizeSegment(longName);
        var second = EcmsPath.SanitizeSegment(longName);

        Assert.True(cleaned.Length <= EcmsPath.MaxFolderNameLength);
        Assert.Equal(EcmsPath.MaxFolderNameLength, cleaned.Length);
        Assert.Equal(cleaned, second);
        Assert.StartsWith("2017 BROKERS BILLING", cleaned);
    }

    [Fact]
    public void SanitizeSegment_LongNamesWithSamePrefixGetDifferentSuffixes()
    {
        var first = EcmsPath.SanitizeSegment(
            "2017 BROKERS BILLING RECEIVING FOLDERS VOL 1 (OLD DRS) output");
        var second = EcmsPath.SanitizeSegment(
            "2017 BROKERS BILLING RECEIVING FOLDERS VOL 2 (OLD DRS) output");

        Assert.True(first.Length <= EcmsPath.MaxFolderNameLength);
        Assert.True(second.Length <= EcmsPath.MaxFolderNameLength);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void IsValid_RejectsFolderNamesLongerThanEcmsLimit()
    {
        Assert.False(EcmsPath.IsValid("IC MANILA / " + new string('A', 31)));
        Assert.True(EcmsPath.IsValid("IC MANILA / " + new string('A', 30)));
    }

    [Fact]
    public void IsValid_RejectsBannedSegments()
    {
        Assert.True(EcmsPath.IsValid("IC MANILA / HUMAN RESOURCES"));
        Assert.False(EcmsPath.IsValid("IC MANILA / R&D"));
        Assert.False(EcmsPath.IsValid("IC MANILA / .."));
    }
}
