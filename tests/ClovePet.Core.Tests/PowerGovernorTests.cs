using ClovePet.Core.Perception;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;
using ClovePet.Core.Tests.Fakes;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class PowerGovernorTests
{
    [Fact]
    public void PowerTierProfile_MatchesThreeTierFpsBudgets()
    {
        var active = PowerTierProfile.ForTier(PowerTier.Active);
        var idle = PowerTierProfile.ForTier(PowerTier.Idle);
        var sleep = PowerTierProfile.ForTier(PowerTier.Sleep);

        Assert.Equal(60, active.TargetFps);
        Assert.InRange(active.TargetFps, 30, 60);
        Assert.False(active.LowProcessorUsageMode);

        Assert.Equal(12, idle.TargetFps);
        Assert.InRange(idle.TargetFps, 10, 15);
        Assert.True(idle.LowProcessorUsageMode);

        Assert.Equal(2, sleep.TargetFps);
        Assert.InRange(sleep.TargetFps, 1, 5);
        Assert.True(sleep.LowProcessorUsageMode);
    }

    [Fact]
    public void Update_SwitchesBetweenActiveIdleAndSleepBasedOnPetActivity()
    {
        var platform = new FakeDesktopPlatform();
        var governor = new PowerGovernor(platform);
        platform.ResetCallCounts();

        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(PowerTier.Active, governor.CurrentTier);
        Assert.Equal(PowerTier.Active, platform.CurrentPowerTier);

        governor.Update(PetActivityState.Idle, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(PowerTier.Idle, governor.CurrentTier);
        Assert.Equal(PowerTier.Idle, platform.CurrentPowerTier);

        governor.Update(PetActivityState.Sleeping, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(PowerTier.Sleep, governor.CurrentTier);
        Assert.Equal(PowerTier.Sleep, platform.CurrentPowerTier);

        Assert.Equal([PowerTier.Active, PowerTier.Idle, PowerTier.Sleep], platform.AppliedPowerTiers);
    }

    [Fact]
    public void Update_WhenFullscreenAppActive_ForcesSleepBackoffEvenWhenPetActive()
    {
        var platform = new FakeDesktopPlatform();
        var governor = new PowerGovernor(platform);

        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(PowerTier.Active, platform.CurrentPowerTier);

        governor.Update(PetActivityState.Active, isFullscreenAppActive: true, isSessionLocked: false);
        Assert.Equal(PowerTier.Sleep, governor.CurrentTier);
        Assert.Equal(PowerTier.Sleep, platform.CurrentPowerTier);

        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(PowerTier.Active, governor.CurrentTier);
        Assert.Equal(PowerTier.Active, platform.CurrentPowerTier);
    }

    [Fact]
    public void Update_WhenSessionLocked_ForcesSleepBackoffAndRestoresOnUnlock()
    {
        var platform = new FakeDesktopPlatform();
        var governor = new PowerGovernor(platform);

        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: true);
        Assert.Equal(PowerTier.Sleep, governor.CurrentTier);
        Assert.Equal(PowerTier.Sleep, platform.CurrentPowerTier);

        governor.Update(PetActivityState.Idle, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(PowerTier.Idle, governor.CurrentTier);
        Assert.Equal(PowerTier.Idle, platform.CurrentPowerTier);
    }

    [Fact]
    public void Update_DoesNotApplyRedundantTierChanges()
    {
        var platform = new FakeDesktopPlatform();
        var governor = new PowerGovernor(platform);
        platform.ResetCallCounts();

        // Platform starts at Idle; evaluating Idle again should make zero ApplyPowerTier calls.
        governor.Update(PetActivityState.Idle, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(0, platform.ApplyPowerTierCallCount);

        // Transition to Active -> 1 call; repeated Active -> still 1 call.
        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: false);
        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: false);
        governor.Update(PetActivityState.Active, isFullscreenAppActive: false, isSessionLocked: false);
        Assert.Equal(1, platform.ApplyPowerTierCallCount);
    }

    [Fact]
    public void Update_WithDesktopSnapshotService_AutomaticallyBacksOffOnFullscreenEvent()
    {
        var platform = new FakeDesktopPlatform();
        using var snapshots = new DesktopSnapshotService(platform);
        var governor = new PowerGovernor(platform);

        governor.Update(PetActivityState.Active, snapshots.CurrentSnapshot);
        Assert.Equal(PowerTier.Active, platform.CurrentPowerTier);

        platform.SetFullscreenAppActive(true);
        governor.Update(PetActivityState.Active, snapshots.CurrentSnapshot);
        Assert.Equal(PowerTier.Sleep, platform.CurrentPowerTier);

        platform.SetFullscreenAppActive(false);
        governor.Update(PetActivityState.Idle, snapshots.CurrentSnapshot);
        Assert.Equal(PowerTier.Idle, platform.CurrentPowerTier);
    }
}
