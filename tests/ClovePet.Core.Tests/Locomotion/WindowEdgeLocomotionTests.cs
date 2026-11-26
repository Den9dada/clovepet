using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Locomotion;
using ClovePet.Core.Perception;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;
using ClovePet.Core.Tests.Fakes;
using Xunit;

namespace ClovePet.Core.Tests.Locomotion;

public sealed class WindowEdgeLocomotionTests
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
    public void ClimbWall_LatchesOntoLeftAndRightEdges_ClimbsUpOntoWindowTop_AndClimbsDownIntoFall()
    {
        var platform = new FakeDesktopPlatform();
        // Window spans X=[400, 900], Y=[300, 700]
        var window = MakeWindow(0x7001, new IntRect(400, 300, 500, 400), "Browser");
        platform.SetWindows([window]);

        using var snapshotService = new DesktopSnapshotService(platform);

        // 1. Latch onto left vertical edge near X=390, Y=550 and climb UP onto WindowTop
        var engine = new PetLocomotionEngine(new IntPoint(390, 550));
        Assert.True(engine.StartClimbWall(snapshotService.CurrentSnapshot, verticalDirection: -1.0));
        Assert.Equal(LocomotionState.ClimbWall, engine.State);
        Assert.Equal(SurfaceSupportKind.WindowLeftEdge, engine.CurrentSupport?.Kind);
        Assert.Equal((nint)0x7001, engine.AttachedWindowHandle);
        Assert.Equal(400, engine.AnchorPosition.X);
        Assert.Equal(AvatarPose.ClimbWall, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(AvatarFacing.Right, engine.CurrentAvatarIntent.Facing);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);

        // Climb 250px at default 100 px/s -> reaches Y=300 in 2.5s and climbs onto WindowTop
        StepFor(engine, snapshotService, 2.7);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(SurfaceSupportKind.WindowTop, engine.CurrentSupport?.Kind);
        Assert.Equal(300, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x7001, engine.AttachedWindowHandle);

        // 2. Latch onto right vertical edge near X=910, Y=620 and climb DOWN off the bottom edge into Fall
        engine.TeleportTo(new IntPoint(910, 620));
        Assert.True(engine.StartClimbWall(snapshotService.CurrentSnapshot, verticalDirection: 1.0));
        Assert.Equal(LocomotionState.ClimbWall, engine.State);
        Assert.Equal(SurfaceSupportKind.WindowRightEdge, engine.CurrentSupport?.Kind);
        Assert.Equal(900, engine.AnchorPosition.X);
        Assert.Equal(AvatarFacing.Left, engine.CurrentAvatarIntent.Facing);

        // Climb down 80px to Y=700 -> detaches into Fall
        StepFor(engine, snapshotService, 0.9);
        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);

        // Continues falling to monitor work-area floor (Y=1040)
        StepFor(engine, snapshotService, 1.5);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
    }

    [Fact]
    public void HangAndClimb_TrackWindowDragAndResizeViaTargetedSingleWindowSyncWithoutDrift()
    {
        var platform = new FakeDesktopPlatform();
        // Window spans X=[300, 700], Y=[200, 600]
        var window = MakeWindow(0x7002, new IntRect(300, 200, 400, 400), "Editor");
        var otherWindow = MakeWindow(0x7099, new IntRect(1000, 200, 300, 300), "Other", zOrder: 1);
        platform.SetWindows([window, otherWindow]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(705, 400));

        // 1. Hang on right edge (X=700, Y=400)
        Assert.True(engine.StartHang(snapshotService.CurrentSnapshot));
        Assert.Equal(LocomotionState.Hang, engine.State);
        Assert.Equal(SurfaceSupportKind.WindowRightEdge, engine.CurrentSupport?.Kind);
        Assert.Equal(700, engine.AnchorPosition.X);
        Assert.Equal(400, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x7002, engine.AttachedWindowHandle);
        Assert.Equal(AvatarPose.Hang, engine.CurrentAvatarIntent.Pose);

        StepFor(engine, snapshotService, 0.05);
        Assert.Equal((nint)0x7002, snapshotService.AttachedWindowHandle);

        platform.ResetCallCounts();

        // Drag window by (+80, +60) and widen by +120 WITHOUT emitting an OS event -> tracked via 12.5 Hz sync!
        // New bounds: Left=380, Top=260, Width=520 (Right=900), Height=400 (Bottom=660)
        platform.UpdateWindowBounds(0x7002, new IntRect(380, 260, 520, 400), emitEvent: false);
        StepFor(engine, snapshotService, 0.25);

        Assert.Equal(LocomotionState.Hang, engine.State);
        Assert.Equal(900, engine.AnchorPosition.X); // Aligned to new Right edge without drift
        Assert.Equal(460, engine.AnchorPosition.Y); // Preserved +60 vertical drag delta
        Assert.Equal((nint)0x7002, engine.AttachedWindowHandle);
        Assert.Equal(0, platform.GetSnapshotCallCount);
        Assert.True(platform.TryGetWindowBoundsCallCount > 0);
        Assert.All(platform.QueriedBoundsHandles, handle => Assert.Equal((nint)0x7002, handle));

        // 2. Hang on bottom edge (X=500, Y=660) and drag/resize horizontally & vertically
        engine.TeleportTo(new IntPoint(500, 665));
        Assert.True(engine.StartHang(snapshotService.CurrentSnapshot, 0x7002, SurfaceSupportKind.WindowBottomEdge));
        Assert.Equal(LocomotionState.Hang, engine.State);
        Assert.Equal(SurfaceSupportKind.WindowBottomEdge, engine.CurrentSupport?.Kind);
        Assert.Equal(500, engine.AnchorPosition.X);
        Assert.Equal(660, engine.AnchorPosition.Y);

        // Move window by (+40, -30) and shrink height by -50: Left=420, Top=230, Width=520, Height=350 (Bottom=580)
        platform.UpdateWindowBounds(0x7002, new IntRect(420, 230, 520, 350), emitEvent: false);
        StepFor(engine, snapshotService, 0.2);

        Assert.Equal(LocomotionState.Hang, engine.State);
        Assert.Equal(540, engine.AnchorPosition.X); // 500 + 40 drag delta
        Assert.Equal(580, engine.AnchorPosition.Y); // Aligned to new Bottom edge
    }

    [Fact]
    public void ClimbWallAndHang_WhenWindowClosesOrMinimizes_DetachImmediatelyIntoFall()
    {
        var platform = new FakeDesktopPlatform();
        var windowA = MakeWindow(0x7003, new IntRect(300, 300, 400, 300), "WindowA");
        var windowB = MakeWindow(0x7004, new IntRect(800, 300, 400, 300), "WindowB", zOrder: 1);
        platform.SetWindows([windowA, windowB]);

        using var snapshotService = new DesktopSnapshotService(platform);

        // 1. Hanging on WindowA -> WindowA is minimized -> immediate Fall to work area
        var engine = new PetLocomotionEngine(new IntPoint(300, 450));
        Assert.True(engine.StartHang(snapshotService.CurrentSnapshot, 0x7003, SurfaceSupportKind.WindowLeftEdge));
        StepFor(engine, snapshotService, 0.05);
        Assert.Equal((nint)0x7003, engine.AttachedWindowHandle);

        platform.UpsertWindow(windowA with { IsMinimized = true }, DesktopWindowEventKind.Minimized);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);

        // 2. Climbing on WindowB -> WindowB is destroyed -> immediate Fall and lands on work-area floor
        engine.TeleportTo(new IntPoint(800, 500));
        Assert.True(engine.StartClimbWall(snapshotService.CurrentSnapshot, verticalDirection: -1.0, 0x7004, SurfaceSupportKind.WindowLeftEdge));
        StepFor(engine, snapshotService, 0.05);
        Assert.Equal((nint)0x7004, engine.AttachedWindowHandle);

        platform.RemoveWindow(0x7004, emitEvent: true);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);

        StepFor(engine, snapshotService, 1.5);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
    }

    [Fact]
    public void Pounce_DashesTowardTargetCoordinate_SetsFacingAndLookTarget_AndLandsCleanly()
    {
        var platform = new FakeDesktopPlatform();
        // Window top spans X=[500, 800], Y=600
        var window = MakeWindow(0x7005, new IntRect(500, 600, 300, 200), "TargetWindow");
        platform.SetWindows([window]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(200, 1040));
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

        // 1. Pounce up-right onto window top at (600, 600)
        var targetOnWindow = new IntPoint(600, 600);
        Assert.True(engine.PounceTo(targetOnWindow));
        Assert.Equal(LocomotionState.Pounce, engine.State);
        Assert.Equal(AvatarPose.Pounce, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(AvatarFacing.Right, engine.CurrentAvatarIntent.Facing);
        Assert.Equal(targetOnWindow, engine.CurrentAvatarIntent.LookTarget);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);

        // Distance ~594px at 520 px/s -> arrives in ~1.15s
        StepFor(engine, snapshotService, 1.3);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(600, engine.AnchorPosition.X);
        Assert.Equal(600, engine.AnchorPosition.Y);
        Assert.Equal((nint)0x7005, engine.AttachedWindowHandle);
        Assert.Null(engine.CurrentAvatarIntent.LookTarget);

        // 2. Pounce up-left toward a midair cursor coordinate (300, 400) -> arrives, then falls to work-area floor
        var midairCursor = new IntPoint(300, 400);
        Assert.True(engine.PounceTo(midairCursor));
        Assert.Equal(LocomotionState.Pounce, engine.State);
        Assert.Equal(AvatarFacing.Left, engine.CurrentAvatarIntent.Facing);
        Assert.Equal(midairCursor, engine.CurrentAvatarIntent.LookTarget);

        // Distance ~360px at 520 px/s -> arrives in ~0.7s, then transitions into Fall
        StepFor(engine, snapshotService, 0.75);
        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal(300, engine.AnchorPosition.X);

        StepFor(engine, snapshotService, 1.5);
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
    }

    [Fact]
    public void Glide_StateSlotIsReservedForV11WithoutActivatingInV1Locomotion()
    {
        Assert.True(Enum.IsDefined(typeof(LocomotionState), LocomotionState.Glide));
        Assert.True(Enum.IsDefined(typeof(AvatarPose), AvatarPose.Glide));

        var platform = new FakeDesktopPlatform();
        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(500, 200));

        // Normal fall stays in Fall and never enters reserved Glide in V1
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.NotEqual(LocomotionState.Glide, engine.State);
    }
}
