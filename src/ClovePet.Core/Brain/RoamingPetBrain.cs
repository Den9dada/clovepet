using ClovePet.Core.Avatar;
using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Perception;
using ClovePet.Core.Platform;

namespace ClovePet.Core.Brain;

/// <summary>
/// Minimal autonomous roaming Brain respecting <see cref="AutonomyMode"/>,
/// <see cref="VitalityState"/>, and fullscreen backoff without ever modifying user files or windows.
/// </summary>
public sealed class RoamingPetBrain : IPetBrain
{
    private const int WorkAreaHorizontalMargin = 64;
    private const int QuietCornerTolerancePx = 96;
    private const int MinClimbableWindowWidth = 80;
    private const int MinClimbableWindowHeight = 60;

    private readonly Func<double> _nextUnitDouble;

    public RoamingPetBrain(Func<double>? nextUnitDouble = null)
    {
        _nextUnitDouble = nextUnitDouble ?? (() => Random.Shared.NextDouble());
    }

    public ValueTask<BrainIntent> DecideAsync(BrainContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        // Focus mode, fullscreen backoff, or locked session -> always rest/sleep.
        if (context.AutonomyMode == AutonomyMode.Focus
            || context.IsFullscreenBackoff
            || context.DesktopSnapshot.IsFullscreenAppActive
            || context.DesktopSnapshot.IsSessionLocked)
        {
            return ValueTask.FromResult(BrainIntent.RestOrSleep(AvatarExpression.Sleepy));
        }

        // Quiet mode -> walk quietly to the designated screen corner if away, then stay idle/rest; never climb windows.
        if (context.AutonomyMode == AutonomyMode.Quiet)
        {
            if (TryGetQuietCorner(context.DesktopSnapshot, out var cornerPoint)
                && Math.Abs(context.PetAnchor.X - cornerPoint.X) > QuietCornerTolerancePx)
            {
                return ValueTask.FromResult(BrainIntent.WalkTo(cornerPoint, AvatarExpression.Neutral));
            }

            var quietIntent = context.VitalityState.Energy < 35.0
                ? BrainIntent.RestOrSleep(AvatarExpression.Sleepy)
                : BrainIntent.StayIdle(AvatarExpression.Neutral);
            return ValueTask.FromResult(quietIntent);
        }

        // Free mode -> roam work area, rest weighted by low Energy, or climb eligible non-focused windows.
        var energy = context.VitalityState.Energy;
        var roll = Math.Clamp(_nextUnitDouble(), 0.0, 0.999999);

        if (energy < 25.0)
        {
            return ValueTask.FromResult(roll < 0.75
                ? BrainIntent.RestOrSleep(AvatarExpression.Sleepy)
                : BrainIntent.StayIdle(AvatarExpression.Sleepy));
        }

        var climbCandidates = GetEligibleNonFocusedWindows(context.DesktopSnapshot);

        if (energy < 50.0)
        {
            if (climbCandidates.Count > 0 && roll < 0.15)
            {
                return ValueTask.FromResult(BrainIntent.ClimbWindow(PickWindow(climbCandidates).Handle));
            }

            if (roll < 0.50)
            {
                return ValueTask.FromResult(CreateWorkAreaWalkIntent(context));
            }

            return ValueTask.FromResult(roll < 0.80
                ? BrainIntent.RestOrSleep(AvatarExpression.Sleepy)
                : BrainIntent.StayIdle(AvatarExpression.Neutral));
        }

        // Energetic Free mode.
        if (climbCandidates.Count > 0 && roll < 0.30)
        {
            return ValueTask.FromResult(BrainIntent.ClimbWindow(PickWindow(climbCandidates).Handle));
        }

        if (roll < 0.75)
        {
            return ValueTask.FromResult(CreateWorkAreaWalkIntent(context));
        }

        if (roll < 0.90)
        {
            return ValueTask.FromResult(BrainIntent.StayIdle(AvatarExpression.Happy));
        }

        return ValueTask.FromResult(BrainIntent.RestOrSleep(AvatarExpression.Sleepy));
    }

    private static List<DesktopWindowInfo> GetEligibleNonFocusedWindows(DesktopSnapshot snapshot)
    {
        var eligible = new List<DesktopWindowInfo>();
        foreach (var window in snapshot.Windows)
        {
            if (!window.IsForeground
                && DesktopSnapshotService.IsEligibleWindow(window)
                && window.Bounds.Width >= MinClimbableWindowWidth
                && window.Bounds.Height >= MinClimbableWindowHeight)
            {
                eligible.Add(window);
            }
        }

        return eligible;
    }

    private DesktopWindowInfo PickWindow(List<DesktopWindowInfo> candidates)
    {
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var index = Math.Clamp((int)(Math.Clamp(_nextUnitDouble(), 0.0, 0.999999) * candidates.Count), 0, candidates.Count - 1);
        return candidates[index];
    }

    private BrainIntent CreateWorkAreaWalkIntent(BrainContext context)
    {
        var primary = context.DesktopSnapshot.Monitors.FirstOrDefault(static m => m.IsPrimary)
            ?? context.DesktopSnapshot.Monitors.FirstOrDefault();

        if (primary is null)
        {
            return BrainIntent.StayIdle(AvatarExpression.Neutral);
        }

        var workArea = primary.WorkArea;
        var minX = workArea.Left + Math.Min(WorkAreaHorizontalMargin, workArea.Width / 4);
        var maxX = workArea.Right - Math.Min(WorkAreaHorizontalMargin, workArea.Width / 4);
        if (maxX <= minX)
        {
            return BrainIntent.StayIdle(AvatarExpression.Neutral);
        }

        var fraction = Math.Clamp(_nextUnitDouble(), 0.0, 1.0);
        var targetX = (int)Math.Round(minX + (fraction * (maxX - minX)));
        return BrainIntent.WalkTo(new IntPoint(targetX, workArea.Bottom));
    }

    private static bool TryGetQuietCorner(DesktopSnapshot snapshot, out IntPoint cornerPoint)
    {
        var primary = snapshot.Monitors.FirstOrDefault(static m => m.IsPrimary)
            ?? snapshot.Monitors.FirstOrDefault();

        if (primary is null)
        {
            cornerPoint = default;
            return false;
        }

        var workArea = primary.WorkArea;
        var margin = Math.Min(WorkAreaHorizontalMargin, workArea.Width / 4);
        var cornerX = Math.Max(workArea.Left, workArea.Right - margin);
        cornerPoint = new IntPoint(cornerX, workArea.Bottom);
        return true;
    }
}
