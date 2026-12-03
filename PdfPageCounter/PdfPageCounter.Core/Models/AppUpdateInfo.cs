namespace PdfPageCounter.Core.Models;

/// <summary>A newer release discovered on GitHub.</summary>
public sealed class AppUpdateInfo
{
    public Version Version { get; init; } = new(0, 0);

    public string TagName { get; init; } = string.Empty;

    public string ReleaseName { get; init; } = string.Empty;

    public string ReleaseUrl { get; init; } = string.Empty;

    public string AssetName { get; init; } = string.Empty;

    public string DownloadUrl { get; init; } = string.Empty;

    public long Size { get; init; }

    /// <summary>GitHub asset digest, e.g. sha256:...</summary>
    public string Digest { get; init; } = string.Empty;

    public string Notes { get; init; } = string.Empty;
}
