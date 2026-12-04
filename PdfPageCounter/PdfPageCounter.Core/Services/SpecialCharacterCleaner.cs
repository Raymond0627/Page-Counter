using System.Text;
using System.Text.RegularExpressions;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Applies the Clean Names rules to a PDF filename:
///   &amp;  ->  and
///   ñ  ->  n
///   Ñ  ->  N
/// When special-character removal is enabled, apostrophes are removed and other
/// punctuation (for example - , ( ) #) becomes a space. Letters, numbers,
/// spaces, underscores, periods and the extension are kept. Only the filename
/// stem is touched; the extension is kept as-is.
/// </summary>
public static class SpecialCharacterCleaner
{
    /// <summary>Longest filename we will emit, including the extension.</summary>
    public const int MaxFileNameLength = 240;

    private static readonly Regex AmpersandPattern = new(
        @"[ \t]*&[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ApostrophePattern = new(
        "['\u2018\u2019\u02BC]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpecialCharacterPattern = new(
        @"[^\p{L}\p{M}\p{N}\s_.]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MultiSpacePattern = new(
        @"[ \t]{2,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Cleans a filename stem (no directory, no extension).</summary>
    public static string CleanStem(string stem, bool removeSpecialCharacters = false)
    {
        if (string.IsNullOrEmpty(stem))
        {
            return stem;
        }

        // FormC turns a decomposed n + combining tilde into ñ so the explicit
        // character replacements below catch both spellings.
        var result = stem.Normalize(NormalizationForm.FormC);
        result = result.Replace('ñ', 'n').Replace('Ñ', 'N');
        result = AmpersandPattern.Replace(result, " and ");

        if (removeSpecialCharacters)
        {
            // Apostrophes are dropped without leaving a gap ("Agent's" ->
            // "Agents"); other punctuation is replaced by a space so the words
            // on either side stay readable ("10-2017,OnLine" -> "10 2017 OnLine").
            result = ApostrophePattern.Replace(result, string.Empty);
            result = SpecialCharacterPattern.Replace(result, " ");
        }

        result = MultiSpacePattern.Replace(result, " ");
        result = result.Trim();
        result = result.TrimEnd('.', ' ');
        return result;
    }

    /// <summary>Cleans a complete PDF filename while preserving its extension.</summary>
    public static string CleanFileName(string fileName, bool removeSpecialCharacters = false)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return fileName;
        }

        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var cleaned = CleanStem(stem, removeSpecialCharacters);

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = "document";
        }

        var candidate = cleaned + extension;
        if (candidate.Length <= MaxFileNameLength)
        {
            return candidate;
        }

        var maxStemLength = Math.Max(1, MaxFileNameLength - extension.Length);
        cleaned = cleaned[..Math.Min(cleaned.Length, maxStemLength)].TrimEnd('.', ' ');
        if (cleaned.Length == 0)
        {
            cleaned = "document";
        }

        return cleaned + extension;
    }
}
