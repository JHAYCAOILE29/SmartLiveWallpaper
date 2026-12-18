using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using SmartLiveWallpaper.Services;
using static SmartLiveWallpaper.Services.NativeMethods;

namespace SmartLiveWallpaper.Worker;

/// <summary>Owns only the worker's windows. Explorer owns the desktop, icons and background.</summary>
internal sealed class DesktopHost : IDisposable
{
    private readonly IntPtr _desktop;
    private readonly IntPtr _icons;
    private IntPtr _layer;
    private IntPtr _video;
    private IntPtr Parent => _layer != IntPtr.Zero ? _layer : _desktop;

    public DesktopHost()
    {
        (_desktop, _icons) = WallpaperManager.FindDesktopHost();
        if (_desktop == IntPtr.Zero)
            throw new InvalidOperationException("Desktop wallpaper host was not found.");
    }

    public void Attach(IntPtr video)
    {
        _video = video;
        if (_icons != IntPtr.Zero)
        {
            // Progman has WS_EX_NOREDIRECTIONBITMAP. WPF manages its own extended
            // styles, so give its ordinary HWND a separate opaque layered surface.
            _layer = CreateWindowEx(WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
                "Static", "SmartLiveWallpaper.Layer",
                WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS | SS_BLACKRECT,
                0, 0, 1, 1, _desktop, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Check(_layer != IntPtr.Zero, "CreateWindowEx(layer)");
            Check(SetLayeredWindowAttributes(_layer, 0, 255, LWA_ALPHA), "SetLayeredWindowAttributes");
        }

        int style = (GetWindowLong(video, GWL_STYLE) & ~WS_POPUP) | WS_CHILD;
        int exStyle = (GetWindowLong(video, GWL_EXSTYLE) & ~WS_EX_APPWINDOW) |
                      WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetStyle(GWL_STYLE, style);
        SetStyle(GWL_EXSTYLE, exStyle);
        IntPtr previous = SetParent(video, Parent);
        int error = Marshal.GetLastWin32Error();
        if ((previous == IntPtr.Zero && error != 0) || GetParent(video) != Parent)
            throw new Win32Exception(error, $"SetParent to 0x{Parent:X} failed (Win32 {error}).");

        Resize();
        SettingsStore.Log($"Desktop host={GetClassNameSafe(_desktop)} 0x{_desktop:X}, icons=0x{_icons:X}, " +
            $"layer=0x{_layer:X}, video=0x{video:X}, DPI={GetDpiForWindow(video)}, " +
            $"style=0x{GetWindowLong(video, GWL_STYLE):X8}, ex=0x{GetWindowLong(video, GWL_EXSTYLE):X8}.");
    }

    public void Resize()
    {
        Check(GetClientRect(_desktop, out var bounds), "GetClientRect(desktop)");
        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Desktop has no usable client area.");

        const uint flags = SWP_NOACTIVATE | SWP_SHOWWINDOW;
        if (_layer != IntPtr.Zero)
            Check(SetWindowPos(_layer, _icons, 0, 0, width, height, flags), "SetWindowPos(layer)");
        Check(SetWindowPos(_video, HWND_TOP, 0, 0, width, height, flags | SWP_FRAMECHANGED),
            "SetWindowPos(video)");
        if (!IsCurrent())
            throw new InvalidOperationException("Desktop parent, Z-order, visibility or playback bounds are invalid.");
        SettingsStore.Log($"Wallpaper positioned at client (0,0), {width}x{height} physical pixels.");
    }

    public bool IsCurrent()
    {
        if (_layer != IntPtr.Zero &&
            (GetParent(_layer) != _desktop || GetParent(_icons) != _desktop ||
             GetWindow(_icons, GW_HWNDNEXT) != _layer ||
             FindWindowEx(_desktop, _layer, "WorkerW", null) == IntPtr.Zero ||
             (GetWindowLong(_layer, GWL_EXSTYLE) & WS_EX_LAYERED) == 0))
            return false;

        return IsWindowVisible(_video) && GetParent(_video) == Parent &&
               (GetWindowLong(_video, GWL_STYLE) & WS_CHILD) != 0 &&
               GetWindowRect(_desktop, out var desktop) && GetWindowRect(_video, out var video) &&
               video.Left == desktop.Left && video.Top == desktop.Top &&
               video.Right == desktop.Right && video.Bottom == desktop.Bottom;
    }

    private void SetStyle(int index, int value)
    {
        int previous = SetWindowLong(_video, index, value);
        Check(previous != 0 || Marshal.GetLastWin32Error() == 0, $"SetWindowLong({index})");
    }

    private static void Check(bool success, string operation)
    {
        if (success) return;
        int error = Marshal.GetLastWin32Error();
        throw new Win32Exception(error, $"{operation} failed (Win32 {error}).");
    }

    public void Dispose()
    {
        if (_layer != IntPtr.Zero && IsWindow(_layer) && !DestroyWindow(_layer))
            SettingsStore.Log($"DestroyWindow(layer) failed: Win32 {Marshal.GetLastWin32Error()}.");
        _layer = IntPtr.Zero;
    }
}
