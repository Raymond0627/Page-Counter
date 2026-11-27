using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Tests;

public class DocNameParserTests
{
    [Fact]
    public void ParsesCountOnlyName()
    {
        Assert.True(DocNameParser.TryParse(
            "0001_017_MALAYAN INS CO INC.pdf",
            out var parsed,
            out var error));

        Assert.NotNull(parsed);
        Assert.Equal(string.Empty, parsed!.DatePrefix);
        Assert.Equal(1, parsed.Count);
        Assert.Equal("017", parsed.Division);
        Assert.Equal("MALAYAN INS CO INC", parsed.Company);
        Assert.False(parsed.HasDate);
        Assert.Equal("0002_017_MALAYAN INS CO INC.pdf", parsed.BuildFileName(2));
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void ParsesDateAndCountName()
    {
        Assert.True(DocNameParser.TryParse(
            "2019020028_003_KAISER INTERNATIONAL HEALTH GROUP INC.pdf",
            out var parsed,
            out _));

        Assert.NotNull(parsed);
        Assert.Equal("201902", parsed!.DatePrefix);
        Assert.Equal(28, parsed.Count);
        Assert.Equal("003", parsed.Division);
        Assert.Equal("KAISER INTERNATIONAL HEALTH GROUP INC", parsed.Company);
        Assert.True(parsed.HasDate);
        Assert.Equal(
            "2019020029_003_KAISER INTERNATIONAL HEALTH GROUP INC.pdf",
            parsed.BuildFileName(29));
    }

    [Fact]
    public void PreservesUnderscoresInsideCompany()
    {
        Assert.True(DocNameParser.TryParse(
            "0001_003_ABC_DEF INS CO.pdf",
            out var parsed,
            out _));

        Assert.Equal("ABC_DEF INS CO", parsed!.Company);
        Assert.Equal("0002_003_ABC_DEF INS CO.pdf", parsed.BuildFileName(2));
    }

    [Fact]
    public void PreservesExtensionCase()
    {
        Assert.True(DocNameParser.TryParse("0001_003_COMPANY.PDF", out var parsed, out _));
        Assert.Equal(".PDF", parsed!.Extension);
        Assert.Equal("0002_003_COMPANY.PDF", parsed.BuildFileName(2));
    }

    [Theory]
    [InlineData("202502124_003_GSIS WITH FIDELITY INSURANCE COMPANY INC.pdf")]
    [InlineData("2019130028_003_COMPANY.pdf")]
    [InlineData("1899010001_003_COMPANY.pdf")]
    [InlineData("2101010001_003_COMPANY.pdf")]
    [InlineData("0000_003_COMPANY.pdf")]
    [InlineData("0001_003_.pdf")]
    [InlineData("COMPANY.pdf")]
    public void RejectsInvalidNames(string fileName)
    {
        Assert.False(DocNameParser.TryParse(fileName, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
