using ClovePet.Core.Avatar;
using ClovePet.Core.Geometry;
using ClovePet.Core.Windowing;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class TightFitWindowLayoutTests
{
    [Fact]
    public void ComputeWindowBounds_PinsBottomCenterAnchorAtWorldPosition()
    {
        var layout = new TightFitWindowLayout(
            logicalCanvasSize: new IntSize(256, 256),
            bottomCenterAnchor: new IntPoint(128, 240),
            pixelScale: 1);

        var bounds = layout.ComputeWindowBounds(new IntPoint(1000, 1040));

        Assert.Equal(new IntRect(872, 800, 256, 256), bounds);
    }

    [Fact]
    public void WithPixelScale_PreservesBottomCenterAnchorAtIntegerMultiple()
    {
        var baseLayout = new TightFitWindowLayout(
            logicalCanvasSize: new IntSize(256, 256),
            bottomCenterAnchor: new IntPoint(128, 240),
            pixelScale: 1);

        var scaledLayout = baseLayout.WithPixelScale(2);
        var bounds = scaledLayout.ComputeWindowBounds(new IntPoint(1000, 1040));

        Assert.Equal(new IntRect(744, 560, 512, 512), bounds);
        Assert.Equal(new IntPoint(1000, 1040), scaledLayout.GetAnchorWorldPosition(bounds));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_RejectsNonPositivePixelScale(int invalidScale)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TightFitWindowLayout(new IntSize(256, 256), new IntPoint(128, 240), invalidScale));
    }

    [Fact]
    public void ScreenToLogicalCanvas_MapsAnchorAndRejectsOutsidePoints()
    {
        var layout = new TightFitWindowLayout(
            logicalCanvasSize: new IntSize(256, 256),
            bottomCenterAnchor: new IntPoint(128, 240),
            pixelScale: 2);
        var windowBounds = layout.ComputeWindowBounds(new IntPoint(1000, 1040));

        Assert.Equal(new IntPoint(128, 240), layout.ScreenToLogicalCanvas(windowBounds, new IntPoint(1000, 1040)));
        Assert.Null(layout.ScreenToLogicalCanvas(windowBounds, new IntPoint(743, 560)));
        Assert.Null(layout.ScreenToLogicalCanvas(windowBounds, new IntPoint(1256, 1072)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void PixelScale_AlignsAnchorWithoutClippingAndMatchesHitTest(int pixelScale)
    {
        var layout = new TightFitWindowLayout(
            TightFitWindowLayout.DefaultLogicalCanvasSize,
            TightFitWindowLayout.DefaultBottomCenterAnchor,
            pixelScale);

        var avatarSize = new IntSize(64, 64);
        var scaledAnchor = layout.ScaledBottomCenterAnchor;
        var avatarWindowBounds = layout.ComputeAvatarWindowBounds(avatarSize);

        Assert.Equal(new IntPoint(128 * pixelScale, 240 * pixelScale), scaledAnchor);
        Assert.Equal(new IntSize(256 * pixelScale, 256 * pixelScale), layout.WindowSize);

        // 64*scale avatar fits cleanly inside (256*scale)x(256*scale) with zero top/side clipping even at 4x.
        Assert.True(avatarWindowBounds.Left >= 0);
        Assert.True(avatarWindowBounds.Top >= 0);
        Assert.True(avatarWindowBounds.Right <= layout.WindowSize.Width);
        Assert.Equal(scaledAnchor.Y, avatarWindowBounds.Bottom);
        Assert.Equal(scaledAnchor.X, avatarWindowBounds.Left + (avatarWindowBounds.Width / 2));

        // Build a logical mask matching the 64x64 avatar anchored at (128, 240) -> [96..159, 176..239].
        var opaque = new bool[256 * 256];
        for (var y = 176; y < 240; y++)
        {
            for (var x = 96; x < 160; x++)
            {
                opaque[(y * 256) + x] = true;
            }
        }

        var mask = new PixelAlphaMask(256, 256, opaque);

        // Opaque points inside scaled avatar bounds hit identically at 1x..4x.
        Assert.True(layout.HitTest(mask, new IntPoint(avatarWindowBounds.Left, avatarWindowBounds.Top)));
        Assert.True(layout.HitTest(mask, new IntPoint(scaledAnchor.X, scaledAnchor.Y - 1)));
        Assert.True(layout.HitTest(mask, new IntPoint(avatarWindowBounds.Right - 1, avatarWindowBounds.Bottom - 1)));

        // Transparent points outside avatar bounds (and outside window) miss identically at 1x..4x.
        Assert.False(layout.HitTest(mask, new IntPoint(0, 0)));
        Assert.False(layout.HitTest(mask, new IntPoint(avatarWindowBounds.Left - 1, avatarWindowBounds.Top)));
        Assert.False(layout.HitTest(mask, new IntPoint(scaledAnchor.X, avatarWindowBounds.Top - 1)));
        Assert.False(layout.HitTest(mask, new IntPoint(scaledAnchor.X, scaledAnchor.Y)));
        Assert.False(layout.HitTest(mask, new IntPoint(-1, 0)));
        Assert.False(layout.HitTest(mask, new IntPoint(layout.WindowSize.Width, 0)));
    }
}
