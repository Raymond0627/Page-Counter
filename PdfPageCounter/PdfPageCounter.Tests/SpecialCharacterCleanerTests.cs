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
    public void CleanFileName_KeepsOtherPunctuationWhenSpecialRemovalIsOff()
    {
        Assert.Equal("Policy (2024), #1.pdf", SpecialCharacterCleaner.CleanFileName("Policy (2024), #1.pdf"));
    }

    [Theory]
    [InlineData("Agent's Walkin Exams.pdf", "Agents Walkin Exams.pdf")]
    [InlineData("Advisory re IC's Entrance Gate.pdf", "Advisory re ICs Entrance Gate.pdf")]
    [InlineData("Advisory No. 10-2017,OnLine.pdf", "Advisory No. 10 2017 OnLine.pdf")]
    [InlineData("Policy (2024), #1.pdf", "Policy 2024 1.pdf")]
    [InlineData("A&B Proposal.pdf", "A and B Proposal.pdf")]
    [InlineData("Señor's Policy.pdf", "Senors Policy.pdf")]
    [InlineData("Report_Name-2024.pdf", "Report_Name 2024.pdf")]
    [InlineData("Dashed - Name.pdf", "Dashed Name.pdf")]
    public void CleanFileName_RemovesSpecialCharacters(string input, string expected)
    {
        Assert.Equal(expected, SpecialCharacterCleaner.CleanFileName(input, removeSpecialCharacters: true));
    }

    [Fact]
    public void CleanFileName_SpecialRemovalCollapsesGaps()
    {
        Assert.Equal(
            "Agents Advisory 10 2017 Final.pdf",
            SpecialCharacterCleaner.CleanFileName("Agent's - Advisory (10-2017) Final.pdf", removeSpecialCharacters: true));
    }

    [Theory]
    [InlineData("A.pdf.pdf", "A.pdf")]
    [InlineData("A.docx.pdf", "A.pdf")]
    [InlineData("A.doc.pdf", "A.pdf")]
    [InlineData("A.pptx.pdf", "A.pdf")]
    [InlineData("A.PDF.pdf", "A.pdf")]
    [InlineData("A.docx.docx.pdf", "A.pdf")]
    [InlineData("A.docx.PDF", "A.PDF")]
    [InlineData("A.pdf", "A.pdf")]
    [InlineData("A.2024.pdf", "A.2024.pdf")]
    [InlineData("Memo_A.Ababat.pdf", "Memo_A.Ababat.pdf")]
    public void CleanFileName_LeavesOnePdfExtension(string input, string expected)
    {
        Assert.Equal(expected, SpecialCharacterCleaner.CleanFileName(input, leaveOnePdfExtension: true));
    }

    [Fact]
    public void CleanFileName_RemovesSpecialCharactersAndExtraExtensions()
    {
        Assert.Equal(
            "Agents Report.pdf",
            SpecialCharacterCleaner.CleanFileName(
                "Agent's Report.docx.pdf",
                removeSpecialCharacters: true,
                leaveOnePdfExtension: true));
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
