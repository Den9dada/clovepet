namespace ClovePet.Core.Locomotion;

public enum SurfaceSupportKind
{
    MonitorWorkArea,
    WindowTop,
    WindowLeftEdge,
    WindowRightEdge,
    WindowBottomEdge,
}

/// <summary>
/// A supporting surface or window edge in virtual-desktop coordinates on which the Pet's Anchor can rest, climb, or hang.
/// </summary>
public sealed record SurfaceSupport(
    SurfaceSupportKind Kind,
    int Left,
    int Right,
    int Y,
    nint WindowHandle = 0,
    string? MonitorDeviceId = null,
    int Top = 0,
    int Bottom = 0)
{
    public bool IsWindow => Kind is SurfaceSupportKind.WindowTop
        or SurfaceSupportKind.WindowLeftEdge
        or SurfaceSupportKind.WindowRightEdge
        or SurfaceSupportKind.WindowBottomEdge
        && WindowHandle != 0;

    public bool IsVerticalEdge => Kind is SurfaceSupportKind.WindowLeftEdge or SurfaceSupportKind.WindowRightEdge;

    public int EdgeX => Kind switch
    {
        SurfaceSupportKind.WindowLeftEdge => Left,
        SurfaceSupportKind.WindowRightEdge => Right,
        _ => Left,
    };

    public bool ContainsX(double x) => x >= Left && x <= Right;

    public bool ContainsY(double y) => y >= Top && y <= Bottom;
}
