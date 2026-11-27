using System.Security.Cryptography;

namespace PdfPageCounter.Core.Services;

/// <summary>Streaming SHA-256 helpers used for collision and duplicate checks.</summary>
public static class ContentHasher
{
    /// <summary>
    /// Returns the lowercase hexadecimal SHA-256 of a file. The file is opened
    /// with shared read/write access so a PDF that is open in a viewer can still
    /// be compared.
    /// </summary>
    public static string Sha256File(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Fast fingerprint for large trees: file length plus SHA-256 of the first
    /// and last 16 KB (or the whole file when it is smaller). This is only used
    /// to avoid reading every candidate in full; matching fingerprints are
    /// confirmed with <see cref="Sha256File"/> and a page count.
    /// </summary>
    public static string QuickFingerprint(string path, int sampleBytes = 16 * 1024)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        var length = stream.Length;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(length));

        if (length > 0)
        {
            var take = (int)Math.Min(Math.Max(1, sampleBytes), length);
            var buffer = new byte[take];

            stream.ReadExactly(buffer, 0, buffer.Length);
            hash.AppendData(buffer);

            if (length > take)
            {
                stream.Seek(-take, SeekOrigin.End);
                stream.ReadExactly(buffer, 0, buffer.Length);
                hash.AppendData(buffer);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// True when both files exist, have the same length, and the same SHA-256.
    /// Any I/O or access error is treated as "not the same" so a caller can
    /// safely fall back to a unique filename instead of overwriting.
    /// </summary>
    public static bool SameContent(string firstPath, string secondPath)
    {
        try
        {
            var first = new FileInfo(firstPath);
            var second = new FileInfo(secondPath);
            if (!first.Exists || !second.Exists || first.Length != second.Length)
            {
                return false;
            }

            return string.Equals(
                Sha256File(firstPath),
                Sha256File(secondPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
