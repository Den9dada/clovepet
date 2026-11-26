using ClovePet.Core.Geometry;
using ClovePet.Core.Platform;

namespace ClovePet.Core.Perception;

/// <summary>
/// Event-driven Desktop Snapshot cache that filters ineligible windows, reacts to
/// <see cref="IDesktopPlatform.DesktopChanged"/> events without full-desktop polling,
/// and performs targeted 10-15 Hz bounds sync only for an actively attached window.
/// </summary>
public sealed class DesktopSnapshotService : IDisposable
{
    public static readonly TimeSpan DefaultAttachedSyncInterval = TimeSpan.FromMilliseconds(80); // 12.5 Hz (within 10-15 Hz)

    private readonly IDesktopPlatform _platform;
    private readonly TimeSpan _attachedSyncInterval;
    private DesktopSnapshot _currentSnapshot;
    private nint? _attachedWindowHandle;
    private TimeSpan _attachedSyncAccumulator;
    private bool _disposed;

    public DesktopSnapshotService(IDesktopPlatform platform, TimeSpan? attachedSyncInterval = null)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _attachedSyncInterval = attachedSyncInterval ?? DefaultAttachedSyncInterval;
        if (_attachedSyncInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(attachedSyncInterval), "Sync interval must be positive.");
        }

        _currentSnapshot = FilterSnapshot(_platform.GetSnapshot());
        _platform.DesktopChanged += OnDesktopChanged;
    }

    public event Action<DesktopSnapshot>? SnapshotChanged;

    public DesktopSnapshot CurrentSnapshot => _currentSnapshot;

    public nint? AttachedWindowHandle
    {
        get => _attachedWindowHandle;
        set
        {
            var normalized = value is 0 ? null : value;
            if (_attachedWindowHandle != normalized)
            {
                _attachedWindowHandle = normalized;
                _attachedSyncAccumulator = TimeSpan.Zero;
            }
        }
    }

    public static bool IsEligibleWindow(DesktopWindowInfo window)
    {
        ArgumentNullException.ThrowIfNull(window);

        return window.IsVisible
            && !window.IsMinimized
            && !window.IsCloaked
            && !window.IsSelfOwned
            && !window.IsToolWindow
            && window.Bounds.Width > 0
            && window.Bounds.Height > 0;
    }

    /// <summary>
    /// Advances attached-window tracking. Performs zero platform calls when no window is attached.
    /// </summary>
    public void Tick(TimeSpan elapsed)
    {
        if (_disposed || elapsed <= TimeSpan.Zero || _attachedWindowHandle is null)
        {
            return;
        }

        _attachedSyncAccumulator += elapsed;
        if (_attachedSyncAccumulator < _attachedSyncInterval)
        {
            return;
        }

        while (_attachedSyncAccumulator >= _attachedSyncInterval)
        {
            _attachedSyncAccumulator -= _attachedSyncInterval;
        }

        var handle = _attachedWindowHandle.Value;
        if (!_platform.TryGetWindowBounds(handle, out var updatedBounds)
            || updatedBounds.Width <= 0
            || updatedBounds.Height <= 0)
        {
            _attachedWindowHandle = null;
            _attachedSyncAccumulator = TimeSpan.Zero;
            RemoveWindow(handle, DateTimeOffset.UtcNow);
            return;
        }

        UpdateWindowBoundsInCache(handle, updatedBounds, DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _platform.DesktopChanged -= OnDesktopChanged;
    }

    private void OnDesktopChanged(DesktopWindowEvent desktopEvent)
    {
        if (_disposed)
        {
            return;
        }

        switch (desktopEvent.Kind)
        {
            case DesktopWindowEventKind.Created:
            case DesktopWindowEventKind.Restored:
            case DesktopWindowEventKind.MovedOrResized:
                if (desktopEvent.WindowHandle == 0)
                {
                    PublishSnapshot(FilterSnapshot(_platform.GetSnapshot()));
                    return;
                }

                RefreshSingleWindow(desktopEvent.WindowHandle, desktopEvent.OccurredAtUtc);
                break;

            case DesktopWindowEventKind.Destroyed:
            case DesktopWindowEventKind.Minimized:
                if (desktopEvent.WindowHandle != 0)
                {
                    if (_attachedWindowHandle == desktopEvent.WindowHandle)
                    {
                        _attachedWindowHandle = null;
                        _attachedSyncAccumulator = TimeSpan.Zero;
                    }

                    RemoveWindow(desktopEvent.WindowHandle, desktopEvent.OccurredAtUtc);
                }

                break;

            case DesktopWindowEventKind.ForegroundChanged:
                HandleForegroundChanged(desktopEvent.WindowHandle, desktopEvent.OccurredAtUtc);
                break;

            case DesktopWindowEventKind.FullscreenChanged:
                PublishSnapshot(_currentSnapshot with
                {
                    IsFullscreenAppActive = _platform.IsFullscreenAppActive(),
                    CapturedAtUtc = desktopEvent.OccurredAtUtc,
                });
                break;

            case DesktopWindowEventKind.SessionLockChanged:
                PublishSnapshot(_currentSnapshot with
                {
                    IsSessionLocked = _platform.IsSessionLocked(),
                    CapturedAtUtc = desktopEvent.OccurredAtUtc,
                });
                break;
        }
    }

    private void RefreshSingleWindow(nint handle, DateTimeOffset occurredAtUtc)
    {
        var window = _platform.FindWindow(handle);
        if (window is null || !IsEligibleWindow(window))
        {
            RemoveWindow(handle, occurredAtUtc);
            return;
        }

        var updated = new List<DesktopWindowInfo>(_currentSnapshot.Windows.Count + 1);
        var replaced = false;
        foreach (var existing in _currentSnapshot.Windows)
        {
            if (existing.Handle == handle)
            {
                updated.Add(window);
                replaced = true;
            }
            else
            {
                updated.Add(existing);
            }
        }

        if (!replaced)
        {
            updated.Add(window);
        }

        updated.Sort(static (a, b) => a.ZOrder.CompareTo(b.ZOrder));
        PublishSnapshot(_currentSnapshot with
        {
            Windows = updated.ToArray(),
            CapturedAtUtc = occurredAtUtc,
        });
    }

    private void HandleForegroundChanged(nint foregroundHandle, DateTimeOffset occurredAtUtc)
    {
        var list = new List<DesktopWindowInfo>(_currentSnapshot.Windows.Count + 1);
        var found = false;

        foreach (var existing in _currentSnapshot.Windows)
        {
            var isForeground = foregroundHandle != 0 && existing.Handle == foregroundHandle;
            if (isForeground)
            {
                found = true;
            }

            list.Add(existing.IsForeground == isForeground
                ? existing
                : existing with { IsForeground = isForeground });
        }

        if (!found && foregroundHandle != 0)
        {
            var discovered = _platform.FindWindow(foregroundHandle);
            if (discovered is not null && IsEligibleWindow(discovered))
            {
                list.Add(discovered with { IsForeground = true });
            }
        }

        list.Sort(static (a, b) => a.ZOrder.CompareTo(b.ZOrder));
        PublishSnapshot(_currentSnapshot with
        {
            Windows = list.ToArray(),
            IsFullscreenAppActive = _platform.IsFullscreenAppActive(),
            CapturedAtUtc = occurredAtUtc,
        });
    }

    private void UpdateWindowBoundsInCache(nint handle, IntRect updatedBounds, DateTimeOffset occurredAtUtc)
    {
        var windows = _currentSnapshot.Windows;
        var index = -1;
        for (var i = 0; i < windows.Count; i++)
        {
            if (windows[i].Handle == handle)
            {
                index = i;
                break;
            }
        }

        if (index < 0 || windows[index].Bounds == updatedBounds)
        {
            return;
        }

        var copy = windows.ToArray();
        copy[index] = copy[index] with { Bounds = updatedBounds };
        PublishSnapshot(_currentSnapshot with
        {
            Windows = copy,
            CapturedAtUtc = occurredAtUtc,
        });
    }

    private void RemoveWindow(nint handle, DateTimeOffset occurredAtUtc)
    {
        var windows = _currentSnapshot.Windows;
        var exists = false;
        for (var i = 0; i < windows.Count; i++)
        {
            if (windows[i].Handle == handle)
            {
                exists = true;
                break;
            }
        }

        if (!exists)
        {
            return;
        }

        var remaining = windows.Where(w => w.Handle != handle).ToArray();
        PublishSnapshot(_currentSnapshot with
        {
            Windows = remaining,
            CapturedAtUtc = occurredAtUtc,
        });
    }

    private void PublishSnapshot(DesktopSnapshot next)
    {
        _currentSnapshot = next;
        SnapshotChanged?.Invoke(next);
    }

    private static DesktopSnapshot FilterSnapshot(DesktopSnapshot raw)
    {
        var filtered = raw.Windows
            .Where(IsEligibleWindow)
            .OrderBy(w => w.ZOrder)
            .ToArray();

        return raw with { Windows = filtered };
    }
}
