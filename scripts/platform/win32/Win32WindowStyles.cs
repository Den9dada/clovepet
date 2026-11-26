using System;
using System.Runtime.InteropServices;
using ClovePet.Core.Geometry;

namespace ClovePet.Platform.Win32;

/// <summary>
/// Win32 extended window style helpers for hiding the Pet window from the taskbar/Alt-Tab
/// (<c>WS_EX_TOOLWINDOW</c>) and toggling per-pixel mouse click-through (<c>WS_EX_TRANSPARENT</c>).
/// </summary>
public static partial class Win32WindowStyles
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;
    private const long WsExLayered = 0x00080000L;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    public static void ApplyToolWindowStyle(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
        {
            return;
        }

        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        style = (style | WsExToolWindow | WsExLayered) & ~WsExAppWindow;
        SetWindowLongPtr(hwnd, GwlExStyle, new nint(style));
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
    }

    public static void SetClickThrough(nint hwnd, bool clickThrough)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0)
        {
            return;
        }

        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var updated = clickThrough
            ? style | WsExLayered | WsExTransparent
            : (style | WsExLayered) & ~WsExTransparent;

        if (updated != style)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new nint(updated));
        }
    }

    public static bool TryGetCursorScreenPosition(out IntPoint position)
    {
        if (OperatingSystem.IsWindows() && GetCursorPos(out var nativePoint))
        {
            position = new IntPoint(nativePoint.X, nativePoint.Y);
            return true;
        }

        position = default;
        return false;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint lpPoint);
}
