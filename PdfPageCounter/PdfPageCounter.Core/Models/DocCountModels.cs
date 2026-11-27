using System.Text.RegularExpressions;

namespace PdfPageCounter.Core.Models;

/// <summary>
/// A filename split into date prefix, document count, division, and company.
/// Accepted forms:
///   0001_017_COMPANY.pdf              -> count only
///   2019020028_003_COMPANY.pdf        -> YYYYMM + count
/// </summary>
public sealed class ParsedDocName
{
    public string DatePrefix { get; init; } = string.Empty;

    public int Count { get; init; }

    public string Division { get; init; } = string.Empty;

    public string Company { get; init; } = string.Empty;

    /// <summary>Original extension, including the dot (e.g. ".pdf").</summary>
    public string Extension { get; init; } = ".pdf";

    public bool HasDate => DatePrefix.Length == 6;

    public string CountText => Count.ToString("D4");

    public DocCountGroupKey GroupKey => new(
        DatePrefix,
        Division.ToUpperInvariant(),
        Company.ToUpperInvariant());

    public string BuildFileName(int count) =>
        DatePrefix + count.ToString("D4") + "_" + Division + "_" + Company + Extension;
}

/// <summary>Identity of one date/division/company sequence.</summary>
public readonly record struct DocCountGroupKey(
    string DatePrefix,
    string DivisionKey,
    string CompanyKey);

/// <summary>Parses the two supported document filename shapes.</summary>
public static class DocNameParser
{
    private static readonly Regex Pattern = new(
        @"^(?<prefix>\d{10}|\d{4})_(?<division>[^_]+)_(?<company>.+)\.pdf$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Parses <paramref name="fileName"/>. Returns false with a display reason
    /// when the name does not follow either accepted shape.
    /// </summary>
    public static bool TryParse(string fileName, out ParsedDocName? parsed, out string error)
    {
        parsed = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(fileName))
        {
            error = "Empty filename.";
            return false;
        }

        var match = Pattern.Match(fileName);
        if (!match.Success)
        {
            error = "Expected NNNN_DIV_COMPANY.pdf or YYYYMMNNNN_DIV_COMPANY.pdf.";
            return false;
        }

        var prefix = match.Groups["prefix"].Value;
        var division = match.Groups["division"].Value.Trim();
        var company = match.Groups["company"].Value.Trim();

        if (division.Length == 0 || company.Length == 0)
        {
            error = "Division or company is empty.";
            return false;
        }

        var datePrefix = string.Empty;
        string countText;

        if (prefix.Length == 10)
        {
            datePrefix = prefix[..6];
            countText = prefix[6..];

            if (!int.TryParse(datePrefix[..4], out var year)
                || !int.TryParse(datePrefix[4..], out var month))
            {
                error = "Date prefix is not a valid YYYYMM.";
                return false;
            }

            if (year < 1900 || year > 2100 || month is < 1 or > 12)
            {
                error = $"Date prefix '{datePrefix}' is outside the supported range.";
                return false;
            }
        }
        else
        {
            countText = prefix;
        }

        if (!int.TryParse(countText, out var count) || count is < 1 or > 9999)
        {
            error = $"Document count '{countText}' must be between 0001 and 9999.";
            return false;
        }

        parsed = new ParsedDocName
        {
            DatePrefix = datePrefix,
            Count = count,
            Division = division,
            Company = company,
            Extension = Path.GetExtension(fileName),
        };

        return true;
    }
}
