namespace ClovePet.Core.Geometry;

public readonly record struct IntPoint(int X, int Y);

public readonly record struct IntSize(int Width, int Height);

public readonly record struct IntRect(int X, int Y, int Width, int Height)
{
    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(IntPoint point) =>
        point.X >= Left && point.X < Right &&
        point.Y >= Top && point.Y < Bottom;
}
