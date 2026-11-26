using ClovePet.Core.Geometry;
using ClovePet.Core.Platform;

namespace ClovePet.Core.Tests.Fakes;

/// <summary>
/// Deterministic in-memory implementation of <see cref="IDesktopPlatform"/>
/// used as the top-level test seam for ClovePet core behavior.
/// </summary>
public sealed class FakeDesktopPlatform : IDesktopPlatform
{
    private readonly List<MonitorWorkArea> _monitors = [];
    private readonly List<DesktopWindowInfo> _windows = [];
    private IntRect _petWindowBounds;
    private bool _isFullscreenAppActive;
    private bool _isSessionLocked;

    public FakeDesktopPlatform()
    {
        _monitors.Add(new MonitorWorkArea(
            DeviceId: @"\\.\DISPLAY1",
            Bounds: new IntRect(0, 0, 1920, 1080),
            WorkArea: new IntRect(0, 0, 1920, 1040),
            DpiScale: 1.0f,
            IsPrimary: true));
    }

    public event Action<DesktopWindowEvent>? DesktopChanged;

    public PowerTier CurrentPowerTier { get; private set; } = PowerTier.Idle;

    public bool IsPetWindowClickThrough { get; private set; }

    public int SetPetWindowBoundsCallCount { get; private set; }

    public void SetMonitors(IEnumerable<MonitorWorkArea> monitors)
    {
        _monitors.Clear();
        _monitors.AddRange(monitors);
    }

    public void SetWindows(IEnumerable<DesktopWindowInfo> windows)
    {
        _windows.Clear();
        _windows.AddRange(windows);
    }

    public void SetFullscreenAppActive(bool active)
    {
        _isFullscreenAppActive = active;
        EmitEvent(new DesktopWindowEvent(DesktopWindowEventKind.FullscreenChanged, 0, DateTimeOffset.UtcNow));
    }

    public void SetSessionLocked(bool locked)
    {
        _isSessionLocked = locked;
        EmitEvent(new DesktopWindowEvent(DesktopWindowEventKind.SessionLockChanged, 0, DateTimeOffset.UtcNow));
    }

    public void EmitEvent(DesktopWindowEvent desktopEvent) => DesktopChanged?.Invoke(desktopEvent);

    public DesktopSnapshot GetSnapshot() => new(
        Monitors: _monitors.ToArray(),
        Windows: _windows.ToArray(),
        IsFullscreenAppActive: _isFullscreenAppActive,
        IsSessionLocked: _isSessionLocked,
        CapturedAtUtc: DateTimeOffset.UtcNow);

    public DesktopWindowInfo? FindWindow(nint handle) =>
        _windows.FirstOrDefault(w => w.Handle == handle);

    public bool IsFullscreenAppActive() => _isFullscreenAppActive;

    public bool IsSessionLocked() => _isSessionLocked;

    public IntRect GetPetWindowBounds() => _petWindowBounds;

    public void SetPetWindowBounds(IntRect bounds)
    {
        _petWindowBounds = bounds;
        SetPetWindowBoundsCallCount++;
    }

    public void SetPetWindowClickThrough(bool clickThrough)
    {
        IsPetWindowClickThrough = clickThrough;
    }

    public void ApplyPowerTier(PowerTier tier)
    {
        CurrentPowerTier = tier;
    }
}
