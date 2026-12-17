using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SmartLiveWallpaper.Models;
using SmartLiveWallpaper.Services;

namespace SmartLiveWallpaper.Worker;

/// <summary>
/// Isolated video playback worker process. Hosts a MediaElement inside the desktop WorkerW layer
/// and is terminated completely during gaming or battery saver mode to free all GPU/VRAM/RAM/CPU.
/// </summary>
public static class VideoWorker
{
    public static int Run(string[] args, Application app)
    {
        if (args.Length < 6)
            return 1;

        string videoPath = args[1];
        if (!int.TryParse(args[2], out int controllerPid))
            return 1;

        bool soundEnabled = string.Equals(args[3], "sound", StringComparison.OrdinalIgnoreCase);
        int volume = int.TryParse(args[4], out int parsedVol) ? Math.Clamp(parsedVol, 0, 100) : 30;
        if (!Enum.TryParse<WallpaperScaleMode>(args[5], true, out var scaleMode))
            scaleMode = WallpaperScaleMode.Fill;

        SettingsStore.EnsureIntegratedGpuPreference();

        IntPtr parent = WallpaperManager.FindDesktopWorkerWindow();
        if (parent == IntPtr.Zero)
        {
            SettingsStore.Log("VideoWorker could not locate desktop WorkerW window.");
            return 2;
        }

        using var cts = new CancellationTokenSource();

        var media = new MediaElement
        {
            Source = new Uri(videoPath),
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            IsMuted = !soundEnabled,
            Volume = volume / 100.0,
            Stretch = WallpaperManager.ToWpfStretch(scaleMode),
            IsHitTestVisible = false
        };

        var window = new Window
        {
            Title = "SmartLiveWallpaper.Worker",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            IsHitTestVisible = false,
            Background = Brushes.Black,
            Content = media
        };

        IntPtr hwnd = IntPtr.Zero;

        void ResizeToParent()
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(parent))
                return;

            if (NativeMethods.GetClientRect(parent, out var rect))
            {
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w > 0 && h > 0)
                {
                    NativeMethods.MoveWindow(hwnd, 0, 0, w, h, true);
                    return;
                }
            }

            NativeMethods.MoveWindow(
                hwnd,
                0,
                0,
                (int)Math.Max(1, SystemParameters.VirtualScreenWidth),
                (int)Math.Max(1, SystemParameters.VirtualScreenHeight),
                true);
        }

        window.SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(window).Handle;
            int style = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE);
            style = (style & ~NativeMethods.WS_POPUP) | NativeMethods.WS_CHILD;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_STYLE, style);

            int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            exStyle = (exStyle & ~NativeMethods.WS_EX_APPWINDOW) | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

            NativeMethods.SetParent(hwnd, parent);
            ResizeToParent();
        };

        media.MediaEnded += (_, _) =>
        {
            media.Position = TimeSpan.Zero;
            media.Play();
        };

        media.MediaFailed += (_, e) =>
        {
            SettingsStore.Log($"VideoWorker MediaFailed: {e.ErrorException?.Message}");
            cts.Cancel();
            app.Shutdown(3);
        };

        void OnDisplayChanged(object? s, EventArgs e) => app.Dispatcher.BeginInvoke(ResizeToParent);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;

        WorkerIpc.StartWorkerCommandServer(Environment.ProcessId, cts.Token, cmd =>
        {
            app.Dispatcher.BeginInvoke(() =>
            {
                var parts = cmd.Split('|');
                if (parts.Length == 0) return;

                switch (parts[0])
                {
                    case "AUDIO" when parts.Length >= 3:
                        bool snd = string.Equals(parts[1], "sound", StringComparison.OrdinalIgnoreCase);
                        int vol = int.TryParse(parts[2], out int v) ? Math.Clamp(v, 0, 100) : 30;
                        media.IsMuted = !snd;
                        media.Volume = vol / 100.0;
                        break;

                    case "SCALE" when parts.Length >= 2:
                        if (Enum.TryParse<WallpaperScaleMode>(parts[1], true, out var nextScale))
                            media.Stretch = WallpaperManager.ToWpfStretch(nextScale);
                        break;

                    case "RESIZE":
                        ResizeToParent();
                        break;

                    case "STOP":
                        cts.Cancel();
                        media.Stop();
                        media.Close();
                        app.Shutdown(0);
                        break;
                }
            });
        });

        var watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        watchdog.Tick += (_, _) =>
        {
            if (!NativeMethods.IsWindow(parent))
            {
                SettingsStore.Log("Desktop WorkerW handle destroyed (Explorer restart?). Exiting worker.");
                cts.Cancel();
                app.Shutdown(4);
                return;
            }

            try
            {
                using var parentProc = Process.GetProcessById(controllerPid);
                if (parentProc.HasExited)
                {
                    cts.Cancel();
                    app.Shutdown(0);
                }
            }
            catch
            {
                cts.Cancel();
                app.Shutdown(0);
            }
        };
        watchdog.Start();

        app.Exit += (_, _) =>
        {
            watchdog.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            cts.Cancel();
            try
            {
                media.Stop();
                media.Close();
            }
            catch { }
        };

        window.Show();
        media.Play();
        app.Run();
        return Environment.ExitCode;
    }
}
