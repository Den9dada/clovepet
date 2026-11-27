using ClovePet.Core.Geometry;

namespace ClovePet.Core.Platform;

public enum PowerTier
{
    Active,
    Idle,
    Sleep,
}

public sealed record MonitorWorkArea(
    string DeviceId,
    IntRect Bounds,
    IntRect WorkArea,
    float DpiScale,
    bool IsPrimary);

public sealed record DesktopWindowInfo(
    nint Handle,
    string Title,
    string ProcessName,
    IntRect Bounds,
    int ZOrder,
    bool IsMinimized,
    bool IsForeground,
    bool IsElevated,
    bool IsVisible = true,
    bool IsCloaked = false,
    bool IsSelfOwned = false,
    bool IsToolWindow = false);

public sealed record DesktopSnapshot(
    IReadOnlyList<MonitorWorkArea> Monitors,
    IReadOnlyList<DesktopWindowInfo> Windows,
    bool IsFullscreenAppActive,
    bool IsSessionLocked,
    DateTimeOffset CapturedAtUtc);

public enum DesktopWindowEventKind
{
    MovedOrResized,
    ForegroundChanged,
    Created,
    Destroyed,
    Minimized,
    Restored,
    FullscreenChanged,
    SessionLockChanged,
}

public sealed record DesktopWindowEvent(
    DesktopWindowEventKind Kind,
    nint WindowHandle,
    DateTimeOffset OccurredAtUtc);
