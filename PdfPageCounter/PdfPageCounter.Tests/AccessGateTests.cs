using PdfPageCounter.Core.Models;
using PdfPageCounter.Core.Services;

namespace PdfPageCounter.Tests;

public sealed class AccessGateTests
{
    [Fact]
    public void InitialState_IsVerifyingAndBlocked()
    {
        var gate = new AccessGate();

        Assert.Equal(AccessStatus.Verifying, gate.Status);
        Assert.True(gate.IsBlocked);
    }

    [Fact]
    public void InitialFailure_BlocksImmediatelyBecauseInternetIsRequiredAtLaunch()
    {
        var gate = new AccessGate();
        var change = gate.ApplyFailure("offline");

        Assert.True(change.Changed);
        Assert.Equal(AccessStatus.Unverified, gate.Status);
        Assert.True(gate.IsBlocked);
        Assert.Equal(AccessGate.VerificationMessage, gate.Message);
    }

    [Fact]
    public void SuccessfulUnlockedResponse_AllowsTheApp()
    {
        var gate = new AccessGate();
        var change = gate.ApplySuccess(new AppControlState { Locked = false });

        Assert.True(change.Changed);
        Assert.True(change.BecameUnlocked);
        Assert.Equal(AccessStatus.Unlocked, gate.Status);
        Assert.False(gate.IsBlocked);
    }

    [Fact]
    public void LockedResponse_BlocksWithTheRemoteMessage()
    {
        var gate = new AccessGate();
        gate.ApplySuccess(new AppControlState { Locked = false });

        var change = gate.ApplySuccess(new AppControlState
        {
            Locked = true,
            Message = "Locked for maintenance",
        });

        Assert.True(change.Changed);
        Assert.True(change.BecameBlocked);
        Assert.Equal(AccessStatus.Locked, gate.Status);
        Assert.Equal("Locked for maintenance", gate.Message);
    }

    [Fact]
    public void BlankOrLiteralQuotes_FallBackToTheDefaultMessage()
    {
        Assert.Equal(AccessGate.DefaultLockMessage, AccessGate.NormalizeMessage(null));
        Assert.Equal(AccessGate.DefaultLockMessage, AccessGate.NormalizeMessage("  "));
        Assert.Equal(AccessGate.DefaultLockMessage, AccessGate.NormalizeMessage("\"\""));
        Assert.Equal("Custom", AccessGate.NormalizeMessage(" Custom "));
    }

    [Fact]
    public void FailuresWithinTheGracePeriod_DoNotLockAnAlreadyUnlockedSession()
    {
        var gate = new AccessGate();
        gate.ApplySuccess(new AppControlState());

        var start = DateTimeOffset.Parse("2026-12-14T00:00:00Z");
        gate.ApplyFailure("blip", start);
        gate.ApplyFailure("blip", start.AddMinutes(4));

        Assert.Equal(AccessStatus.Unlocked, gate.Status);
        Assert.Equal(2, gate.ConsecutiveFailures);
    }

    [Fact]
    public void FailuresPastTheGracePeriod_BlockTheApp()
    {
        var gate = new AccessGate();
        gate.ApplySuccess(new AppControlState());

        var start = DateTimeOffset.Parse("2026-12-14T00:00:00Z");
        gate.ApplyFailure("blip", start);
        gate.ApplyFailure("blip", start.AddMinutes(4));
        var change = gate.ApplyFailure("offline", start.AddMinutes(5));

        Assert.True(change.Changed);
        Assert.True(change.BecameBlocked);
        Assert.Equal(AccessStatus.Unverified, gate.Status);
        Assert.True(gate.IsBlocked);
    }

    [Fact]
    public void FailureNeverDowngradesAConfirmedLock()
    {
        var gate = new AccessGate();
        gate.ApplySuccess(new AppControlState { Locked = true, Message = "Locked" });

        var change = gate.ApplyFailure("offline");

        Assert.False(change.Changed);
        Assert.Equal(AccessStatus.Locked, gate.Status);
        Assert.Equal("Locked", gate.Message);
    }

    [Fact]
    public void SuccessfulUnlock_RecoversFromLockedOrUnverified()
    {
        var gate = new AccessGate();
        gate.ApplySuccess(new AppControlState { Locked = true, Message = "Locked" });

        var unlocked = gate.ApplySuccess(new AppControlState { Locked = false });

        Assert.True(unlocked.BecameUnlocked);
        Assert.Equal(AccessStatus.Unlocked, gate.Status);
        Assert.Equal(0, gate.ConsecutiveFailures);
        Assert.Equal(string.Empty, gate.Message);
    }

    [Fact]
    public void SuccessfulResponseAfterFailures_ResetsTheFailureCount()
    {
        var gate = new AccessGate();
        gate.ApplySuccess(new AppControlState());
        gate.ApplyFailure("blip");
        gate.ApplyFailure("blip");

        gate.ApplySuccess(new AppControlState { Locked = false });

        Assert.Equal(AccessStatus.Unlocked, gate.Status);
        Assert.Equal(0, gate.ConsecutiveFailures);
    }
}
