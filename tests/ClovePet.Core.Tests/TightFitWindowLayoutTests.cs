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
}
