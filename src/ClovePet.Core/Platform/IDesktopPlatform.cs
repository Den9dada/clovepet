using ClovePet.Core.Geometry;

namespace ClovePet.Core.Platform;

/// <summary>
/// Single top-level OS platform seam abstracting desktop monitors, visible windows,
/// fullscreen/lock-screen state, Pet tight-fit window bounds/click-through, and power tiers.
/// </summary>
public interface IDesktopPlatform
{
    event Action<DesktopWindowEvent>? DesktopChanged;

    PowerTier CurrentPowerTier { get; }

    DesktopSnapshot GetSnapshot();

    DesktopWindowInfo? FindWindow(nint handle);

    bool TryGetWindowBounds(nint handle, out IntRect bounds);

    bool IsFullscreenAppActive();

    bool IsSessionLocked();

    IntRect GetPetWindowBounds();

    void SetPetWindowBounds(IntRect bounds);

    void SetPetWindowClickThrough(bool clickThrough);

    void ApplyPowerTier(PowerTier tier);
}
