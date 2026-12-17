using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SmartLiveWallpaper.Models;

namespace SmartLiveWallpaper.Services;

/// <summary>
/// Handles static wallpaper switching, original wallpaper restoration, Windows 10/11 WorkerW
/// desktop host resolution, and automatic MP4 frame extraction.
/// </summary>
public static class WallpaperManager
{
    public static bool ApplyStaticWallpaper(string imagePath, WallpaperScaleMode scaleMode)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return false;

        try
        {
            var (style, tile) = scaleMode switch
            {
                WallpaperScaleMode.Fill => ("10", "0"),
                WallpaperScaleMode.Fit => ("6", "0"),
                WallpaperScaleMode.Stretch => ("2", "0"),
                _ => ("10", "0")
            };

            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true);
            if (key != null)
            {
                key.SetValue("WallpaperStyle", style);
                key.SetValue("TileWallpaper", tile);
            }

            return NativeMethods.SetDeskWallpaper(
                NativeMethods.SPI_SETDESKWALLPAPER,
                0,
                imagePath,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"ApplyStaticWallpaper failed: {ex.Message}");
            return false;
        }
    }

    public static void RestoreOriginalWallpaper(AppSettings settings)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true);
            if (key != null)
            {
                key.SetValue("WallpaperStyle", string.IsNullOrEmpty(settings.OriginalWallpaperStyle) ? "10" : settings.OriginalWallpaperStyle);
                key.SetValue("TileWallpaper", string.IsNullOrEmpty(settings.OriginalTileWallpaper) ? "0" : settings.OriginalTileWallpaper);
            }

            if (!string.IsNullOrWhiteSpace(settings.OriginalWallpaperPath) && File.Exists(settings.OriginalWallpaperPath))
            {
                NativeMethods.SetDeskWallpaper(
                    NativeMethods.SPI_SETDESKWALLPAPER,
                    0,
                    settings.OriginalWallpaperPath,
                    NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
            }
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"RestoreOriginalWallpaper failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Resolves the desktop WorkerW window behind desktop icons across Windows 10 and Windows 11 (including 24H2/25H2).
    /// </summary>
    public static IntPtr FindDesktopWorkerWindow()
    {
        IntPtr progman = NativeMethods.FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
            return IntPtr.Zero;

        // 0x052C with (0xD, 0x1) prompts Explorer to create the desktop WorkerW layer on Windows 10 and 11 24H2+.
        NativeMethods.SendMessageTimeout(
            progman,
            0x052C,
            new IntPtr(0xD),
            new IntPtr(0x1),
            NativeMethods.SMTO_NORMAL,
            1000,
            out _);

        IntPtr workerW = IntPtr.Zero;

        // Case A: Classic Windows 10 / Windows 11 <= 23H2 (top-level WorkerW sibling after SHELLDLL_DefView host).
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            IntPtr shellView = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero)
            {
                workerW = NativeMethods.FindWindowEx(IntPtr.Zero, hwnd, "WorkerW", null);
                if (workerW != IntPtr.Zero)
                    return false;
            }
            return true;
        }, IntPtr.Zero);

        if (workerW != IntPtr.Zero)
            return workerW;

        // Retry with classic (0, 0) wParam/lParam if first call didn't spawn WorkerW.
        NativeMethods.SendMessageTimeout(
            progman,
            0x052C,
            IntPtr.Zero,
            IntPtr.Zero,
            NativeMethods.SMTO_NORMAL,
            1000,
            out _);

        // Case B: Windows 11 24H2+ / 26100+ raised desktop (WorkerW is created as a child of Progman behind SHELLDLL_DefView).
        IntPtr progmanShellView = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (progmanShellView != IntPtr.Zero)
        {
            IntPtr childWorker = NativeMethods.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
            if (childWorker != IntPtr.Zero)
            {
                NativeMethods.ShowWindow(childWorker, NativeMethods.SW_SHOWNOACTIVATE);
                NativeMethods.SetWindowPos(
                    childWorker,
                    progmanShellView,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                return childWorker;
            }
        }

        // Last-chance top-level re-check after (0,0) message.
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            IntPtr shellView = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero)
            {
                workerW = NativeMethods.FindWindowEx(IntPtr.Zero, hwnd, "WorkerW", null);
                if (workerW != IntPtr.Zero)
                    return false;
            }
            return true;
        }, IntPtr.Zero);

        return workerW;
    }

    /// <summary>
    /// Extracts a static PNG thumbnail from an MP4 video reliably using Shell IShellItemImageFactory,
    /// falling back to WPF MediaPlayer frame rendering if needed.
    /// </summary>
    public static string? ExtractAutomaticFrame(string videoPath, string? previousAutoPath = null)
    {
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            return null;

        Directory.CreateDirectory(SettingsStore.MediaRoot);
        string dest = Path.Combine(SettingsStore.MediaRoot, $"auto-frame-{Guid.NewGuid():N}.png");

        // Primary path: Windows Shell Media Foundation thumbnailer (fast, hardware-friendly, avoids WPF black frame).
        if (TryExtractViaShellThumbnail(videoPath, dest))
        {
            SettingsStore.CleanupSupersededFile(previousAutoPath, dest);
            return dest;
        }

        // Fallback path: STA WPF MediaPlayer render.
        if (TryExtractViaMediaPlayer(videoPath, dest))
        {
            SettingsStore.CleanupSupersededFile(previousAutoPath, dest);
            return dest;
        }

        return null;
    }

    private static bool TryExtractViaShellThumbnail(string videoPath, string destPng)
    {
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            Guid iid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            NativeMethods.SHCreateItemFromParsingName(videoPath, IntPtr.Zero, iid, out var factory);
            // SIIGBF_BIGGERSIZEOK (0x01) | SIIGBF_THUMBNAILONLY (0x08)
            var size = new NativeMethods.SIZE { cx = 1920, cy = 1080 };
            factory.GetImage(size, 0x09, out hBitmap);
            if (hBitmap == IntPtr.Zero)
                return false;

            using var bmp = Image.FromHbitmap(hBitmap);
            if (bmp.Width <= 0 || bmp.Height <= 0)
                return false;

            bmp.Save(destPng, ImageFormat.Png);
            return File.Exists(destPng) && new FileInfo(destPng).Length > 0;
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"Shell thumbnail extraction fallback triggered: {ex.Message}");
            return false;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(hBitmap);
        }
    }

    private static bool TryExtractViaMediaPlayer(string videoPath, string destPng)
    {
        bool success = false;
        using var done = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            var player = new MediaPlayer { IsMuted = true, ScrubbingEnabled = true };
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;

            player.MediaOpened += async (_, _) =>
            {
                try
                {
                    var duration = player.NaturalDuration.HasTimeSpan
                        ? player.NaturalDuration.TimeSpan
                        : TimeSpan.FromSeconds(2);
                    var target = duration.TotalSeconds > 2.0
                        ? TimeSpan.FromSeconds(Math.Min(2.0, duration.TotalSeconds * 0.15))
                        : TimeSpan.Zero;

                    player.Play();
                    player.Position = target;
                    await Task.Delay(350);
                    player.Pause();
                    await Task.Delay(120);

                    int w = player.NaturalVideoWidth;
                    int h = player.NaturalVideoHeight;
                    if (w > 0 && h > 0)
                    {
                        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                        var dv = new DrawingVisual();
                        using (var dc = dv.RenderOpen())
                        {
                            dc.DrawVideo(player, new Rect(0, 0, w, h));
                        }
                        rtb.Render(dv);

                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(rtb));
                        using var fs = File.Create(destPng);
                        encoder.Save(fs);
                        success = File.Exists(destPng) && new FileInfo(destPng).Length > 0;
                    }
                }
                catch (Exception ex)
                {
                    SettingsStore.Log($"MediaPlayer frame extraction failed: {ex.Message}");
                }
                finally
                {
                    player.Close();
                    dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                }
            };

            player.MediaFailed += (_, _) =>
            {
                player.Close();
                dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
            };

            player.Open(new Uri(videoPath));
            System.Windows.Threading.Dispatcher.Run();
            done.Set();
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        done.Wait(TimeSpan.FromSeconds(8));
        return success;
    }

    public static System.Windows.Media.Stretch ToWpfStretch(WallpaperScaleMode mode) => mode switch
    {
        WallpaperScaleMode.Fill => System.Windows.Media.Stretch.UniformToFill,
        WallpaperScaleMode.Fit => System.Windows.Media.Stretch.Uniform,
        WallpaperScaleMode.Stretch => System.Windows.Media.Stretch.Fill,
        _ => System.Windows.Media.Stretch.UniformToFill
    };
}
