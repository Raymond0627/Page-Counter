using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Helpers for ECMS folder paths. ECMS uses " / " between path segments, rejects
/// a documented set of characters in folder names, and limits each folder name
/// to 30 characters. File names are left untouched; only folders are sanitised.
/// </summary>
public static class EcmsPath
{
    /// <summary>Maximum length accepted by the ECMS folder APIs.</summary>
    public const int MaxFolderNameLength = 30;

    private const string BannedCharacters = "@&!#%'^*+[];,{}|:<>?~\\\"";

    private static readonly Regex AmpersandPattern = new(
        @"[ \t]*&[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MultiSpacePattern = new(
        @"[ \t]{2,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MultiUnderscorePattern = new(
        @"_{2,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Normalises a path to the ECMS style: trimmed segments joined by " / ".
    /// Both '/' and '\' are treated as separators.
    /// </summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var segments = input
            .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(segment => segment.Length > 0)
            .ToArray();

        return string.Join(" / ", segments);
    }

    /// <summary>Joins a base path and one or more relative segments.</summary>
    public static string Combine(string? basePath, params string?[] segments)
    {
        var parts = new List<string>();
        var normalizedBase = Normalize(basePath);
        if (normalizedBase.Length > 0)
        {
            parts.Add(normalizedBase);
        }

        foreach (var segment in segments)
        {
            var normalized = Normalize(segment);
            if (normalized.Length > 0)
            {
                parts.Add(normalized);
            }
        }

        return Normalize(string.Join(" / ", parts));
    }

    /// <summary>Returns the parent path, or an empty string for a root cabinet.</summary>
    public static string GetParent(string? path)
    {
        var normalized = Normalize(path);
        var index = normalized.LastIndexOf(" / ", StringComparison.Ordinal);
        return index < 0 ? string.Empty : normalized[..index];
    }

    /// <summary>Returns the final segment of a path.</summary>
    public static string GetLeaf(string? path)
    {
        var normalized = Normalize(path);
        var index = normalized.LastIndexOf(" / ", StringComparison.Ordinal);
        return index < 0 ? normalized : normalized[(index + 3)..];
    }

    /// <summary>
    /// Cleans one folder name. '&amp;' becomes ' and ' (matching the Clean Names
    /// tab), other banned characters become underscores, and runs of spaces or
    /// underscores are collapsed. The result is never empty.
    /// </summary>
    public static string SanitizeSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return "_";
        }

        var result = segment.Normalize(NormalizationForm.FormC);
        result = AmpersandPattern.Replace(result, " and ");

        var builder = new StringBuilder(result.Length);
        foreach (var character in result)
        {
            if (character == '&')
            {
                builder.Append(" and ");
            }
            else if (BannedCharacters.Contains(character, StringComparison.Ordinal))
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(character);
            }
        }

        result = builder.ToString();
        result = MultiSpacePattern.Replace(result, " ");
        result = MultiUnderscorePattern.Replace(result, "_");
        result = result.Trim().TrimEnd('.', ' ');
        if (result.Length == 0)
        {
            return "_";
        }

        if (result.Length > MaxFolderNameLength)
        {
            // ECMS rejects folder names above 30 characters. Keep a readable
            // prefix and append a stable short hash so two long names that
            // share the same prefix cannot collide.
            var hash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(result)))[..6].ToLowerInvariant();
            var suffix = "_" + hash;
            var maxPrefix = MaxFolderNameLength - suffix.Length;
            var prefix = result[..Math.Min(result.Length, maxPrefix)].TrimEnd(' ', '.', '_');
            if (prefix.Length == 0)
            {
                prefix = "folder";
            }

            if (prefix.Length > maxPrefix)
            {
                prefix = prefix[..maxPrefix].TrimEnd(' ', '.', '_');
            }

            result = prefix.Length == 0 ? suffix.TrimStart('_') : prefix + suffix;
        }

        return result;
    }

    /// <summary>
    /// Sanitises every segment of a path. Returns the cleaned path, whether any
    /// segment changed, and a human-readable note describing the changes.
    /// </summary>
    public static (string Path, bool Changed, string Note) SanitizePath(string? path)
    {
        var normalized = Normalize(path);
        if (normalized.Length == 0)
        {
            return (string.Empty, false, string.Empty);
        }

        var segments = normalized.Split(" / ", StringSplitOptions.None);
        var cleanedSegments = new string[segments.Length];
        var changed = false;
        var notes = new List<string>();

        for (var index = 0; index < segments.Length; index++)
        {
            var original = segments[index];
            var cleaned = SanitizeSegment(original);
            if (string.Equals(cleaned, original, StringComparison.Ordinal))
            {
                cleanedSegments[index] = original;
                continue;
            }

            changed = true;
            cleanedSegments[index] = cleaned;
            notes.Add($"{original} -> {cleaned}");
        }

        return (string.Join(" / ", cleanedSegments), changed, string.Join("; ", notes));
    }

    /// <summary>
    /// Returns the first character ECMS rejects in a segment, or '\0' when the
    /// segment is acceptable.
    /// </summary>
    public static char FindBannedCharacter(string? segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return '\0';
        }

        foreach (var character in segment)
        {
            if (BannedCharacters.Contains(character, StringComparison.Ordinal))
            {
                return character;
            }
        }

        return '\0';
    }

    /// <summary>True when a path has at least one segment and no banned names.</summary>
    public static bool IsValid(string? path)
    {
        var normalized = Normalize(path);
        if (normalized.Length == 0)
        {
            return false;
        }

        foreach (var segment in normalized.Split(" / ", StringSplitOptions.None))
        {
            if (segment.Length == 0 || segment.Length > MaxFolderNameLength || segment is "." or "..")
            {
                return false;
            }

            if (FindBannedCharacter(segment) != '\0')
            {
                return false;
            }
        }

        return true;
    }
}
