using ClovePet.Core.Geometry;
using ClovePet.Core.Perception;
using ClovePet.Core.Platform;

namespace ClovePet.Core.Locomotion;

/// <summary>
/// Queries a <see cref="DesktopSnapshot"/> to resolve monitor work-area floors and visible desktop window top edges
/// across multi-monitor virtual desktop coordinates (including negative coordinates).
/// </summary>
public sealed class DesktopSurfaceResolver
{
    public bool TryFindMonitorFloorAtX(DesktopSnapshot snapshot, double x, out SurfaceSupport support)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // Prefer half-open [Left, Right) match first so adjacent monitors (e.g., [-1920, 0) and [0, 1920))
        // transition deterministically at x == 0.
        foreach (var monitor in snapshot.Monitors)
        {
            var workArea = monitor.WorkArea;
            if (x >= workArea.Left && x < workArea.Right)
            {
                support = CreateMonitorSupport(monitor);
                return true;
            }
        }

        // Fallback to closed [Left, Right] for the rightmost boundary of a monitor.
        foreach (var monitor in snapshot.Monitors)
        {
            var workArea = monitor.WorkArea;
            if (x >= workArea.Left && x <= workArea.Right)
            {
                support = CreateMonitorSupport(monitor);
                return true;
            }
        }

        support = default!;
        return false;
    }

    public bool TryGetHorizontalBounds(DesktopSnapshot snapshot, out int minX, out int maxX)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Monitors.Count == 0)
        {
            minX = 0;
            maxX = 0;
            return false;
        }

        minX = int.MaxValue;
        maxX = int.MinValue;
        foreach (var monitor in snapshot.Monitors)
        {
            if (monitor.WorkArea.Left < minX)
            {
                minX = monitor.WorkArea.Left;
            }

            if (monitor.WorkArea.Right > maxX)
            {
                maxX = monitor.WorkArea.Right;
            }
        }

        return true;
    }

    public bool TryGetVirtualDesktopBounds(DesktopSnapshot snapshot, out IntRect bounds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Monitors.Count == 0)
        {
            bounds = default;
            return false;
        }

        var minX = int.MaxValue;
        var minY = int.MaxValue;
        var maxX = int.MinValue;
        var maxY = int.MinValue;

        foreach (var monitor in snapshot.Monitors)
        {
            var area = monitor.WorkArea;
            if (area.Left < minX) minX = area.Left;
            if (area.Top < minY) minY = area.Top;
            if (area.Right > maxX) maxX = area.Right;
            if (area.Bottom > maxY) maxY = area.Bottom;
        }

        bounds = new IntRect(minX, minY, maxX - minX, maxY - minY);
        return true;
    }

    public bool TryGetMonitorWorkAreaAtX(DesktopSnapshot snapshot, double x, out IntRect workArea)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        foreach (var monitor in snapshot.Monitors)
        {
            if (x >= monitor.WorkArea.Left && x < monitor.WorkArea.Right)
            {
                workArea = monitor.WorkArea;
                return true;
            }
        }

        foreach (var monitor in snapshot.Monitors)
        {
            if (x >= monitor.WorkArea.Left && x <= monitor.WorkArea.Right)
            {
                workArea = monitor.WorkArea;
                return true;
            }
        }

        workArea = default;
        return false;
    }

    public bool TryFindWindowTopByHandle(DesktopSnapshot snapshot, nint windowHandle, out SurfaceSupport support) =>
        TryFindWindowEdgeByHandle(snapshot, windowHandle, SurfaceSupportKind.WindowTop, out support);

    public bool TryFindWindowEdgeByHandle(
        DesktopSnapshot snapshot,
        nint windowHandle,
        SurfaceSupportKind edgeKind,
        out SurfaceSupport support)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (windowHandle == 0 || edgeKind == SurfaceSupportKind.MonitorWorkArea)
        {
            support = default!;
            return false;
        }

        foreach (var window in snapshot.Windows)
        {
            if (window.Handle == windowHandle && DesktopSnapshotService.IsEligibleWindow(window))
            {
                support = CreateWindowEdgeSupport(window, edgeKind);
                return true;
            }
        }

        support = default!;
        return false;
    }

    public bool TryFindNearestVerticalEdge(
        DesktopSnapshot snapshot,
        double x,
        double y,
        double maxHorizontalDistance,
        out SurfaceSupport support)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SurfaceSupport? best = null;
        var bestDistance = double.MaxValue;
        var bestZOrder = int.MaxValue;

        foreach (var window in snapshot.Windows)
        {
            if (!DesktopSnapshotService.IsEligibleWindow(window))
            {
                continue;
            }

            var bounds = window.Bounds;
            if (y < bounds.Top - maxHorizontalDistance || y > bounds.Bottom + maxHorizontalDistance)
            {
                continue;
            }

            var leftDist = Math.Abs(x - bounds.Left);
            if (leftDist <= maxHorizontalDistance
                && (leftDist < bestDistance || (leftDist == bestDistance && window.ZOrder < bestZOrder)))
            {
                best = CreateWindowEdgeSupport(window, SurfaceSupportKind.WindowLeftEdge);
                bestDistance = leftDist;
                bestZOrder = window.ZOrder;
            }

            var rightDist = Math.Abs(x - bounds.Right);
            if (rightDist <= maxHorizontalDistance
                && (rightDist < bestDistance || (rightDist == bestDistance && window.ZOrder < bestZOrder)))
            {
                best = CreateWindowEdgeSupport(window, SurfaceSupportKind.WindowRightEdge);
                bestDistance = rightDist;
                bestZOrder = window.ZOrder;
            }
        }

        if (best is not null)
        {
            support = best;
            return true;
        }

        support = default!;
        return false;
    }

    public bool TryFindNearestHangEdge(
        DesktopSnapshot snapshot,
        double x,
        double y,
        double maxDistance,
        out SurfaceSupport support)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SurfaceSupport? best = null;
        var bestDistance = double.MaxValue;
        var bestZOrder = int.MaxValue;

        foreach (var window in snapshot.Windows)
        {
            if (!DesktopSnapshotService.IsEligibleWindow(window))
            {
                continue;
            }

            var bounds = window.Bounds;
            ConsiderEdge(
                window,
                SurfaceSupportKind.WindowLeftEdge,
                DistanceToVerticalSegment(x, y, bounds.Left, bounds.Top, bounds.Bottom),
                maxDistance,
                ref best,
                ref bestDistance,
                ref bestZOrder);
            ConsiderEdge(
                window,
                SurfaceSupportKind.WindowRightEdge,
                DistanceToVerticalSegment(x, y, bounds.Right, bounds.Top, bounds.Bottom),
                maxDistance,
                ref best,
                ref bestDistance,
                ref bestZOrder);
            ConsiderEdge(
                window,
                SurfaceSupportKind.WindowTop,
                DistanceToHorizontalSegment(x, y, bounds.Top, bounds.Left, bounds.Right),
                maxDistance,
                ref best,
                ref bestDistance,
                ref bestZOrder);
            ConsiderEdge(
                window,
                SurfaceSupportKind.WindowBottomEdge,
                DistanceToHorizontalSegment(x, y, bounds.Bottom, bounds.Left, bounds.Right),
                maxDistance,
                ref best,
                ref bestDistance,
                ref bestZOrder);
        }

        if (best is not null)
        {
            support = best;
            return true;
        }

        support = default!;
        return false;
    }

    public bool TryFindLandingSurface(
        DesktopSnapshot snapshot,
        double x,
        double previousY,
        double nextY,
        double epsilon,
        out SurfaceSupport support)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SurfaceSupport? best = null;
        var bestZOrder = int.MaxValue;

        foreach (var window in snapshot.Windows)
        {
            if (!DesktopSnapshotService.IsEligibleWindow(window))
            {
                continue;
            }

            var bounds = window.Bounds;
            if (x < bounds.Left || x > bounds.Right)
            {
                continue;
            }

            if (bounds.Top >= previousY - epsilon && bounds.Top <= nextY + epsilon)
            {
                if (best is null
                    || bounds.Top < best.Y
                    || (bounds.Top == best.Y && window.ZOrder < bestZOrder))
                {
                    best = CreateWindowSupport(window);
                    bestZOrder = window.ZOrder;
                }
            }
        }

        if (TryFindMonitorFloorAtX(snapshot, x, out var floor))
        {
            // Catch either normal crossing of the monitor floor or safety snap if somehow below taskbar work area.
            if ((floor.Y >= previousY - epsilon && floor.Y <= nextY + epsilon) || nextY >= floor.Y)
            {
                if (best is null || floor.Y < best.Y)
                {
                    best = floor;
                }
            }
        }

        if (best is not null)
        {
            support = best;
            return true;
        }

        support = default!;
        return false;
    }

    private static SurfaceSupport CreateMonitorSupport(MonitorWorkArea monitor) =>
        new(
            Kind: SurfaceSupportKind.MonitorWorkArea,
            Left: monitor.WorkArea.Left,
            Right: monitor.WorkArea.Right,
            Y: monitor.WorkArea.Bottom,
            WindowHandle: 0,
            MonitorDeviceId: monitor.DeviceId);

    private static SurfaceSupport CreateWindowSupport(DesktopWindowInfo window) =>
        CreateWindowEdgeSupport(window, SurfaceSupportKind.WindowTop);

    private static SurfaceSupport CreateWindowEdgeSupport(DesktopWindowInfo window, SurfaceSupportKind kind) =>
        new(
            Kind: kind,
            Left: window.Bounds.Left,
            Right: window.Bounds.Right,
            Y: kind == SurfaceSupportKind.WindowBottomEdge ? window.Bounds.Bottom : window.Bounds.Top,
            WindowHandle: window.Handle,
            MonitorDeviceId: null,
            Top: window.Bounds.Top,
            Bottom: window.Bounds.Bottom);

    private static void ConsiderEdge(
        DesktopWindowInfo window,
        SurfaceSupportKind kind,
        double distance,
        double maxDistance,
        ref SurfaceSupport? best,
        ref double bestDistance,
        ref int bestZOrder)
    {
        if (distance <= maxDistance
            && (distance < bestDistance || (distance == bestDistance && window.ZOrder < bestZOrder)))
        {
            best = CreateWindowEdgeSupport(window, kind);
            bestDistance = distance;
            bestZOrder = window.ZOrder;
        }
    }

    private static double DistanceToVerticalSegment(double x, double y, double segX, double segTop, double segBottom)
    {
        var clampedY = Math.Clamp(y, segTop, segBottom);
        return double.Hypot(x - segX, y - clampedY);
    }

    private static double DistanceToHorizontalSegment(double x, double y, double segY, double segLeft, double segRight)
    {
        var clampedX = Math.Clamp(x, segLeft, segRight);
        return double.Hypot(x - clampedX, y - segY);
    }
}
