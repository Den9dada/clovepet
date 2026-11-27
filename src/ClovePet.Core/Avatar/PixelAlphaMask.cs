namespace ClovePet.Core.Avatar;

/// <summary>
/// Immutable per-pixel opacity mask over logical canvas coordinates for deterministic click-through hit testing.
/// </summary>
public sealed class PixelAlphaMask
{
    private readonly bool[] _opaquePixels;

    public PixelAlphaMask(int width, int height, bool[] opaquePixels)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Mask dimensions must be positive.");
        }

        ArgumentNullException.ThrowIfNull(opaquePixels);
        if (opaquePixels.Length != width * height)
        {
            throw new ArgumentException("Mask buffer length must equal width * height.", nameof(opaquePixels));
        }

        Width = width;
        Height = height;
        _opaquePixels = (bool[])opaquePixels.Clone();
    }

    public int Width { get; }

    public int Height { get; }

    public bool IsOpaqueAt(int x, int y)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height)
        {
            return false;
        }

        return _opaquePixels[(y * Width) + x];
    }
}
