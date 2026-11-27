using ClovePet.Core.Brain;
using ClovePet.Core.Domain;
using ClovePet.Core.Geometry;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Platform;
using ClovePet.Core.Skills;
using Xunit;

namespace ClovePet.Core.Tests.Brain;

public sealed class RoamingPetBrainTests
{
    private static readonly MonitorWorkArea PrimaryMonitor = new(
        DeviceId: @"\\.\DISPLAY1",
        Bounds: new IntRect(0, 0, 1920, 1080),
        WorkArea: new IntRect(0, 0, 1920, 1040),
        DpiScale: 1.0f,
        IsPrimary: true);

    [Theory]
    [InlineData(AutonomyMode.Focus, false, false, false)]
    [InlineData(AutonomyMode.Free, true, false, false)]
    [InlineData(AutonomyMode.Free, false, true, false)]
    [InlineData(AutonomyMode.Free, false, false, true)]
    public async Task DecideAsync_InFocusFullscreenOrSessionLock_AlwaysReturnsRestOrSleep(
        AutonomyMode mode,
        bool isFullscreenBackoff,
        bool isFullscreenAppActive,
        bool isSessionLocked)
    {
        var brain = new RoamingPetBrain(() => 0.1);
        var snapshot = new DesktopSnapshot(
            Monitors: [PrimaryMonitor],
            Windows:
            [
                new DesktopWindowInfo(101, "Notes", "notepad", new IntRect(300, 200, 500, 400), 1, false, false, false)
            ],
            IsFullscreenAppActive: isFullscreenAppActive,
            IsSessionLocked: isSessionLocked,
            CapturedAtUtc: DateTimeOffset.UtcNow);

        var context = new BrainContext(
            DesktopSnapshot: snapshot,
            VitalityState: VitalityState.Create(95, 90, 90),
            CurrentTime: DateTimeOffset.UtcNow,
            AutonomyMode: mode,
            LocomotionState: LocomotionState.Idle,
            PetAnchor: new IntPoint(960, 1040),
            AvailableSkills: Array.Empty<SkillDescriptor>(),
            IsFullscreenBackoff: isFullscreenBackoff);

        var intent = await brain.DecideAsync(context);

        Assert.Equal(BrainIntentKind.RestOrSleep, intent.Kind);
    }

    [Fact]
    public async Task DecideAsync_InQuietMode_OnlyStaysIdleOrRestsAndNeverClimbsWindows()
    {
        var rolls = new[] { 0.0, 0.1, 0.25, 0.5, 0.75, 0.99 };
        var snapshot = new DesktopSnapshot(
            Monitors: [PrimaryMonitor],
            Windows:
            [
                new DesktopWindowInfo(101, "Editor", "code", new IntRect(200, 150, 700, 500), 0, false, true, false),
                new DesktopWindowInfo(202, "Docs", "msedge", new IntRect(1000, 200, 600, 450), 1, false, false, false),
            ],
            IsFullscreenAppActive: false,
            IsSessionLocked: false,
            CapturedAtUtc: DateTimeOffset.UtcNow);

        foreach (var roll in rolls)
        {
            var brain = new RoamingPetBrain(() => roll);

            var energeticContext = new BrainContext(
                DesktopSnapshot: snapshot,
                VitalityState: VitalityState.Create(90, 90, 90),
                CurrentTime: DateTimeOffset.UtcNow,
                AutonomyMode: AutonomyMode.Quiet,
                LocomotionState: LocomotionState.Idle,
                PetAnchor: new IntPoint(1800, 1040),
                AvailableSkills: Array.Empty<SkillDescriptor>(),
                IsFullscreenBackoff: false);

            var energeticIntent = await brain.DecideAsync(energeticContext);
            Assert.True(
                energeticIntent.Kind is BrainIntentKind.StayIdle or BrainIntentKind.RestOrSleep,
                $"Unexpected Quiet mode intent {energeticIntent.Kind} for roll {roll}");
            Assert.Null(energeticIntent.TargetWindowHandle);

            var tiredContext = energeticContext with { VitalityState = VitalityState.Create(20, 80, 70) };
            var tiredIntent = await brain.DecideAsync(tiredContext);
            Assert.Equal(BrainIntentKind.RestOrSleep, tiredIntent.Kind);
        }
    }

    [Fact]
    public async Task DecideAsync_InQuietMode_WalksToCornerWhenAwayThenStaysIdleInCorner()
    {
        var snapshot = new DesktopSnapshot(
            Monitors: [PrimaryMonitor],
            Windows:
            [
                new DesktopWindowInfo(202, "Docs", "msedge", new IntRect(1000, 200, 600, 450), 1, false, false, false),
            ],
            IsFullscreenAppActive: false,
            IsSessionLocked: false,
            CapturedAtUtc: DateTimeOffset.UtcNow);

        var brain = new RoamingPetBrain(() => 0.1);

        // Pet is away from the bottom-right corner -> walks quietly to the corner and never climbs windows.
        var awayContext = new BrainContext(
            DesktopSnapshot: snapshot,
            VitalityState: VitalityState.Create(90, 90, 90),
            CurrentTime: DateTimeOffset.UtcNow,
            AutonomyMode: AutonomyMode.Quiet,
            LocomotionState: LocomotionState.Idle,
            PetAnchor: new IntPoint(500, 1040),
            AvailableSkills: Array.Empty<SkillDescriptor>(),
            IsFullscreenBackoff: false);

        var walkIntent = await brain.DecideAsync(awayContext);
        Assert.Equal(BrainIntentKind.WalkTo, walkIntent.Kind);
        Assert.NotNull(walkIntent.TargetPoint);
        Assert.InRange(walkIntent.TargetPoint!.Value.X, PrimaryMonitor.WorkArea.Right - 96, PrimaryMonitor.WorkArea.Right);
        Assert.Equal(PrimaryMonitor.WorkArea.Bottom, walkIntent.TargetPoint.Value.Y);
        Assert.Null(walkIntent.TargetWindowHandle);

        // Once arrived at the corner -> stays idle (never walks away or climbs windows).
        var cornerContext = awayContext with { PetAnchor = walkIntent.TargetPoint.Value };
        var cornerIntent = await brain.DecideAsync(cornerContext);
        Assert.Equal(BrainIntentKind.StayIdle, cornerIntent.Kind);
        Assert.Null(cornerIntent.TargetWindowHandle);
    }

