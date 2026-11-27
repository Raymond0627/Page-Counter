using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public class SpecialCharacterCleanerTests
{
    [Theory]
    [InlineData("A&B.pdf", "A and B.pdf")]
    [InlineData("A & B.pdf", "A and B.pdf")]
    [InlineData("A  &  B.pdf", "A and B.pdf")]
    [InlineData("Señor Policy.pdf", "Senor Policy.pdf")]
    [InlineData("SEÑOR & CO.pdf", "SENOR and CO.pdf")]
    [InlineData("&Company.pdf", "and Company.pdf")]
    [InlineData("Company&.pdf", "Company and.pdf")]
    [InlineData("Clean.pdf", "Clean.pdf")]
    [InlineData("A&B", "A and B")]
    public void CleanFileName_AppliesTheDocumentedRules(string input, string expected)
    {
        Assert.Equal(expected, SpecialCharacterCleaner.CleanFileName(input));
    }

    [Fact]
    public void CleanStem_HandlesDecomposedEnye()
    {
        var decomposed = "Sen\u0303or";
        Assert.Equal("Senor", SpecialCharacterCleaner.CleanStem(decomposed));
    }

    [Fact]
    public void CleanFileName_TrimsTrailingDotAndSpace()
    {
        Assert.Equal("Policy.pdf", SpecialCharacterCleaner.CleanFileName("Policy .pdf"));
    }

    [Fact]
    public void CleanFileName_KeepsOtherPunctuation()
    {
        Assert.Equal("Policy (2024), #1.pdf", SpecialCharacterCleaner.CleanFileName("Policy (2024), #1.pdf"));
    }

    [Fact]
    public void CleanFileName_TruncatesVeryLongNames()
    {
        var input = new string('A', 400) + "&B.pdf";
        var result = SpecialCharacterCleaner.CleanFileName(input);
        Assert.True(result.Length <= SpecialCharacterCleaner.MaxFileNameLength);
        Assert.EndsWith(".pdf", result, StringComparison.OrdinalIgnoreCase);
    }
}
