using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using ClovePet.Core.Geometry;
using ClovePet.Core.Platform;
using ClovePet.Core.Power;
using Godot;

namespace ClovePet.Platform.Win32;

/// <summary>
/// Real Windows implementation of <see cref="IDesktopPlatform"/> using Win32
/// <c>SetWinEventHook</c> for event-driven window perception, DWM cloaking and extended
/// frame bounds, multi-monitor work areas, fullscreen/lock-screen detection, and
/// Godot <see cref="Engine.MaxFps"/> / <see cref="OS.LowProcessorUsageMode"/> power tiers.
/// </summary>
public sealed class Win32DesktopPlatform : IDesktopPlatform, IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeStart = 0x0016;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventSystemDesktopSwitch = 0x0020;
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectHide = 0x8003;

    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;
    private const int ObjIdWindow = 0;

    private const uint GwHwndPrev = 3;
    private const int MaxZOrderWalkSteps = 4096;

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;

    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;

    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint MonitorInfoPrimary = 0x00000001;
    private const int MdtEffectiveDpi = 0;

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorAccessDenied = 5;
    private const uint DesktopReadObjects = 0x0001;

    private static readonly HashSet<string> DesktopShellClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
    };

    private readonly nint _petWindowHandle;
    private readonly uint _currentProcessId;
    private readonly ConcurrentQueue<DesktopWindowEvent> _pendingEvents = new();
    private readonly List<nint> _hookHandles = new();
    private readonly WinEventDelegate? _winEventProc;
    private EventInfo? _sessionSwitchEvent;
    private Delegate? _sessionSwitchDelegate;
    private PowerTier _currentPowerTier = PowerTier.Idle;
    private bool _lastSessionLocked;
    private bool _disposed;

    public Win32DesktopPlatform(nint petWindowHandle)
    {
        _petWindowHandle = petWindowHandle;
        _currentProcessId = (uint)System.Environment.ProcessId;

        if (OperatingSystem.IsWindows())
        {
            _lastSessionLocked = QuerySessionLocked();
            _winEventProc = OnWinEvent;
            InstallWinEventHooks();
            TrySubscribeSessionSwitchEvent();
        }
    }

    public event Action<DesktopWindowEvent>? DesktopChanged;

    public PowerTier CurrentPowerTier => _currentPowerTier;

    /// <summary>
    /// Marshals queued Win32 hook and session events onto the Godot main loop with zero background polling.
    /// </summary>
    public void PumpEvents(double deltaSeconds)
    {
        if (_disposed)
        {
            return;
        }

        while (_pendingEvents.TryDequeue(out var desktopEvent))
        {
            DesktopChanged?.Invoke(desktopEvent);
        }
    }

    public DesktopSnapshot GetSnapshot()
    {
        var monitors = EnumerateMonitors();
        var windows = EnumerateTopLevelWindows();

        return new DesktopSnapshot(
            Monitors: monitors,
            Windows: windows,
            IsFullscreenAppActive: IsFullscreenAppActive(),
            IsSessionLocked: IsSessionLocked(),
            CapturedAtUtc: DateTimeOffset.UtcNow);
    }

    public DesktopWindowInfo? FindWindow(nint handle)
    {
        if (!OperatingSystem.IsWindows() || handle == 0 || !IsWindow(handle))
        {
            return null;
        }

        var foreground = GetForegroundWindow();
        var zOrder = ComputeWindowZOrder(handle);
        return BuildWindowInfo(handle, zOrder, foregroundHandle: foreground);
    }

    public bool TryGetWindowBounds(nint handle, out IntRect bounds)
    {
        if (!OperatingSystem.IsWindows()
            || handle == 0
            || !IsWindow(handle)
            || !IsWindowVisible(handle)
            || IsIconic(handle)
            || IsWindowCloaked(handle))
        {
            bounds = default;
            return false;
        }

        return TryGetWindowBoundsInternal(handle, out bounds);
    }

    public bool IsFullscreenAppActive()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == _petWindowHandle || !IsWindowVisible(foreground) || IsIconic(foreground))
        {
            return false;
        }

        var className = GetWindowClassName(foreground);
        if (DesktopShellClassNames.Contains(className))
        {
            return false;
        }

        if (!TryGetWindowBoundsInternal(foreground, out var windowBounds))
        {
            return false;
        }

        var monitor = MonitorFromWindow(foreground, MonitorDefaultToNearest);
        if (monitor == 0)
        {
            return false;
        }

        var info = MonitorInfoEx.Create();
        if (!GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        var monRect = info.Monitor;
        return windowBounds.Left <= monRect.Left
            && windowBounds.Top <= monRect.Top
            && windowBounds.Right >= monRect.Right
            && windowBounds.Bottom >= monRect.Bottom;
    }

    public bool IsSessionLocked()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        _lastSessionLocked = QuerySessionLocked();
        return _lastSessionLocked;
    }

    public IntRect GetPetWindowBounds()
    {
        var pos = DisplayServer.WindowGetPosition();
        var size = DisplayServer.WindowGetSize();
        return new IntRect(pos.X, pos.Y, size.X, size.Y);
    }

    private bool _embeddedWarningLogged;

    public void SetPetWindowBounds(IntRect bounds)
    {
        if (Engine.IsEmbeddedInEditor())
        {
            if (!_embeddedWarningLogged)
            {
                _embeddedWarningLogged = true;
                GD.PushWarning(
                    "ClovePet is running inside Godot's Embedded Game Window, which disables transparency, " +
                    "borderless placement, and OS window movement. Disable 'Embed Game on Next Play' in " +
                    "the Game panel menu (⋮) to run ClovePet as a floating desktop pet.");
            }

            return;
        }

        var currentPos = DisplayServer.WindowGetPosition();
        if (currentPos.X != bounds.X || currentPos.Y != bounds.Y)
        {
            DisplayServer.WindowSetPosition(new Vector2I(bounds.X, bounds.Y));
        }

        var currentSize = DisplayServer.WindowGetSize();
        if (currentSize.X != bounds.Width || currentSize.Y != bounds.Height)
        {
            DisplayServer.WindowSetSize(new Vector2I(bounds.Width, bounds.Height));
        }
    }

    public void SetPetWindowClickThrough(bool clickThrough)
    {
        Win32WindowStyles.SetClickThrough(_petWindowHandle, clickThrough);
    }

    public void ApplyPowerTier(PowerTier tier)
    {
        _currentPowerTier = tier;
        var profile = PowerTierProfile.ForTier(tier);
        Engine.MaxFps = profile.TargetFps;
        OS.LowProcessorUsageMode = profile.LowProcessorUsageMode;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnsubscribeSessionSwitchEvent();
        if (OperatingSystem.IsWindows())
        {
            foreach (var hook in _hookHandles)
            {
                if (hook != 0)
                {
                    UnhookWinEvent(hook);
                }
            }
        }

        _hookHandles.Clear();
    }

    private void InstallWinEventHooks()
    {
        if (_winEventProc is null)
        {
            return;
        }

        const uint flags = WinEventOutOfContext | WinEventSkipOwnProcess;
        RegisterHook(EventSystemForeground, EventSystemForeground, flags);
        RegisterHook(EventSystemMoveSizeEnd, EventSystemMoveSizeEnd, flags);
        RegisterHook(EventSystemMinimizeStart, EventSystemMinimizeEnd, flags);
        RegisterHook(EventSystemDesktopSwitch, EventSystemDesktopSwitch, flags);
        RegisterHook(EventObjectCreate, EventObjectHide, flags);
    }

    private void TrySubscribeSessionSwitchEvent()
    {
        try
        {
            var systemEventsType = Type.GetType("Microsoft.Win32.SystemEvents, Microsoft.Win32.SystemEvents");
            var sessionSwitchEvent = systemEventsType?.GetEvent("SessionSwitch", BindingFlags.Public | BindingFlags.Static);
            var handlerType = sessionSwitchEvent?.EventHandlerType;
            var handlerMethod = typeof(Win32DesktopPlatform).GetMethod(
                nameof(OnSystemEventsSessionSwitch),
                BindingFlags.Instance | BindingFlags.NonPublic);

            if (sessionSwitchEvent is null || handlerType is null || handlerMethod is null)
            {
                return;
            }

            var handler = Delegate.CreateDelegate(handlerType, this, handlerMethod, throwOnBindFailure: false);
            if (handler is null)
            {
                return;
            }

            sessionSwitchEvent.AddEventHandler(null, handler);
            _sessionSwitchEvent = sessionSwitchEvent;
            _sessionSwitchDelegate = handler;
        }
        catch (Exception)
        {
            // Graceful fallback: EVENT_SYSTEM_DESKTOPSWITCH WinEvent hook still tracks lock/unlock.
        }
    }

    private void UnsubscribeSessionSwitchEvent()
    {
        if (_sessionSwitchEvent is null || _sessionSwitchDelegate is null)
        {
            return;
        }

        try
        {
            _sessionSwitchEvent.RemoveEventHandler(null, _sessionSwitchDelegate);
        }
        catch (Exception)
        {
            // Ignore shutdown errors from optional SystemEvents assembly.
        }
        finally
        {
            _sessionSwitchEvent = null;
            _sessionSwitchDelegate = null;
        }
    }

    private void OnSystemEventsSessionSwitch(object? sender, EventArgs args)
    {
        if (_disposed)
        {
            return;
        }

        var reasonName = args.GetType().GetProperty("Reason")?.GetValue(args)?.ToString();
        bool? locked = reasonName switch
        {
            "SessionLock" => true,
            "SessionUnlock" => false,
            _ => null,
        };

        if (locked is not null && locked.Value != _lastSessionLocked)
        {
            _lastSessionLocked = locked.Value;
            _pendingEvents.Enqueue(new DesktopWindowEvent(
                DesktopWindowEventKind.SessionLockChanged,
                0,
                DateTimeOffset.UtcNow));
        }
    }

    private void RegisterHook(uint eventMin, uint eventMax, uint flags)
    {
        var handle = SetWinEventHook(eventMin, eventMax, 0, _winEventProc!, 0, 0, flags);
        if (handle != 0)
        {
            _hookHandles.Add(handle);
        }
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed)
        {
            return;
        }

        if (eventType == EventSystemDesktopSwitch)
        {
            var locked = QuerySessionLocked();
            if (locked != _lastSessionLocked)
            {
                _lastSessionLocked = locked;
                _pendingEvents.Enqueue(new DesktopWindowEvent(
                    DesktopWindowEventKind.SessionLockChanged,
                    0,
                    DateTimeOffset.UtcNow));
            }

            return;
        }

        if (idObject != ObjIdWindow || idChild != 0 || hwnd == 0 || hwnd == _petWindowHandle)
        {
            return;
        }

        DesktopWindowEventKind? kind = eventType switch
        {
            EventSystemForeground => DesktopWindowEventKind.ForegroundChanged,
            EventSystemMoveSizeEnd => DesktopWindowEventKind.MovedOrResized,
            EventSystemMinimizeStart => DesktopWindowEventKind.Minimized,
            EventSystemMinimizeEnd => DesktopWindowEventKind.Restored,
            EventObjectCreate or EventObjectShow => DesktopWindowEventKind.Created,
            EventObjectDestroy or EventObjectHide => DesktopWindowEventKind.Destroyed,
            _ => null,
        };

        if (kind is not null)
        {
            _pendingEvents.Enqueue(new DesktopWindowEvent(kind.Value, hwnd, DateTimeOffset.UtcNow));
        }
    }

    private IReadOnlyList<MonitorWorkArea> EnumerateMonitors()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<MonitorWorkArea>();
        }

        var monitors = new List<MonitorWorkArea>();
        EnumDisplayMonitors(
            0,
            0,
            (nint hMonitor, nint _, ref NativeRect _, nint _) =>
            {
                var info = MonitorInfoEx.Create();
                if (GetMonitorInfoW(hMonitor, ref info))
                {
                    var dpiScale = 1.0f;
                    if (GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
                    {
                        dpiScale = dpiX / 96.0f;
                    }

                    monitors.Add(new MonitorWorkArea(
                        DeviceId: info.DeviceName,
                        Bounds: info.Monitor.ToIntRect(),
                        WorkArea: info.Work.ToIntRect(),
                        DpiScale: dpiScale,
                        IsPrimary: (info.Flags & MonitorInfoPrimary) != 0));
                }

                return true;
            },
            0);

        return monitors;
    }

    private IReadOnlyList<DesktopWindowInfo> EnumerateTopLevelWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<DesktopWindowInfo>();
        }

        var foreground = GetForegroundWindow();
        var windows = new List<DesktopWindowInfo>();
        var zOrder = 0;

        EnumWindows(
            (nint hwnd, nint _) =>
            {
                var info = BuildWindowInfo(hwnd, zOrder, foreground);
                if (info is not null)
                {
                    windows.Add(info);
                    if (info.IsVisible && !info.IsMinimized)
                    {
                        zOrder++;
                    }
                }

                return true;
            },
            0);

        return windows;
    }

    private static int ComputeWindowZOrder(nint hwnd)
    {
        var zOrder = 0;
        var current = GetWindow(hwnd, GwHwndPrev);
        var steps = 0;
        while (current != 0 && steps++ < MaxZOrderWalkSteps)
        {
            if (IsWindowVisible(current) && !IsIconic(current))
            {
                zOrder++;
            }

            current = GetWindow(current, GwHwndPrev);
        }

        return zOrder;
    }

    private DesktopWindowInfo? BuildWindowInfo(nint hwnd, int zOrder, nint foregroundHandle)
    {
        var isVisible = IsWindowVisible(hwnd);
        var isMinimized = IsIconic(hwnd);
        var isCloaked = IsWindowCloaked(hwnd);
        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var isToolWindow = (exStyle & WsExToolWindow) != 0;

        GetWindowThreadProcessId(hwnd, out var pid);
        var isSelfOwned = hwnd == _petWindowHandle || pid == _currentProcessId;

        TryGetWindowBoundsInternal(hwnd, out var bounds);
        var title = GetWindowTitle(hwnd);
        var (processName, isElevated) = QueryProcessMetadata(pid);

        return new DesktopWindowInfo(
            Handle: hwnd,
            Title: title,
            ProcessName: processName,
            Bounds: bounds,
            ZOrder: zOrder,
            IsMinimized: isMinimized,
            IsForeground: hwnd == foregroundHandle,
            IsElevated: isElevated,
            IsVisible: isVisible,
            IsCloaked: isCloaked,
            IsSelfOwned: isSelfOwned,
            IsToolWindow: isToolWindow);
    }

    private static bool TryGetWindowBoundsInternal(nint hwnd, out IntRect bounds)
    {
        if (DwmGetWindowAttributeRect(hwnd, DwmwaExtendedFrameBounds, out var dwmRect, Marshal.SizeOf<NativeRect>()) == 0
            && dwmRect.Right > dwmRect.Left
            && dwmRect.Bottom > dwmRect.Top)
        {
            bounds = dwmRect.ToIntRect();
            return true;
        }

        if (GetWindowRect(hwnd, out var rawRect)
            && rawRect.Right > rawRect.Left
            && rawRect.Bottom > rawRect.Top)
        {
            bounds = rawRect.ToIntRect();
            return true;
        }

        bounds = default;
        return false;
    }

    private static bool IsWindowCloaked(nint hwnd)
    {
        return DwmGetWindowAttributeInt(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    private static bool QuerySessionLocked()
    {
        var hDesktop = OpenInputDesktop(0, false, DesktopReadObjects);
        if (hDesktop == 0)
        {
            return true;
        }

        CloseDesktop(hDesktop);
        return false;
    }

    private static unsafe string GetWindowTitle(nint hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        Span<char> buffer = length < 256 ? stackalloc char[length + 1] : new char[length + 1];
        fixed (char* ptr = buffer)
        {
            var copied = GetWindowTextW(hwnd, ptr, buffer.Length);
            return copied > 0 ? new string(ptr, 0, copied) : string.Empty;
        }
    }

    private static unsafe string GetWindowClassName(nint hwnd)
    {
        Span<char> buffer = stackalloc char[128];
        fixed (char* ptr = buffer)
        {
            var copied = GetClassNameW(hwnd, ptr, buffer.Length);
            return copied > 0 ? new string(ptr, 0, copied) : string.Empty;
        }
    }

    private static unsafe (string ProcessName, bool IsElevated) QueryProcessMetadata(uint pid)
    {
        if (pid == 0)
        {
            return (string.Empty, false);
        }

        var hProcess = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (hProcess == 0)
        {
            var accessDenied = Marshal.GetLastWin32Error() == ErrorAccessDenied;
            return (string.Empty, accessDenied);
        }

        try
        {
            uint capacity = 512;
            var buffer = new char[capacity];
            fixed (char* ptr = buffer)
            {
                if (QueryFullProcessImageNameW(hProcess, 0, ptr, ref capacity) && capacity > 0)
                {
                    var fullPath = new string(ptr, 0, (int)capacity);
                    return (Path.GetFileNameWithoutExtension(fullPath), false);
                }
            }

            return (string.Empty, false);
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    private delegate void WinEventDelegate(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref NativeRect lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly IntRect ToIntRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        public static MonitorInfoEx Create() => new()
        {
            Size = Marshal.SizeOf<MonitorInfoEx>(),
            DeviceName = string.Empty,
        };
    }

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hWinEventHook);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll")]
    private static extern unsafe int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern unsafe int GetClassNameW(nint hWnd, char* lpClassName, int nMaxCount);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeInt(nint hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeRect(nint hwnd, int dwAttribute, out NativeRect pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, char* lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint OpenInputDesktop(uint dwFlags, [MarshalAs(UnmanagedType.Bool)] bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint hDesktop);
}
