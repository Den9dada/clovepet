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
    private readonly List<nint> _queriedBoundsHandles = [];
    private readonly List<PowerTier> _appliedPowerTiers = [];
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

    public int GetSnapshotCallCount { get; private set; }

    public int FindWindowCallCount { get; private set; }

    public int TryGetWindowBoundsCallCount { get; private set; }

    public int ApplyPowerTierCallCount { get; private set; }

    public IReadOnlyList<nint> QueriedBoundsHandles => _queriedBoundsHandles;

    public IReadOnlyList<PowerTier> AppliedPowerTiers => _appliedPowerTiers;

    public void ResetCallCounts()
    {
        GetSnapshotCallCount = 0;
        FindWindowCallCount = 0;
        TryGetWindowBoundsCallCount = 0;
        ApplyPowerTierCallCount = 0;
        _queriedBoundsHandles.Clear();
        _appliedPowerTiers.Clear();
    }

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

    public void UpsertWindow(DesktopWindowInfo window, DesktopWindowEventKind? eventKind = null)
    {
        var index = _windows.FindIndex(w => w.Handle == window.Handle);
        if (index >= 0)
        {
            _windows[index] = window;
        }
        else
        {
            _windows.Add(window);
        }

        if (eventKind is not null)
        {
            EmitEvent(new DesktopWindowEvent(eventKind.Value, window.Handle, DateTimeOffset.UtcNow));
        }
    }

    public void UpdateWindowBounds(nint handle, IntRect newBounds, bool emitEvent = false)
    {
        var index = _windows.FindIndex(w => w.Handle == handle);
        if (index >= 0)
        {
            _windows[index] = _windows[index] with { Bounds = newBounds };
            if (emitEvent)
            {
                EmitEvent(new DesktopWindowEvent(DesktopWindowEventKind.MovedOrResized, handle, DateTimeOffset.UtcNow));
            }
        }
    }

    public void RemoveWindow(nint handle, bool emitEvent = false)
    {
        _windows.RemoveAll(w => w.Handle == handle);
        if (emitEvent)
        {
            EmitEvent(new DesktopWindowEvent(DesktopWindowEventKind.Destroyed, handle, DateTimeOffset.UtcNow));
        }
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

    public DesktopSnapshot GetSnapshot()
    {
        GetSnapshotCallCount++;
        return new DesktopSnapshot(
            Monitors: _monitors.ToArray(),
            Windows: _windows.ToArray(),
            IsFullscreenAppActive: _isFullscreenAppActive,
            IsSessionLocked: _isSessionLocked,
            CapturedAtUtc: DateTimeOffset.UtcNow);
    }

    public DesktopWindowInfo? FindWindow(nint handle)
    {
        FindWindowCallCount++;
        return _windows.FirstOrDefault(w => w.Handle == handle);
    }

    public bool TryGetWindowBounds(nint handle, out IntRect bounds)
    {
        TryGetWindowBoundsCallCount++;
        _queriedBoundsHandles.Add(handle);

        var match = _windows.FirstOrDefault(w => w.Handle == handle);
        if (match is not null && match.IsVisible && !match.IsMinimized && !match.IsCloaked)
        {
            bounds = match.Bounds;
            return true;
        }

        bounds = default;
        return false;
    }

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
        ApplyPowerTierCallCount++;
        _appliedPowerTiers.Add(tier);
    }
}
