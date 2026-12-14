namespace PdfPageCounter.Core.Models;

/// <summary>
/// The remote lock state published by the Lumeed Control app.
/// A missing document is treated as unlocked by <see cref="AppControlFetchStatus.NotFound"/>.
/// </summary>
public sealed class AppControlState
{
    public bool Locked { get; init; }

    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// How often the desktop app should check in, in seconds. The admin page
    /// writes this value; the app clamps it to 10-300 seconds. A missing value
    /// falls back to <see cref="AppControlServiceDefaults.PollSeconds"/>.
    /// </summary>
    public int? PollSeconds { get; init; }

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public string UpdatedBy { get; init; } = string.Empty;
}

/// <summary>Defaults shared by the desktop client and the admin page.</summary>
public static class AppControlServiceDefaults
{
    public const int PollSeconds = 15;
    public const int MinimumPollSeconds = 10;
    public const int MaximumPollSeconds = 300;
}
