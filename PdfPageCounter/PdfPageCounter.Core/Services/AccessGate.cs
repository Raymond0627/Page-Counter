using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

public enum AccessStatus
{
    /// <summary>Startup check is still running; the app is not usable yet.</summary>
    Verifying,

    /// <summary>The control server confirmed the app is unlocked.</summary>
    Unlocked,

    /// <summary>The administrator locked the app.</summary>
    Locked,

    /// <summary>The app could not verify its status; internet is required.</summary>
    Unverified,
}

public readonly record struct AccessGateChange(AccessStatus Previous, AccessStatus Current)
{
    public bool Changed => Previous != Current;

    public bool BecameBlocked =>
        Previous == AccessStatus.Unlocked && Current != AccessStatus.Unlocked;

    public bool BecameUnlocked =>
        Current == AccessStatus.Unlocked && Previous != AccessStatus.Unlocked;
}

/// <summary>
/// Pure state machine for the remote kill switch. Internet is required at
/// launch, so an initial failure immediately moves to <see cref="AccessStatus.Unverified"/>.
/// While the app is already running, continuous verification failures are
/// tolerated for <see cref="FailureGrace"/> so a brief Wi-Fi blip does not
/// instantly lock a working session. Polling speed is controlled separately by
/// the remote <c>pollSeconds</c> setting and does not change this grace window.
/// </summary>
public sealed class AccessGate
{
    /// <summary>How long a running session can go without a successful check.</summary>
    public static readonly TimeSpan FailureGrace = TimeSpan.FromMinutes(5);

    public const string DefaultLockMessage =
        "This application has been temporarily locked by Lumeed IT. " +
        "Please contact the IT department for assistance.";

    public const string VerificationMessage =
        "Lumeed Pcount could not verify its access status. " +
        "Connect to the internet and try again.";

    private DateTimeOffset? _firstFailureAtUtc;

    public AccessStatus Status { get; private set; } = AccessStatus.Verifying;

    public string Message { get; private set; } = string.Empty;

    public int ConsecutiveFailures { get; private set; }

    public bool IsBlocked => Status != AccessStatus.Unlocked;

    public AccessGateChange ApplySuccess(AppControlState state)
    {
        var previous = Status;
        ConsecutiveFailures = 0;
        _firstFailureAtUtc = null;

        if (state.Locked)
        {
            Status = AccessStatus.Locked;
            Message = NormalizeMessage(state.Message);
        }
        else
        {
            Status = AccessStatus.Unlocked;
            Message = string.Empty;
        }

        return new AccessGateChange(previous, Status);
    }

    public AccessGateChange ApplyFailure(
        string? error,
        DateTimeOffset? now = null)
    {
        var previous = Status;

        // A server-confirmed lock is stronger than a connectivity failure.
        // Never downgrade it to "unverified" while the lock may still be active.
        if (Status == AccessStatus.Locked)
        {
            return new AccessGateChange(previous, Status);
        }

        var current = now ?? DateTimeOffset.UtcNow;
        _firstFailureAtUtc ??= current;
        ConsecutiveFailures++;

        // Launch (Verifying) and already-unverified sessions block immediately.
        // An unlocked session is allowed a short connectivity grace period.
        if (Status == AccessStatus.Unlocked &&
            current - _firstFailureAtUtc.Value < FailureGrace)
        {
            return new AccessGateChange(previous, Status);
        }

        Status = AccessStatus.Unverified;
        Message = VerificationMessage;
        return new AccessGateChange(previous, Status);
    }

    /// <summary>
    /// The Firestore console can store a literal <c>""</c> when a string field is
    /// typed with quotes; treat it as empty and fall back to the default message.
    /// </summary>
    public static string NormalizeMessage(string? message)
    {
        var trimmed = (message ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed == "\"\"")
        {
            return DefaultLockMessage;
        }

        return trimmed;
    }
}
