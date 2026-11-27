using ClovePet.Core.Platform;

namespace ClovePet.Core.Power;

public enum PetActivityState
{
    Active,
    Idle,
    Sleeping,
}

public readonly record struct PowerTierProfile(PowerTier Tier, int TargetFps, bool LowProcessorUsageMode)
{
    public static PowerTierProfile Active { get; } = new(PowerTier.Active, TargetFps: 60, LowProcessorUsageMode: false);

    public static PowerTierProfile Idle { get; } = new(PowerTier.Idle, TargetFps: 12, LowProcessorUsageMode: true);

    public static PowerTierProfile Sleep { get; } = new(PowerTier.Sleep, TargetFps: 2, LowProcessorUsageMode: true);

    public static PowerTierProfile ForTier(PowerTier tier) => tier switch
    {
        PowerTier.Active => Active,
        PowerTier.Idle => Idle,
        PowerTier.Sleep => Sleep,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unsupported PowerTier."),
    };
}

/// <summary>
/// Three-tier dynamic power governor (Active 60 FPS, Idle 12 FPS, Sleep 2 FPS / paused redraw)
/// driven by Pet activity, fullscreen foreground app detection, and session lock state.
/// </summary>
public sealed class PowerGovernor
{
    private readonly IDesktopPlatform _platform;
    private PowerTier _currentTier;

    public PowerGovernor(IDesktopPlatform platform)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _currentTier = _platform.CurrentPowerTier;
    }

    public PowerTier CurrentTier => _currentTier;

    public PowerTierProfile CurrentProfile => PowerTierProfile.ForTier(_currentTier);

    public static PowerTier SelectTier(PetActivityState activityState, bool isFullscreenAppActive, bool isSessionLocked)
    {
        if (isSessionLocked || isFullscreenAppActive || activityState == PetActivityState.Sleeping)
        {
            return PowerTier.Sleep;
        }

        return activityState == PetActivityState.Active
            ? PowerTier.Active
            : PowerTier.Idle;
    }

    public PowerTier Update(PetActivityState activityState, DesktopSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Update(activityState, snapshot.IsFullscreenAppActive, snapshot.IsSessionLocked);
    }

    public PowerTier Update(PetActivityState activityState, bool isFullscreenAppActive, bool isSessionLocked)
    {
        var nextTier = SelectTier(activityState, isFullscreenAppActive, isSessionLocked);
        if (nextTier != _currentTier)
        {
            _currentTier = nextTier;
            _platform.ApplyPowerTier(nextTier);
        }

        return _currentTier;
    }
}
