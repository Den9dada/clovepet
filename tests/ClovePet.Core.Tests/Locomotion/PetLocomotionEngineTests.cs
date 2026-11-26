using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Perception;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;
using ClovePet.Core.Shell;
using ClovePet.Core.Tests.Fakes;
using ClovePet.Core.Windowing;
using Xunit;

namespace ClovePet.Core.Tests.Locomotion;

public sealed class PetLocomotionEngineTests
{
    private const double FrameDelta = 1.0 / 60.0;

    private static DesktopWindowInfo MakeWindow(
        nint handle,
        IntRect bounds,
        string title = "App",
        int zOrder = 0,
        bool isMinimized = false,
        bool isVisible = true,
        bool isCloaked = false) => new(
            Handle: handle,
            Title: title,
            ProcessName: title.ToLowerInvariant(),
            Bounds: bounds,
            ZOrder: zOrder,
            IsMinimized: isMinimized,
            IsForeground: false,
            IsElevated: false,
            IsVisible: isVisible,
            IsCloaked: isCloaked);

    private static void StepFor(PetLocomotionEngine engine, DesktopSnapshotService snapshotService, double totalSeconds)
    {
        var steps = (int)Math.Ceiling(totalSeconds / FrameDelta);
        for (var i = 0; i < steps; i++)
        {
            snapshotService.Tick(TimeSpan.FromSeconds(FrameDelta));
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
            snapshotService.AttachedWindowHandle = engine.AttachedWindowHandle != 0
                ? engine.AttachedWindowHandle
                : null;
        }
    }

    [Fact]
    public void GroundedStates_WalkRunSitLie_StayAboveTaskbarAndDriveActivityState()
    {
        var platform = new FakeDesktopPlatform();
        // Default primary monitor: Bounds (0, 0, 1920, 1080), WorkArea (0, 0, 1920, 1040) -> taskbar occupies Y=1040..1080.
        using var snapshotService = new DesktopSnapshotService(platform);
        var powerGovernor = new PowerGovernor(platform);

        var engine = PetLocomotionEngine.CreateOnPrimaryWorkArea(snapshotService.CurrentSnapshot);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);
        Assert.Equal(PetActivityState.Idle, engine.ActivityState);
        Assert.Equal(PowerTier.Idle, powerGovernor.Update(engine.ActivityState, snapshotService.CurrentSnapshot));

        // Walk right for 0.5 seconds
        var startX = engine.AnchorPosition.X;
        engine.StartWalk(AvatarFacing.Right);
        StepFor(engine, snapshotService, 0.5);

        Assert.Equal(LocomotionState.Walk, engine.State);
        Assert.True(engine.AnchorPosition.X > startX);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal(AvatarPose.Walk, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(AvatarFacing.Right, engine.CurrentAvatarIntent.Facing);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);
        Assert.Equal(PowerTier.Active, powerGovernor.Update(engine.ActivityState, snapshotService.CurrentSnapshot));

        // Run left for 0.5 seconds (faster than walk)
        var walkDistance = engine.AnchorPosition.X - startX;
        var runStartX = engine.AnchorPosition.X;
        engine.StartRun(AvatarFacing.Left);
        StepFor(engine, snapshotService, 0.5);

        var runDistance = runStartX - engine.AnchorPosition.X;
        Assert.Equal(LocomotionState.Run, engine.State);
        Assert.True(runDistance > walkDistance);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal(AvatarPose.Run, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(AvatarFacing.Left, engine.CurrentAvatarIntent.Facing);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);

        // Sit -> stops horizontal movement and returns to Idle power tier
        var sitX = engine.AnchorPosition.X;
        engine.Sit();
        StepFor(engine, snapshotService, 0.25);

        Assert.Equal(LocomotionState.Sit, engine.State);
        Assert.Equal(sitX, engine.AnchorPosition.X);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal(AvatarPose.Sit, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(PetActivityState.Idle, engine.ActivityState);
        Assert.Equal(PowerTier.Idle, powerGovernor.Update(engine.ActivityState, snapshotService.CurrentSnapshot));

        // Lie -> remains stationary above taskbar in Idle power tier
        engine.Lie();
        StepFor(engine, snapshotService, 0.25);

        Assert.Equal(LocomotionState.Lie, engine.State);
        Assert.Equal(sitX, engine.AnchorPosition.X);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal(AvatarPose.Lie, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(PetActivityState.Idle, engine.ActivityState);
        Assert.Equal(PowerTier.Idle, powerGovernor.Update(engine.ActivityState, snapshotService.CurrentSnapshot));
    }

    [Fact]
    public void Jump_LandsOnVisibleDesktopWindowTopEdgeAndSetsAttachedWindowHandle()
    {
        var platform = new FakeDesktopPlatform();
        var targetWindow = MakeWindow(0x2001, new IntRect(400, 960, 400, 300), "Editor");
        platform.SetWindows([targetWindow]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(500, 1040));
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        Assert.True(engine.Jump(verticalSpeed: -600, horizontalSpeed: 60));
        Assert.False(engine.Jump()); // Cannot double-jump while airborne
        Assert.Equal(LocomotionState.Jump, engine.State);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);

        StepFor(engine, snapshotService, 1.0);

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(960, engine.AnchorPosition.Y);
        Assert.InRange(engine.AnchorPosition.X, 400, 800);
        Assert.Equal((nint)0x2001, engine.AttachedWindowHandle);
        Assert.Equal((nint)0x2001, snapshotService.AttachedWindowHandle);
    }