    [Fact]
    public async Task DecideAsync_InFreeMode_ClimbsOnlyNonFocusedEligibleWindows()
    {
        var focusedWindow = new DesktopWindowInfo(100, "Focused App", "app", new IntRect(100, 100, 600, 400), 0, false, IsForeground: true, false);
        var nonFocusedWindow = new DesktopWindowInfo(200, "Background Notes", "notepad", new IntRect(900, 200, 500, 400), 1, false, IsForeground: false, false);

        var snapshotWithBoth = new DesktopSnapshot(
            Monitors: [PrimaryMonitor],
            Windows: [focusedWindow, nonFocusedWindow],
            IsFullscreenAppActive: false,
            IsSessionLocked: false,
            CapturedAtUtc: DateTimeOffset.UtcNow);

        // Low roll triggers climb branch when energetic in Free mode.
        var climbBrain = new RoamingPetBrain(() => 0.05);
        var contextWithBoth = new BrainContext(
            DesktopSnapshot: snapshotWithBoth,
            VitalityState: VitalityState.Create(95, 90, 90),
            CurrentTime: DateTimeOffset.UtcNow,
            AutonomyMode: AutonomyMode.Free,
            LocomotionState: LocomotionState.Idle,
            PetAnchor: new IntPoint(960, 1040),
            AvailableSkills:
            [
                new SkillDescriptor("file.delete", "Recycle", "Deletes file", SkillCategory.File, DefaultEnabled: true, RequiresUserConfirmation: true)
            ],
            IsFullscreenBackoff: false);

        var climbIntent = await climbBrain.DecideAsync(contextWithBoth);

        Assert.Equal(BrainIntentKind.ClimbWindow, climbIntent.Kind);
        Assert.Equal((nint)200, climbIntent.TargetWindowHandle);

        // When ONLY a focused window exists, RoamingPetBrain must never climb it.
        var snapshotFocusedOnly = snapshotWithBoth with { Windows = [focusedWindow] };
        var focusedOnlyContext = contextWithBoth with { DesktopSnapshot = snapshotFocusedOnly };
        var focusedOnlyIntent = await climbBrain.DecideAsync(focusedOnlyContext);

        Assert.NotEqual(BrainIntentKind.ClimbWindow, focusedOnlyIntent.Kind);
        Assert.NotEqual(BrainIntentKind.InvokeSkill, focusedOnlyIntent.Kind);
    }

    [Fact]
    public async Task DecideAsync_InFreeMode_RespectsLowEnergyWeightingAndWorkAreaBounds()
    {
        var snapshot = new DesktopSnapshot(
            Monitors: [PrimaryMonitor],
            Windows: Array.Empty<DesktopWindowInfo>(),
            IsFullscreenAppActive: false,
            IsSessionLocked: false,
            CapturedAtUtc: DateTimeOffset.UtcNow);

        // Low energy biases heavily toward RestOrSleep.
        var tiredBrain = new RoamingPetBrain(() => 0.5);
        var tiredContext = new BrainContext(
            DesktopSnapshot: snapshot,
            VitalityState: VitalityState.Create(15, 80, 75),
            CurrentTime: DateTimeOffset.UtcNow,
            AutonomyMode: AutonomyMode.Free,
            LocomotionState: LocomotionState.Idle,
            PetAnchor: new IntPoint(960, 1040),
            AvailableSkills: Array.Empty<SkillDescriptor>(),
            IsFullscreenBackoff: false);

        var tiredIntent = await tiredBrain.DecideAsync(tiredContext);
        Assert.Equal(BrainIntentKind.RestOrSleep, tiredIntent.Kind);

        // Energetic roam chooses WalkTo inside primary WorkArea and never invokes Skills.
        var sequence = new Queue<double>([0.3, 0.5]);
        var roamBrain = new RoamingPetBrain(() => sequence.Count > 0 ? sequence.Dequeue() : 0.5);
        var energeticContext = tiredContext with { VitalityState = VitalityState.Create(90, 90, 90) };

        var roamIntent = await roamBrain.DecideAsync(energeticContext);
        Assert.Equal(BrainIntentKind.WalkTo, roamIntent.Kind);
        Assert.NotNull(roamIntent.TargetPoint);
        Assert.InRange(roamIntent.TargetPoint!.Value.X, PrimaryMonitor.WorkArea.Left, PrimaryMonitor.WorkArea.Right);
        Assert.Equal(PrimaryMonitor.WorkArea.Bottom, roamIntent.TargetPoint.Value.Y);
    }
}
