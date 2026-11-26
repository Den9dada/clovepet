using ClovePet.Core.Geometry;
using ClovePet.Core.Perception;
using ClovePet.Core.Platform;
using ClovePet.Core.Tests.Fakes;
using Xunit;

namespace ClovePet.Core.Tests;

public sealed class DesktopSnapshotServiceTests
{
    private static DesktopWindowInfo MakeWindow(
        nint handle,
        string title = "App",
        IntRect? bounds = null,
        int zOrder = 0,
        bool isMinimized = false,
        bool isForeground = false,
        bool isElevated = false,
        bool isVisible = true,
        bool isCloaked = false,
        bool isSelfOwned = false,
        bool isToolWindow = false) => new(
            Handle: handle,
            Title: title,
            ProcessName: title.ToLowerInvariant(),
            Bounds: bounds ?? new IntRect(100, 100, 800, 600),
            ZOrder: zOrder,
            IsMinimized: isMinimized,
            IsForeground: isForeground,
            IsElevated: isElevated,
            IsVisible: isVisible,
            IsCloaked: isCloaked,
            IsSelfOwned: isSelfOwned,
            IsToolWindow: isToolWindow);

    [Fact]
    public void InitialSnapshot_FiltersOutInvisibleMinimizedSelfToolCloakedAndEmptyWindows()
    {
        var platform = new FakeDesktopPlatform();
        var validWindow = MakeWindow(0x1001, "Editor", zOrder: 1, isForeground: true);
        platform.SetWindows(
        [
            validWindow,
            MakeWindow(0x1002, "Hidden", isVisible: false),
            MakeWindow(0x1003, "Minimized", isMinimized: true),
            MakeWindow(0x1004, "ClovePet", isSelfOwned: true),
            MakeWindow(0x1005, "Tooltip", isToolWindow: true),
            MakeWindow(0x1006, "UWPCloaked", isCloaked: true),
            MakeWindow(0x1007, "ZeroWidth", bounds: new IntRect(10, 10, 0, 100)),
            MakeWindow(0x1008, "ZeroHeight", bounds: new IntRect(10, 10, 100, 0)),
        ]);

        using var service = new DesktopSnapshotService(platform);

        var window = Assert.Single(service.CurrentSnapshot.Windows);
        Assert.Equal(validWindow.Handle, window.Handle);
        Assert.Equal(1, platform.GetSnapshotCallCount);
    }

    [Fact]
    public void WindowEvents_UpdateImmutableSnapshotWithoutFullDesktopPolling()
    {
        var platform = new FakeDesktopPlatform();
        var editor = MakeWindow(0x1001, "Editor", new IntRect(100, 100, 800, 600), zOrder: 1, isForeground: true);
        platform.SetWindows([editor]);

        using var service = new DesktopSnapshotService(platform);
        platform.ResetCallCounts();

        var initialSnapshot = service.CurrentSnapshot;
        var notifications = new List<DesktopSnapshot>();
        service.SnapshotChanged += s => notifications.Add(s);

        // 1. Created window (eligible)
        var browser = MakeWindow(0x1002, "Browser", new IntRect(200, 150, 900, 700), zOrder: 0, isForeground: false);
        platform.UpsertWindow(browser, DesktopWindowEventKind.Created);
        Assert.Equal(2, service.CurrentSnapshot.Windows.Count);
        Assert.Single(initialSnapshot.Windows); // Previous snapshot remains immutable

        // 2. Created window (cloaked UWP) -> ignored
        var cloaked = MakeWindow(0x1003, "Settings", isCloaked: true);
        platform.UpsertWindow(cloaked, DesktopWindowEventKind.Created);
        Assert.Equal(2, service.CurrentSnapshot.Windows.Count);

        // 3. Moved/Resized
        var movedBounds = new IntRect(300, 220, 850, 620);
        platform.UpdateWindowBounds(0x1001, movedBounds, emitEvent: true);
        Assert.Equal(movedBounds, service.CurrentSnapshot.Windows.Single(w => w.Handle == 0x1001).Bounds);

        // 4. ForegroundChanged
        platform.UpsertWindow(browser with { IsForeground = true }, DesktopWindowEventKind.ForegroundChanged);
        Assert.True(service.CurrentSnapshot.Windows.Single(w => w.Handle == 0x1002).IsForeground);
        Assert.False(service.CurrentSnapshot.Windows.Single(w => w.Handle == 0x1001).IsForeground);

        // 5. Minimized -> removed from eligible snapshot
        platform.UpsertWindow(editor with { Bounds = movedBounds, IsMinimized = true }, DesktopWindowEventKind.Minimized);
        Assert.Single(service.CurrentSnapshot.Windows);
        Assert.Equal(0x1002, service.CurrentSnapshot.Windows[0].Handle);

        // 6. Restored -> re-added to snapshot
        platform.UpsertWindow(editor with { Bounds = movedBounds, IsMinimized = false }, DesktopWindowEventKind.Restored);
        Assert.Equal(2, service.CurrentSnapshot.Windows.Count);

        // 7. Destroyed -> removed from snapshot
        platform.RemoveWindow(0x1002, emitEvent: true);
        var remaining = Assert.Single(service.CurrentSnapshot.Windows);
        Assert.Equal(0x1001, remaining.Handle);

        // 8. Fullscreen & Session Lock events
        platform.SetFullscreenAppActive(true);
        Assert.True(service.CurrentSnapshot.IsFullscreenAppActive);
        platform.SetSessionLocked(true);
        Assert.True(service.CurrentSnapshot.IsSessionLocked);

        // Zero full-desktop polls throughout all events
        Assert.Equal(0, platform.GetSnapshotCallCount);
        Assert.NotEmpty(notifications);
    }

