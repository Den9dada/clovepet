namespace ClovePet.Core.Locomotion;

public enum SurfaceSupportKind
{
    MonitorWorkArea,
    WindowTop,
}

/// <summary>
/// A horizontal supporting surface in virtual-desktop coordinates on which the Pet's bottom-center Anchor can rest.
/// </summary>
public sealed record SurfaceSupport(
    SurfaceSupportKind Kind,
    int Left,
    int Right,
    int Y,
    nint WindowHandle = 0,
    string? MonitorDeviceId = null)
{
    public bool IsWindow => Kind == SurfaceSupportKind.WindowTop && WindowHandle != 0;

    public bool ContainsX(double x) => x >= Left && x <= Right;
}
