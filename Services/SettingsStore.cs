using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using SmartLiveWallpaper.Models;

namespace SmartLiveWallpaper.Services;

/// <summary>
/// Manages persistent settings, media imports, original wallpaper backup, startup registration, and GPU preference.
/// </summary>
public static class SettingsStore
{
    public static readonly string DataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SmartLiveWallpaper");

    public static readonly string MediaRoot = Path.Combine(DataRoot, "media");
    public static readonly string ConfigPath = Path.Combine(DataRoot, "settings.json");
    public static readonly string LogPath = Path.Combine(DataRoot, "app.log");

    public static readonly string InstalledExePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "SmartLiveWallpaper",
        "SmartLiveWallpaper.exe");

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "SmartLiveWallpaper";
    private const string GpuPrefsKeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
            {
                var prev = LogPath + ".old";
                File.Move(LogPath, prev, true);
            }
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never crash the application.
        }
    }

    public static AppSettings Load()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(MediaRoot);

        AppSettings settings = new();
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            Log($"Failed to read settings.json, using defaults: {ex.Message}");
            settings = new AppSettings();
        }

        settings.MigrateLegacyIfNeeded();
        BackupOriginalWallpaperIfNeeded(settings);
        EnsureIntegratedGpuPreference();
        SyncStartupRegistryIfEnabled(settings);
        Save(settings);
        return settings;
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(DataRoot);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, ConfigPath, true);
    }

    public static void BackupOriginalWallpaperIfNeeded(AppSettings settings)
    {
        if (!string.IsNullOrEmpty(settings.OriginalWallpaperPath) && File.Exists(settings.OriginalWallpaperPath))
            return;

        try
        {
            var sb = new System.Text.StringBuilder(32768);
            if (NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
            {
                var current = sb.ToString();
                if (!string.IsNullOrEmpty(current) && File.Exists(current))
                {
                    var ext = Path.GetExtension(current);
                    if (string.IsNullOrEmpty(ext)) ext = ".png";
                    var backupCopy = Path.Combine(DataRoot, "original" + ext);
                    if (!string.Equals(Path.GetFullPath(current), Path.GetFullPath(backupCopy), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(current, backupCopy, true);
                    }
                    settings.OriginalWallpaperPath = backupCopy;
                }
            }

            using var desktopKey = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", false);
            if (desktopKey != null)
            {
                settings.OriginalWallpaperStyle = desktopKey.GetValue("WallpaperStyle")?.ToString() ?? "10";
                settings.OriginalTileWallpaper = desktopKey.GetValue("TileWallpaper")?.ToString() ?? "0";
            }

            Log($"Backed up original wallpaper: {settings.OriginalWallpaperPath} (Style={settings.OriginalWallpaperStyle}, Tile={settings.OriginalTileWallpaper})");
        }
        catch (Exception ex)
        {
            Log($"Failed to backup original wallpaper: {ex.Message}");
        }
    }

    public static string ImportMedia(string sourcePath, string prefix, string? previousManagedPath = null)
    {
        Directory.CreateDirectory(MediaRoot);
        var ext = Path.GetExtension(sourcePath);
        var dest = Path.Combine(MediaRoot, $"{prefix}-{Guid.NewGuid():N}{ext}");
        File.Copy(sourcePath, dest, true);

        CleanupSupersededFile(previousManagedPath, dest);
        return dest;
    }

    public static void CleanupSupersededFile(string? oldPath, string? keepPath = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(oldPath)) return;
            if (string.Equals(oldPath, keepPath, StringComparison.OrdinalIgnoreCase)) return;

            var fullOld = Path.GetFullPath(oldPath);
            var fullMedia = Path.GetFullPath(MediaRoot);
            var fullRoot = Path.GetFullPath(DataRoot);

            if ((fullOld.StartsWith(fullMedia, StringComparison.OrdinalIgnoreCase) ||
                 (fullOld.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) &&
                  !Path.GetFileName(fullOld).StartsWith("original", StringComparison.OrdinalIgnoreCase))) &&
                File.Exists(fullOld))
            {
                File.Delete(fullOld);
            }
        }
        catch
        {
            // File may still be releasing handles; ignore cleanup errors.
        }
    }

    public static string GetTargetStartupExePath()
    {
        if (File.Exists(InstalledExePath))
            return InstalledExePath;
        return Environment.ProcessPath ?? InstalledExePath;
    }

    public static void SetStartupEnabled(AppSettings settings, bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enable)
        {
            var exe = GetTargetStartupExePath();
            key.SetValue(RunValueName, $"\"{exe}\" --silent");
            Log($"Enabled Windows startup: \"{exe}\" --silent");
        }
        else
        {
            key.DeleteValue(RunValueName, false);
            Log("Disabled Windows startup.");
        }

        settings.RunAtStartup = enable;
        Save(settings);
    }

    public static void SyncStartupRegistryIfEnabled(AppSettings settings)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return;

            var existing = key.GetValue(RunValueName)?.ToString();
            var desired = $"\"{GetTargetStartupExePath()}\" --silent";
            // Setup can register startup before the first settings file exists.
            if (string.Equals(existing, desired, StringComparison.OrdinalIgnoreCase))
                settings.RunAtStartup = true;
            else if (settings.RunAtStartup)
                key.SetValue(RunValueName, desired);
        }
        catch (Exception ex)
        {
            Log($"Failed to sync startup registry: {ex.Message}");
        }
    }

    /// <summary>
    /// Hints Windows Graphics Settings to run SmartLiveWallpaper on the power-saving GPU (Intel iGPU)
    /// instead of waking the discrete NVIDIA RTX GPU.
    /// </summary>
    public static void EnsureIntegratedGpuPreference()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(GpuPrefsKeyPath);
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                key.SetValue(exe, "GpuPreference=1;");
            if (File.Exists(InstalledExePath) && !string.Equals(exe, InstalledExePath, StringComparison.OrdinalIgnoreCase))
                key.SetValue(InstalledExePath, "GpuPreference=1;");
        }
        catch (Exception ex)
        {
            Log($"Could not set integrated GPU preference: {ex.Message}");
        }
    }
}