    [Fact]
    public void Tick_WhenNoAttachedWindow_PerformsZeroBackgroundWindowPolls()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows([MakeWindow(0x1001, "Editor")]);

        using var service = new DesktopSnapshotService(platform);
        platform.ResetCallCounts();

        for (var i = 0; i < 120; i++)
        {
            service.Tick(TimeSpan.FromMilliseconds(16));
        }

        Assert.Equal(0, platform.GetSnapshotCallCount);
        Assert.Equal(0, platform.FindWindowCallCount);
        Assert.Equal(0, platform.TryGetWindowBoundsCallCount);
    }

    [Fact]
    public void Tick_WhenAttachedToWindow_PollsOnlyThatSingleWindowAt10To15Hz()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows(
        [
            MakeWindow(0x1001, "Editor", new IntRect(100, 100, 800, 600)),
            MakeWindow(0x1002, "Browser", new IntRect(200, 150, 900, 700)),
        ]);

        using var service = new DesktopSnapshotService(platform);
        service.AttachedWindowHandle = 0x1001;
        platform.ResetCallCounts();

        var updatedBounds = new IntRect(140, 120, 800, 600);
        platform.UpdateWindowBounds(0x1001, updatedBounds, emitEvent: false);

        // Simulate 1 full second at 60 FPS (60 ticks * 16.6667 ms)
        var frameDelta = TimeSpan.FromSeconds(1.0 / 60.0);
        for (var i = 0; i < 60; i++)
        {
            service.Tick(frameDelta);
        }

        Assert.Equal(0, platform.GetSnapshotCallCount);
        Assert.Equal(0, platform.FindWindowCallCount);
        Assert.InRange(platform.TryGetWindowBoundsCallCount, 10, 15);
        Assert.All(platform.QueriedBoundsHandles, handle => Assert.Equal((nint)0x1001, handle));
        Assert.Equal(updatedBounds, service.CurrentSnapshot.Windows.Single(w => w.Handle == 0x1001).Bounds);
    }

    [Fact]
    public void Tick_WhenAttachedWindowVanishes_DetachesAndRemovesWindow()
    {
        var platform = new FakeDesktopPlatform();
        platform.SetWindows([MakeWindow(0x1001, "Editor")]);

        using var service = new DesktopSnapshotService(platform);
        service.AttachedWindowHandle = 0x1001;
        platform.ResetCallCounts();

        platform.RemoveWindow(0x1001, emitEvent: false);
        service.Tick(DesktopSnapshotService.DefaultAttachedSyncInterval);

        Assert.Null(service.AttachedWindowHandle);
        Assert.Empty(service.CurrentSnapshot.Windows);
    }

    [Fact]
    public void Dispose_UnsubscribesFromPlatformEvents()
    {
        var platform = new FakeDesktopPlatform();
        var service = new DesktopSnapshotService(platform);
        platform.ResetCallCounts();

        var fired = false;
        service.SnapshotChanged += _ => fired = true;
        service.Dispose();

        platform.UpsertWindow(MakeWindow(0x2001, "Late"), DesktopWindowEventKind.Created);

        Assert.False(fired);
        Assert.Equal(0, platform.FindWindowCallCount);
    }
}
