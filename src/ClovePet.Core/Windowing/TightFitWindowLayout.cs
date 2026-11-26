using ClovePet.Core.Geometry;

namespace ClovePet.Core.Windowing;

/// <summary>
/// Maps between desktop world coordinates for the Pet's bottom-center Anchor and
/// the fixed-size tight-fit OS window bounds at integer pixel scale factors.
/// </summary>
public sealed class TightFitWindowLayout
{
    public static readonly IntSize DefaultLogicalCanvasSize = new(256, 256);
    public static readonly IntPoint DefaultBottomCenterAnchor = new(128, 240);

    public TightFitWindowLayout(
        IntSize logicalCanvasSize,
        IntPoint bottomCenterAnchor,
        int pixelScale = 1)
    {
        if (logicalCanvasSize.Width <= 0 || logicalCanvasSize.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(logicalCanvasSize), "Logical canvas dimensions must be positive.");
        }

        if (pixelScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelScale), "Pixel scale must be a positive integer.");
        }

        LogicalCanvasSize = logicalCanvasSize;
        BottomCenterAnchor = bottomCenterAnchor;
        PixelScale = pixelScale;
    }

    public IntSize LogicalCanvasSize { get; }

    public IntPoint BottomCenterAnchor { get; }

    public int PixelScale { get; }

    public IntSize WindowSize => new(LogicalCanvasSize.Width * PixelScale, LogicalCanvasSize.Height * PixelScale);

    public TightFitWindowLayout WithPixelScale(int newPixelScale) =>
        new(LogicalCanvasSize, BottomCenterAnchor, newPixelScale);

    public IntRect ComputeWindowBounds(IntPoint anchorWorldPosition)
    {
        var windowX = anchorWorldPosition.X - (BottomCenterAnchor.X * PixelScale);
        var windowY = anchorWorldPosition.Y - (BottomCenterAnchor.Y * PixelScale);
        var size = WindowSize;
        return new IntRect(windowX, windowY, size.Width, size.Height);
    }

    public IntPoint GetAnchorWorldPosition(IntRect windowBounds) =>
        new(
            windowBounds.X + (BottomCenterAnchor.X * PixelScale),
            windowBounds.Y + (BottomCenterAnchor.Y * PixelScale));

    public IntPoint? ScreenToLogicalCanvas(IntRect windowBounds, IntPoint screenPoint)
    {
        if (!windowBounds.Contains(screenPoint))
        {
            return null;
        }

        var localX = (screenPoint.X - windowBounds.X) / PixelScale;
        var localY = (screenPoint.Y - windowBounds.Y) / PixelScale;
        return new IntPoint(localX, localY);
    }
}
