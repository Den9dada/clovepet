using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Platform;
using ClovePet.Core.Shell;
using ClovePet.Core.Tests.Fakes;
using ClovePet.Core.Windowing;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class PetShellHostTests
{
    private static PixelAlphaMask CreateCenteredSpriteMask()
    {
        // 256x256 logical canvas with opaque Pet body in [96..159, 176..239] (64x64 resting on Y=240 anchor).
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
    public void TryStart_WhenPrimaryInstance_AnchorsPetOnPrimaryWorkAreaAndStartsIdle()
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor,
            pixelScale: 1);
        using var host = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);

        var started = host.TryStart();

        Assert.True(started);
        Assert.Equal(PowerTier.Idle, platform.CurrentPowerTier);
        Assert.Equal(AvatarPose.Idle, avatar.CurrentIntent.Pose);

        // Primary work area is 1920x1040 -> default bottom-center anchor at (960, 1040)
        // Window top-left = (960 - 128, 1040 - 240) = (832, 800), size 256x256.
        Assert.Equal(new IntRect(832, 800, 256, 256), platform.GetPetWindowBounds());
    }

    [Fact]
    public void TryStart_WhenSecondaryInstance_ExitsWithoutModifyingPlatform()
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor);
        using var host = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(false), layout);

        var started = host.TryStart();

        Assert.False(started);
        Assert.Equal(0, platform.SetPetWindowBoundsCallCount);
        Assert.Empty(avatar.AppliedIntents);
    }

    [Fact]
    public void DispatchIntent_UpdatesAvatarWithoutResizingOrMovingOsWindow()
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor);
        using var host = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);
        Assert.True(host.TryStart());

        var initialBounds = platform.GetPetWindowBounds();
        var initialCalls = platform.SetPetWindowBoundsCallCount;

        var walkIntent = new AvatarIntent(AvatarPose.Walk, AvatarFacing.Left, AvatarExpression.Happy);
        var jumpIntent = new AvatarIntent(AvatarPose.Jump, AvatarFacing.Right, AvatarExpression.Surprised);

        host.DispatchIntent(walkIntent);
        host.DispatchIntent(jumpIntent);

        Assert.Equal(jumpIntent, avatar.CurrentIntent);
        Assert.Equal(initialBounds, platform.GetPetWindowBounds());
        Assert.Equal(initialCalls, platform.SetPetWindowBoundsCallCount);
    }

    [Fact]
    public void UpdatePointerClickThrough_PassesThroughTransparentPixelsAndCapturesOpaquePixels()
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor);
        using var host = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);
        Assert.True(host.TryStart());

        // Window bounds are (832, 800, 256, 256).
        // Transparent top-left corner of window: (840, 810) -> local (8, 10) -> transparent.
        host.UpdatePointerClickThrough(new IntPoint(840, 810));
        Assert.True(platform.IsPetWindowClickThrough);

        // Opaque Pet torso: (960, 1010) -> local (128, 210) -> opaque.
        host.UpdatePointerClickThrough(new IntPoint(960, 1010));
        Assert.False(platform.IsPetWindowClickThrough);

        // Outside tight-fit window entirely: (100, 100) -> click-through.
        host.UpdatePointerClickThrough(new IntPoint(100, 100));
        Assert.True(platform.IsPetWindowClickThrough);
    }

    [Fact]
    public void SetPixelScale_UpdatesIntegerScaleWhileKeepingBottomCenterAnchorFixed()
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor,
            pixelScale: 1);
        using var host = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);
        Assert.True(host.TryStart());

        var anchorBefore = host.CurrentAnchorWorldPosition;

        host.SetPixelScale(2);

        Assert.Equal(2, avatar.PixelScale);
        Assert.Equal(anchorBefore, host.CurrentAnchorWorldPosition);
        // Anchor is (960, 1040), scale 2 -> window top-left = (960 - 256, 1040 - 480) = (704, 560), size 512x512.
        Assert.Equal(new IntRect(704, 560, 512, 512), platform.GetPetWindowBounds());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void IsPointOnPet_MatchesScaledAvatarPixelsAtAllIntegerScales(int pixelScale)
    {
        var platform = new FakeDesktopPlatform();
        var avatar = new FakeAvatarAdapter(CreateCenteredSpriteMask(), TightFitWindowLayout.DefaultBottomCenterAnchor);
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor,
            pixelScale: 1);
        using var host = new PetShellHost(platform, avatar, new FakeSingleInstanceGuard(true), layout);
        Assert.True(host.TryStart());

        host.SetPixelScale(pixelScale);
        var anchor = host.CurrentAnchorWorldPosition;

        // Torso center above anchor is always opaque at (anchor.X, anchor.Y - 32 * scale).
        Assert.True(host.IsPointOnPet(new IntPoint(anchor.X, anchor.Y - (32 * pixelScale))));
        // Just above the avatar head is transparent.
        Assert.False(host.IsPointOnPet(new IntPoint(anchor.X, anchor.Y - (65 * pixelScale))));
        // Just below the anchor is transparent.
        Assert.False(host.IsPointOnPet(new IntPoint(anchor.X, anchor.Y + 1)));
    }

    [Fact]
    public void AvatarIntent_PreservesOptionalActionTrigger()
    {
        var intent = new AvatarIntent(
            AvatarPose.SkillPerform,
            AvatarFacing.Right,
            AvatarExpression.Happy,
            LookTarget: new IntPoint(100, 200),
            ActionTrigger: "skill.wave",
            SwayDegrees: 4.5);

        Assert.Equal("skill.wave", intent.ActionTrigger);
        Assert.Equal(4.5, intent.SwayDegrees);
    }

    [Fact]
    public void FakeDesktopPlatform_ExposesWindowLookupAndFullscreenEvents()
    {
        var platform = new FakeDesktopPlatform();
        var window = new DesktopWindowInfo(
            Handle: 0x1234,
            Title: "Notepad",
            ProcessName: "notepad",
            Bounds: new IntRect(200, 150, 800, 600),
            ZOrder: 0,
            IsMinimized: false,
            IsForeground: true,
            IsElevated: false);
        platform.SetWindows([window]);

        DesktopWindowEvent? observedEvent = null;
        platform.DesktopChanged += e => observedEvent = e;
        platform.SetFullscreenAppActive(true);

        Assert.Equal(window, platform.FindWindow(0x1234));
        Assert.Null(platform.FindWindow(0x9999));
        Assert.True(platform.IsFullscreenAppActive());
        Assert.True(platform.GetSnapshot().IsFullscreenAppActive);
        Assert.NotNull(observedEvent);
        Assert.Equal(DesktopWindowEventKind.FullscreenChanged, observedEvent!.Kind);
    }
}
