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

public sealed class MouseGrabThrowTests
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

    private static PixelAlphaMask CreateCenteredSpriteMask()
    {
        var opaque = new bool[256 * 256];
        for (var y = 176; y < 240; y++)
        {
            for (var x = 96; x < 160; x++)
            {
                opaque[(y * 256) + x] = true;
            }
        }

        return new PixelAlphaMask(256, 256, opaque);
    }

    [Fact]
    public void BeginGrabAndUpdateGrab_CapturesOpaquePet_DetachesFromWindow_AndFollowsCursorWithoutAnchorDrift()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows([MakeWindow(0x7001, new IntRect(700, 600, 500, 300), "Editor")]);

        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor,
            pixelScale: 1);
        using var shellHost = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);
        Assert.True(shellHost.TryStart());

        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(960, 600));
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        shellHost.MoveAnchorTo(engine.AnchorPosition);

        Assert.Equal((nint)0x7001, engine.AttachedWindowHandle);

        // Transparent corner is not on Pet; torso 30px above bottom-center anchor is on Pet.
        var transparentPoint = new IntPoint(840, 370);
        var grabPoint = new IntPoint(960, 570);
        Assert.False(shellHost.IsPointOnPet(transparentPoint));
        Assert.True(shellHost.IsPointOnPet(grabPoint));

        // Begin grab at torso (offset = (0, +30) from cursor to anchor)
        engine.BeginGrab(grabPoint, timestampSeconds: 1.0);

        Assert.Equal(LocomotionState.Grabbed, engine.State);
        Assert.Equal((nint)0, engine.AttachedWindowHandle);
        Assert.Equal(new IntPoint(960, 600), engine.AnchorPosition);
        Assert.Equal(AvatarPose.Grabbed, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);

        // Move cursor smoothly across several updates and step simulation; anchor must track cursor + (0, 30) with zero drift.
        engine.UpdateGrab(new IntPoint(1010, 520), timestampSeconds: 1.0 + FrameDelta);
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        Assert.Equal(new IntPoint(1010, 550), engine.AnchorPosition);
        Assert.Equal(LocomotionState.Grabbed, engine.State);

        engine.UpdateGrab(new IntPoint(1100, 480), timestampSeconds: 1.0 + (2 * FrameDelta));
        engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        Assert.Equal(new IntPoint(1100, 510), engine.AnchorPosition);
        Assert.Equal(LocomotionState.Grabbed, engine.State);
    }

    [Fact]
    public void UpdateGrab_ProducesClampedDanglingSwayThatDecaysWhenHeldStill()
    {
        var platform = new FakeDesktopPlatform();
        using var snapshotService = new DesktopSnapshotService(platform);
        var config = new LocomotionConfig(MaxDangleSwayDegrees: 30.0);
        var engine = new PetLocomotionEngine(new IntPoint(500, 500), config);

        engine.BeginGrab(new IntPoint(500, 470), timestampSeconds: 0.0);
        Assert.Equal(0.0, engine.DangleSwayDegrees);
        Assert.Equal(0.0, engine.CurrentAvatarIntent.SwayDegrees);

        // Drag rapidly to the right -> positive sway (body lags left around top pivot), clamped to MaxDangleSwayDegrees.
        for (var i = 1; i <= 5; i++)
        {
            var t = i * FrameDelta;
            engine.UpdateGrab(new IntPoint(500 + (i * 40), 470), timestampSeconds: t);
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        }

        var rightSway = engine.DangleSwayDegrees;
        Assert.True(rightSway > 1.0, $"Expected positive sway when dragging right, got {rightSway}");
        Assert.InRange(rightSway, -30.0, 30.0);
        Assert.Equal(rightSway, engine.CurrentAvatarIntent.SwayDegrees);

        // Hold stationary and step -> sway smoothly decays back near zero.
        for (var i = 0; i < 90; i++)
        {
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        }

        Assert.InRange(Math.Abs(engine.DangleSwayDegrees), 0.0, 1.0);
    }

    [Fact]
    public void ReleaseGrab_WhenStationary_TransitionsGentlyToFallAndLandsOnWorkArea()
    {
        var platform = new FakeDesktopPlatform();
        using var snapshotService = new DesktopSnapshotService(platform);
        var engine = new PetLocomotionEngine(new IntPoint(600, 1040));

        engine.BeginGrab(new IntPoint(600, 1010), timestampSeconds: 1.0);
        engine.UpdateGrab(new IntPoint(600, 500), timestampSeconds: 1.05);
        // Hold still for 0.3s (> rolling window) before releasing.
        engine.UpdateGrab(new IntPoint(600, 500), timestampSeconds: 1.35);

        engine.ReleaseGrab(timestampSeconds: 1.35);

        Assert.Equal(LocomotionState.Fall, engine.State);
        Assert.Equal(0.0, engine.DangleSwayDegrees);
        Assert.Equal(0.0, engine.VelocityX);

        for (var i = 0; i < 120; i++)
        {
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        }

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(1040, engine.AnchorPosition.Y);
        Assert.Equal(600, engine.AnchorPosition.X);
    }

    [Fact]
    public void ReleaseGrab_WithFastFlick_ClampsVelocity_AppliesBallisticArcWithDrag_AndLandsOnFirstVisibleWindowTop()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows(
        [
            MakeWindow(0x8001, new IntRect(700, 480, 700, 300), "CloakedOverlay", zOrder: 0, isCloaked: true),
            MakeWindow(0x8002, new IntRect(700, 620, 700, 300), "TargetWindow", zOrder: 1),
        ]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var config = new LocomotionConfig(MaxThrowSpeed: 1000.0, ThrowAirDrag: 0.5);
        var engine = new PetLocomotionEngine(new IntPoint(400, 600), config);

        // Extreme upward-right flick (~6000 px/s) -> must clamp to MaxThrowSpeed = 1000 px/s while preserving direction.
        engine.BeginGrab(new IntPoint(400, 570), timestampSeconds: 0.0);
        engine.UpdateGrab(new IntPoint(480, 510), timestampSeconds: 0.02);
        engine.UpdateGrab(new IntPoint(560, 450), timestampSeconds: 0.04);
        engine.ReleaseGrab(timestampSeconds: 0.04);

        Assert.Equal(LocomotionState.Thrown, engine.State);
        Assert.Equal(AvatarPose.Thrown, engine.CurrentAvatarIntent.Pose);
        Assert.Equal(PetActivityState.Active, engine.ActivityState);

        var initialSpeed = Math.Sqrt((engine.VelocityX * engine.VelocityX) + (engine.VelocityY * engine.VelocityY));
        Assert.InRange(initialSpeed, 999.0, 1001.0);
        Assert.True(engine.VelocityX > 0);
        Assert.True(engine.VelocityY < 0);

        // Step a few frames while rising -> stays Thrown, horizontal speed decays via air drag, Y rises then arcs down.
        var initialVx = engine.VelocityX;
        engine.Step(FrameDelta * 5, snapshotService.CurrentSnapshot);
        Assert.Equal(LocomotionState.Thrown, engine.State);
        Assert.True(engine.VelocityX < initialVx, $"Expected air drag to reduce horizontal speed from {initialVx}, got {engine.VelocityX}");

        // Continue stepping until landing on TargetWindow top (Y=620, ignoring CloakedOverlay at Y=480).
        for (var i = 0; i < 180 && engine.State != LocomotionState.Idle; i++)
        {
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);
        }

        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(620, engine.AnchorPosition.Y);
        Assert.InRange(engine.AnchorPosition.X, 700, 1400);
        Assert.Equal((nint)0x8002, engine.AttachedWindowHandle);
    }

    [Fact]
    public void Thrown_ReboundsSafelyAtMultiMonitorVirtualDesktopBoundaries_AndLandsOnWorkArea()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetMonitors(
        [
            new MonitorWorkArea(
                DeviceId: @"\\.\DISPLAY_LEFT",
                Bounds: new IntRect(-1920, -100, 1920, 1080),
                WorkArea: new IntRect(-1920, -100, 1920, 1040), // Left=-1920, Top=-100, Bottom=940
                DpiScale: 1.0f,
                IsPrimary: false),
            new MonitorWorkArea(
                DeviceId: @"\\.\DISPLAY_PRIMARY",
                Bounds: new IntRect(0, 0, 1920, 1080),
                WorkArea: new IntRect(0, 0, 1920, 1040), // Right=1920, Top=0, Bottom=1040
                DpiScale: 1.0f,
                IsPrimary: true),
        ]);

        using var snapshotService = new DesktopSnapshotService(platform);
        var config = new LocomotionConfig(MaxThrowSpeed: 1600.0, ThrowRestitution: 0.5);
        var engine = new PetLocomotionEngine(new IntPoint(-1880, -40), config);

        // Flick hard up-and-left straight into the virtual-desktop top-left corner (-1920, -100).
        engine.BeginGrab(new IntPoint(-1880, -70), timestampSeconds: 0.0);
        engine.UpdateGrab(new IntPoint(-1910, -90), timestampSeconds: 0.02);
        engine.ReleaseGrab(timestampSeconds: 0.02);

        Assert.Equal(LocomotionState.Thrown, engine.State);
        Assert.True(engine.VelocityX < 0);
        Assert.True(engine.VelocityY < 0);

        var reboundedHorizontally = false;
        var reboundedAtCeiling = false;

        for (var i = 0; i < 240; i++)
        {
            engine.Step(FrameDelta, snapshotService.CurrentSnapshot);

            Assert.InRange(engine.PositionX, -1920.0, 1920.0);
            Assert.True(engine.PositionY >= -100.0, $"Pet escaped above virtual ceiling: Y={engine.PositionY}");

            if (engine.State == LocomotionState.Thrown && engine.VelocityX > 0)
            {
                reboundedHorizontally = true;
            }

            if (engine.State == LocomotionState.Thrown && engine.PositionY >= -100.0 && engine.VelocityY > 0 && i < 10)
            {
                reboundedAtCeiling = true;
            }

            if (engine.State == LocomotionState.Idle)
            {
                break;
            }
        }

        Assert.True(reboundedHorizontally, "Expected thrown Pet to rebound inward off left virtual-desktop boundary.");
        Assert.True(reboundedAtCeiling, "Expected thrown Pet to rebound downward off virtual-desktop ceiling.");
        Assert.Equal(LocomotionState.Idle, engine.State);
        Assert.Equal(940, engine.AnchorPosition.Y);
        Assert.Equal(@"\\.\DISPLAY_LEFT", engine.CurrentSupport?.MonitorDeviceId);
    }
}