    [Fact]
    public void Fall_LandsOnNearestVisibleWindowBelowAndIgnoresIneligibleWindows()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows(
        [
            MakeWindow(0x3001, new IntRect(300, 300, 500, 300), "CloakedUwp", zOrder: 0, isCloaked: true),
            MakeWindow(0x3002, new IntRect(300, 450, 500, 300), "UpperWindow", zOrder: 1),
            MakeWindow(0x3003, new IntRect(300, 700, 500, 300), "LowerWindow", zOrder: 2),
        ]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(500, 200));

        StepFor(engine, snapshotService, 1.0);

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(450, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x3002, engine.AttachedWindowHandle);
    }

    [Fact]
    public void MultiMonitor_NegativeVirtualCoordinates_TraversesSeamlesslyAndRespectsDifferentWorkAreas()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetMonitors(
        [
            new MonitorWorkArea(
                DeviceId: @"\\.\DISPLAY_LEFT",
                Bounds: new IntRect(-1920, -100, 1920, 1080),
                WorkArea: new IntRect(-1920, -100, 1920, 1040), // Bottom = 940
                DpiScale: 1.0f,
                IsPrimary: false),
            new MonitorWorkArea(
                DeviceId: @"\\.\DISPLAY_PRIMARY",
                Bounds: new IntRect(0, 0, 1920, 1080),
                WorkArea: new IntRect(0, 0, 1920, 1040), // Bottom = 1040
                DpiScale: 1.0f,
                IsPrimary: true),
            new MonitorWorkArea(
                DeviceId: @"\\.\DISPLAY_RIGHT",
                Bounds: new IntRect(1920, 0, 1920, 1080),
                WorkArea: new IntRect(1920, 0, 1920, 1080), // Bottom = 1080 (no taskbar)
                DpiScale: 1.0f,
                IsPrimary: false),
        ]);

        using var snapshotService = new DesktopSnapshotService(platform);

        // 1. Cross from Primary (X=50, Y=1040) into Left monitor negative coordinates (Bottom=940)
        var engine = new PetLocomotionEngine(new IntPoint(50, 1040));
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        engine.StartRun(AvatarFacing.Left);
        StepFor(engine, snapshotService, 0.5);

        Assert.True(engine.AnchorPosition.X < 0);
        Assert.Equal(940, engine.AnchorPosition.Y);
        Assert.Equal(@"\\.\DISPLAY_LEFT", engine.CurrentSupport?.MonitorDeviceId);

        // 2. Cross from Primary (X=1880, Y=1040) into Right monitor lower work area (Bottom=1080) -> falls cleanly
        engine.TeleportTo(new IntPoint(1880, 1040));
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        engine.StartRun(AvatarFacing.Right);
        StepFor(engine, snapshotService, 1.0);

        Assert.True(engine.AnchorPosition.X > 1920);
        Assert.Equal(1080, engine.AnchorPosition.Y);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(@"\\.\DISPLAY_RIGHT", engine.CurrentSupport?.MonitorDeviceId);
    }

    [Fact]
    public void StandingOnWindow_WhenMinimizedOrClosed_FallsToNextAvailableSurface()
    {
        var platform = new FakeDesktopPlatform();
        var upper = MakeWindow(0x4001, new IntRect(300, 400, 400, 200), "Upper", zOrder: 0);
        var lower = MakeWindow(0x4002, new IntRect(200, 700, 600, 200), "Lower", zOrder: 1);
        platform.SetWindows([upper, lower]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(500, 400));
        StepFor(engine, snapshotService, 0.05);

        Assert.Equal((nint)0x4001, engine.AttachedWindowHandle);
        Assert.Equal(400, engine.AnchorPosition.Y);

        // Minimize upper window -> immediately transitions to Fall, then lands on lower window
        platform.UpsertWindow(upper with { IsMinimized = true }, DesktopWindowEventKind.Minimized);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);

        StepFor(engine, snapshotService, 1.0);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(700, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x4002, engine.AttachedWindowHandle);

        // Destroy lower window -> immediately transitions to Fall, then lands on work area floor
        platform.RemoveWindow(0x4002, emitEvent: true);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);

        StepFor(engine, snapshotService, 1.0);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);
    }

    [Fact]
    public void StandingOnWindow_HorizontalDragCarriesGroundedPetSmoothlyWithoutFalling()
    {
        var platform = new FakeDesktopPlatform();
        var window = MakeWindow(0x5001, new IntRect(300, 500, 400, 200), "Draggable");
        platform.SetWindows([window]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(500, 500));
        StepFor(engine, snapshotService, 0.05);

        Assert.Equal((nint)0x5001, engine.AttachedWindowHandle);
        Assert.Equal((nint)0x5001, snapshotService.AttachedWindowHandle);

        // Drag window both horizontally (+50) and vertically (+40) without emitting an event -> tracked via 12.5 Hz sync.
        platform.UpdateWindowBounds(0x5001, new IntRect(350, 540, 400, 200), emitEvent: false);
        StepFor(engine, snapshotService, 0.15);

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(550, engine.AnchorPosition.X);
        Assert.Equal(540, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x5001, engine.AttachedWindowHandle);

        // Drag window far to the right (+550) -> Pet rides along smoothly instead of dropping!
        platform.UpdateWindowBounds(0x5001, new IntRect(900, 540, 400, 200), emitEvent: true);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1100, engine.AnchorPosition.X);
        Assert.Equal(540, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x5001, engine.AttachedWindowHandle);

        // Drag window horizontally while shrinking width so Pet's shifted X clamps inside [Left, Right].
        platform.UpdateWindowBounds(0x5001, new IntRect(1000, 540, 120, 200), emitEvent: true);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.InRange(engine.AnchorPosition.X, 1000, 1120);
        Assert.Equal((nint)0x5001, engine.AttachedWindowHandle);
    }

    [Fact]
    public void WalkingOffWindowEdge_TransitionsToFallAndLandsOnWorkArea()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows([MakeWindow(0x6001, new IntRect(200, 600, 400, 200), "Shelf")]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(580, 600));
        StepFor(engine, snapshotService, 0.05);

        Assert.Equal((nint)0x6001, engine.AttachedWindowHandle);

        engine.StartWalk(AvatarFacing.Right);
        StepFor(engine, snapshotService, 0.3);
        Assert.Equal(LocomotionState.Fall, engine.State);

        StepFor(engine, snapshotService, 1.5);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);
    }

    [Fact]
    public void Integration_WithPetShellHostAndPowerGovernor_UpdatesWindowPositionAndPowerTiers()
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(
            new PixelAlphaMask(256, 256, new bool[256 * 256]),
            TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor,
            pixelScale: 1);

        using var shellHost = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);
        Assert.True(shellHost.TryStart());

        using var snapshotService = new DesktopSnapshotService(platform);
        var powerGovernor = new PowerGovernor(platform);
        var engine = new PetLocomotionEngine(shellHost.CurrentAnchorWorldPosition);

        var initialWindowBounds = platform.GetPetWindowBounds();
        engine.StartWalk(AvatarFacing.Right);

        for (var i = 0; i < 30; i++)
        {
            snapshotService.Tick(TimeSpan.FromSeconds(FrameDelta));
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
            snapshotService.AttachedWindowHandle = engine.AttachedWindowHandle != 0
                ? engine.AttachedWindowHandle
                : null;

            if (shellHost.CurrentAnchorWorldPosition != engine.AnchorPosition)
            {
                shellHost.MoveAnchorTo(engine.AnchorPosition);
            }

            shellHost.DispatchIntent(engine.CurrentAvatarIntent);
            powerGovernor.Update(engine.ActivityState, snapshotService.CurrentSnapshot);
        }

        Assert.True(platform.GetPetWindowBounds().X > initialWindowBounds.X);
        Assert.Equal(initialWindowBounds.Y, platform.GetPetWindowBounds().Y);
        Assert.Equal(AvatarPose.Walk, avatar.CurrentIntent.Pose);
        Assert.Equal(PowerTier.Active, platform.CurrentPowerTier);

        // Settle to Idle -> power tier returns to Idle and window stops moving
        engine.SetIdle();
        var settledBoundsCalls = platform.SetPetWindowBoundsCallCount;

        for (var i = 0; i < 10; i++)
        {
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
            if (shellHost.CurrentAnchorWorldPosition != engine.AnchorPosition)
            {
                shellHost.MoveAnchorTo(engine.AnchorPosition);
            }

            shellHost.DispatchIntent(engine.CurrentAvatarIntent);
            powerGovernor.Update(engine.ActivityState, snapshotService.CurrentSnapshot);
        }

        Assert.Equal(settledBoundsCalls, platform.SetPetWindowBoundsCallCount);
        Assert.Equal(AvatarPose.Idle, avatar.CurrentIntent.Pose);
        Assert.Equal(PowerTier.Idle, platform.CurrentPowerTier);
    }
}
