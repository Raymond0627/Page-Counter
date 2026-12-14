namespace PdfPageCounter.Core.Models;

/// <summary>
/// The remote lock state published by the Lumeed Control app.
/// A missing document is treated as unlocked by <see cref="AppControlFetchStatus.NotFound"/>.
/// </summary>
public sealed class AppControlState
{
    public bool Locked { get; init; }

    public string Message { get; init; } = string.Empty;

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public string UpdatedBy { get; init; } = string.Empty;
}
