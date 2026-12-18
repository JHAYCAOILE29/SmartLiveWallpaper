using System;
using System.Collections.Generic;
using System.Linq;

namespace SmartLiveWallpaper.Models;

public enum WallpaperScaleMode
{
    Fill,
    Fit,
    Stretch
}

/// <summary>
/// Persisted application configuration stored in %LOCALAPPDATA%\SmartLiveWallpaper\settings.json.
/// </summary>
public sealed class AppSettings
{
    public static readonly string[] DefaultGames =
    {
        "dota2.exe",
        "League of Legends.exe",
        "VALORANT-Win64-Shipping.exe",
        "GenshinImpact.exe",
        "RobloxPlayerBeta.exe",
        "GTA5.exe",
        "cs2.exe"
    };

    public bool Enabled { get; set; } = true;
    public string VideoPath { get; set; } = string.Empty;
    public string StaticImagePath { get; set; } = string.Empty;
    public string StaticSource { get; set; } = "auto";
    public WallpaperScaleMode ScaleMode { get; set; } = WallpaperScaleMode.Fill;

    public bool AudioEnabled { get; set; } = false;
    public int Volume { get; set; } = 30;

    public bool GamingModeEnabled { get; set; } = true;
    public bool BatterySaverEnabled { get; set; } = true;
    public bool RunAtStartup { get; set; } = false;

    public List<string> GameExecutables { get; set; } = new(DefaultGames);

    public string OriginalWallpaperPath { get; set; } = string.Empty;
    public string OriginalWallpaperStyle { get; set; } = "10";
    public string OriginalTileWallpaper { get; set; } = "0";

    // Legacy v1 compatibility fields (read-only migration support)
    public bool? Audio { get; set; }
    public string? Video { get; set; }
    public string? Image { get; set; }
    public string? Original { get; set; }
    public bool? Battery { get; set; }
    public bool? Gaming { get; set; }
    public bool? Startup { get; set; }
    public string? Games { get; set; }

    public AppSettings Clone() => new()
    {
        Enabled = Enabled,
        VideoPath = VideoPath,
        StaticImagePath = StaticImagePath,
        StaticSource = StaticSource,
        ScaleMode = ScaleMode,
        AudioEnabled = AudioEnabled,
        Volume = Volume,
        GamingModeEnabled = GamingModeEnabled,
        BatterySaverEnabled = BatterySaverEnabled,
        RunAtStartup = RunAtStartup,
        GameExecutables = GameExecutables == null ? new List<string>() : new List<string>(GameExecutables),
        OriginalWallpaperPath = OriginalWallpaperPath,
        OriginalWallpaperStyle = OriginalWallpaperStyle,
        OriginalTileWallpaper = OriginalTileWallpaper,
        Audio = Audio,
        Video = Video,
        Image = Image,
        Original = Original,
        Battery = Battery,
        Gaming = Gaming,
        Startup = Startup,
        Games = Games
    };

    public void MigrateLegacyIfNeeded()
    {
        if (Audio.HasValue) { AudioEnabled = Audio.Value; Audio = null; }
        if (!string.IsNullOrEmpty(Video) && string.IsNullOrEmpty(VideoPath)) { VideoPath = Video; Video = null; }
        if (!string.IsNullOrEmpty(Image) && string.IsNullOrEmpty(StaticImagePath)) { StaticImagePath = Image; Image = null; }
        if (!string.IsNullOrEmpty(Original) && string.IsNullOrEmpty(OriginalWallpaperPath)) { OriginalWallpaperPath = Original; Original = null; }
        if (Battery.HasValue) { BatterySaverEnabled = Battery.Value; Battery = null; }
        if (Gaming.HasValue) { GamingModeEnabled = Gaming.Value; Gaming = null; }
        if (Startup.HasValue) { RunAtStartup = Startup.Value; Startup = null; }

        if (!string.IsNullOrWhiteSpace(Games))
        {
            var parsed = Games.Split(new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(NormalizeExeName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (parsed.Count > 0)
                GameExecutables = parsed;
            Games = null;
        }

        if (GameExecutables == null || GameExecutables.Count == 0)
        {
            GameExecutables = new List<string>(DefaultGames);
        }
        else
        {
            GameExecutables = GameExecutables
                .Select(NormalizeExeName)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        Volume = Math.Clamp(Volume, 0, 100);
    }

    public static string NormalizeExeName(string raw)
    {
        var trimmed = raw.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed)) return string.Empty;
        var file = System.IO.Path.GetFileName(trimmed);
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file : file + ".exe";
    }
}
