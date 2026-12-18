using System;
using System.Diagnostics;
using System.IO;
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
/// Isolated video playback worker process. Hosts a MediaElement behind the desktop icons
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

        try
        {
            using var host = new DesktopHost();
            return Play(app, host, videoPath, controllerPid, soundEnabled, volume, scaleMode);
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"VideoWorker failed: {ex}");
            WorkerIpc.SendWorkerStatus(controllerPid, Environment.ProcessId, $"ERROR|{ex.Message}");
            return 6;
        }
    }

    private static int Play(Application app, DesktopHost host, string videoPath, int controllerPid,
        bool soundEnabled, int volume, WallpaperScaleMode scaleMode)
    {
        using var cts = new CancellationTokenSource();

        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            SpeedRatio = 1.0,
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
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            Width = Math.Max(1, SystemParameters.VirtualScreenWidth),
            Height = Math.Max(1, SystemParameters.VirtualScreenHeight),
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            IsHitTestVisible = false,
            Background = Brushes.Black,
            Content = media
        };

        bool opened = false;
        bool playing = false;
        var progress = Stopwatch.StartNew();
        TimeSpan lastPosition = TimeSpan.Zero;

        void Fail(string message)
        {
            if (cts.IsCancellationRequested) return;
            cts.Cancel();
            SettingsStore.Log($"VideoWorker: {message}");
            WorkerIpc.SendWorkerStatus(controllerPid, Environment.ProcessId, $"ERROR|{message}");
            app.Shutdown(3);
        }

        using var hevc = HevcPlayback.IsHevc(videoPath) ? new HevcPlayback(() => opened = true, Fail) : null;
        var handle = new WindowInteropHelper(window).EnsureHandle();

        void ResizeToParent()
        {
            if (cts.IsCancellationRequested) return;
            try
            {
                host.Resize();
                hevc?.Resize(handle, scaleMode);
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        media.MediaEnded += (_, _) =>
        {
            media.Position = TimeSpan.Zero;
            media.Play();
        };

        media.MediaOpened += (_, _) =>
        {
            if (!media.HasVideo || media.NaturalVideoWidth <= 0 || media.NaturalVideoHeight <= 0)
            {
                Fail("MediaOpened without a decodable video track.");
                return;
            }

            opened = true;
            SettingsStore.Log($"MediaOpened: {media.NaturalVideoWidth}x{media.NaturalVideoHeight}, " +
                $"audio={media.HasAudio}, WPF tier={RenderCapability.Tier >> 16}.");
        };

        window.Loaded += (_, _) =>
        {
            if (!host.IsCurrent()) ResizeToParent();
            if (cts.IsCancellationRequested) return;
            WorkerIpc.SendWorkerStatus(controllerPid, Environment.ProcessId, "ATTACHED");
            SettingsStore.Log($"Desktop playback element loaded; opening {Path.GetFileName(videoPath)}.");
            if (hevc != null)
            {
                try { hevc.Start(handle, videoPath, scaleMode, soundEnabled, volume); }
                catch (Exception ex) { Fail(ex.Message); }
                return;
            }
            media.Source = new Uri(videoPath);
            media.Play();
        };

        media.MediaFailed += (_, e) => Fail($"MediaFailed: {e.ErrorException?.Message ?? "Unknown media error"}");

        host.Attach(handle);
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
                        hevc?.SetAudio(snd, vol);
                        SettingsStore.Log($"Worker audio: muted={media.IsMuted}, volume={media.Volume:P0}.");
                        break;

                    case "SCALE" when parts.Length >= 2:
                        if (Enum.TryParse<WallpaperScaleMode>(parts[1], true, out var nextScale))
                        {
                            scaleMode = nextScale;
                            hevc?.Resize(handle, scaleMode);
                            media.Stretch = WallpaperManager.ToWpfStretch(nextScale);
                        }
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

        var watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        watchdog.Tick += (_, _) =>
        {
            if (!host.IsCurrent()) ResizeToParent();
            if (cts.IsCancellationRequested) return;
            var position = hevc?.Position ?? media.Position;
            if (opened && position != lastPosition)
            {
                lastPosition = position;
                progress.Restart();
                if (!playing)
                {
                    playing = true;
                    watchdog.Interval = TimeSpan.FromSeconds(2.5);
                    SettingsStore.Log($"Playback advancing at {lastPosition.TotalMilliseconds:F0} ms; " +
                        $"WPF client={window.ActualWidth:F1}x{window.ActualHeight:F1} DIPs.");
                    WorkerIpc.SendWorkerStatus(controllerPid, Environment.ProcessId, "PLAYING");
                }
            }
            else if (progress.Elapsed > TimeSpan.FromSeconds(12))
            {
                Fail(opened ? "Video playback stopped advancing." : "Video open timed out.");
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
        return app.Run();
    }
}
