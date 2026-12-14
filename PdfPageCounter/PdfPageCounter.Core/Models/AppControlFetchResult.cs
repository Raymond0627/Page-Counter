namespace PdfPageCounter.Core.Models;

public enum AppControlFetchStatus
{
    /// <summary>The control document was read successfully.</summary>
    Success,

    /// <summary>The document does not exist yet; treat the app as unlocked.</summary>
    NotFound,

    /// <summary>The request failed or the response was invalid.</summary>
    Failed,
}

/// <summary>Result of one control-plane lookup.</summary>
public sealed class AppControlFetchResult
{
    public AppControlFetchStatus Status { get; init; }

    public AppControlState State { get; init; } = new();

    public string Error { get; init; } = string.Empty;

    /// <summary>
    /// True when the server answered (including a missing document). A failed
    /// lookup must block the app when internet access is required at launch.
    /// </summary>
    public bool IsSuccess => Status is AppControlFetchStatus.Success or AppControlFetchStatus.NotFound;
}
