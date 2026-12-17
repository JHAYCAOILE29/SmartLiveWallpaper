using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace SmartLiveWallpaper.Services;

/// <summary>
/// Detects registered game executables using event-driven WinEvent hooks with lightweight
/// Toolhelp32 snapshot fallback polling. Never opens game handles or injects into processes.
/// </summary>
public sealed class GameMonitor : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _fallbackTimer;
    private readonly DispatcherTimer _coalesceTimer;
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private IntPtr _foregroundHook;
    private IntPtr _showHook;
    private HashSet<string> _targets = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event Action? StateMayHaveChanged;

    public GameMonitor(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventDelegate = OnWinEvent;

        _coalesceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _coalesceTimer.Tick += (_, _) =>
        {
            _coalesceTimer.Stop();
            StateMayHaveChanged?.Invoke();
        };

        _fallbackTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _fallbackTimer.Tick += (_, _) => StateMayHaveChanged?.Invoke();
    }

    public void UpdateTargets(IEnumerable<string> executables)
    {
        var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var exe in executables)
        {
            var trimmed = exe.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                next.Add(trimmed);
        }
        _targets = next;
    }

    public void Start()
    {
        if (_foregroundHook == IntPtr.Zero)
        {
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        if (_showHook == IntPtr.Zero)
        {
            _showHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_CREATE,
                NativeMethods.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _winEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        _fallbackTimer.Start();
    }

    public string? FindRunningGame()
    {
        if (_targets.Count == 0)
            return null;

        IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            return null;

        try
        {
            var entry = new NativeMethods.PROCESSENTRY32
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32>()
            };

            if (!NativeMethods.Process32First(snapshot, ref entry))
                return null;

            do
            {
                if (!string.IsNullOrEmpty(entry.szExeFile) && _targets.Contains(entry.szExeFile))
                    return entry.szExeFile;
            }
            while (NativeMethods.Process32Next(snapshot, ref entry));
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }

        return null;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        // Only react to top-level window events (OBJID_WINDOW == 0, CHILDID_SELF == 0).
        if (_disposed || idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero)
            return;

        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && !_coalesceTimer.IsEnabled)
                _coalesceTimer.Start();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _fallbackTimer.Stop();
        _coalesceTimer.Stop();

        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }
        if (_showHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_showHook);
            _showHook = IntPtr.Zero;
        }
    }
}
