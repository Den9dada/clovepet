using ClovePet.Core.Avatar;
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

    public IntPoint ScaledBottomCenterAnchor => new(BottomCenterAnchor.X * PixelScale, BottomCenterAnchor.Y * PixelScale);

    public TightFitWindowLayout WithPixelScale(int newPixelScale) =>
        new(LogicalCanvasSize, BottomCenterAnchor, newPixelScale);

    public IntRect ComputeAvatarLogicalBounds(IntSize baseAvatarSize) =>
        new(
            BottomCenterAnchor.X - (baseAvatarSize.Width / 2),
            BottomCenterAnchor.Y - baseAvatarSize.Height,
            baseAvatarSize.Width,
            baseAvatarSize.Height);

    public IntRect ComputeAvatarWindowBounds(IntSize baseAvatarSize)
    {
        var logical = ComputeAvatarLogicalBounds(baseAvatarSize);
        return new IntRect(
            logical.X * PixelScale,
            logical.Y * PixelScale,
            logical.Width * PixelScale,
            logical.Height * PixelScale);
    }

    public IntRect ComputeWindowBounds(IntPoint anchorWorldPosition)
    {
        var scaledAnchor = ScaledBottomCenterAnchor;
        var windowX = anchorWorldPosition.X - scaledAnchor.X;
        var windowY = anchorWorldPosition.Y - scaledAnchor.Y;
        var size = WindowSize;
        return new IntRect(windowX, windowY, size.Width, size.Height);
    }

    public IntPoint GetAnchorWorldPosition(IntRect windowBounds)
    {
        var scaledAnchor = ScaledBottomCenterAnchor;
        return new IntPoint(
            windowBounds.X + scaledAnchor.X,
            windowBounds.Y + scaledAnchor.Y);
    }

    public IntPoint? WindowLocalToLogicalCanvas(IntPoint windowLocalPoint)
    {
        var size = WindowSize;
        if (windowLocalPoint.X < 0 || windowLocalPoint.X >= size.Width
            || windowLocalPoint.Y < 0 || windowLocalPoint.Y >= size.Height)
        {
            return null;
        }

        return new IntPoint(windowLocalPoint.X / PixelScale, windowLocalPoint.Y / PixelScale);
    }

    public bool HitTest(PixelAlphaMask logicalMask, IntPoint windowLocalPoint)
    {
        ArgumentNullException.ThrowIfNull(logicalMask);
        var logicalPoint = WindowLocalToLogicalCanvas(windowLocalPoint);
        return logicalPoint is not null && logicalMask.IsOpaqueAt(logicalPoint.Value.X, logicalPoint.Value.Y);
    }

    public IntPoint? ScreenToLogicalCanvas(IntRect windowBounds, IntPoint screenPoint)
    {
        if (!windowBounds.Contains(screenPoint))
        {
            return null;
        }

        return WindowLocalToLogicalCanvas(new IntPoint(
            screenPoint.X - windowBounds.X,
            screenPoint.Y - windowBounds.Y));
    }
}
