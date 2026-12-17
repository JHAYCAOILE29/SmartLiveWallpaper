param(
    [switch]$PurgeData,
    [switch]$Silent
)

$ErrorActionPreference = 'SilentlyContinue'

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\SmartLiveWallpaper'
$dataDir = Join-Path $env:LOCALAPPDATA 'SmartLiveWallpaper'
$exePath = Join-Path $installDir 'SmartLiveWallpaper.exe'
$settingsPath = Join-Path $dataDir 'settings.json'
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'SmartLiveWallpaper.lnk'

Write-Host 'Stopping SmartLiveWallpaper...'
Get-Process -Name 'SmartLiveWallpaper' | ForEach-Object {
    try { $_.Kill(); $_.WaitForExit(3000) | Out-Null } catch {}
}
Start-Sleep -Milliseconds 300

# Restore original wallpaper and desktop style from settings.json if present.
if (Test-Path $settingsPath) {
    try {
        $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
        $origPath = $settings.OriginalWallpaperPath
        if (-not $origPath) { $origPath = $settings.Original }
        $origStyle = if ($settings.OriginalWallpaperStyle) { [string]$settings.OriginalWallpaperStyle } else { '10' }
        $origTile = if ($settings.OriginalTileWallpaper) { [string]$settings.OriginalTileWallpaper } else { '0' }

        Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'WallpaperStyle' -Value $origStyle
        Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'TileWallpaper' -Value $origTile

        if ($origPath -and (Test-Path $origPath)) {
            Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class WallpaperRestore {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, string pvParam, uint fWinIni);
}
'@
            [WallpaperRestore]::SystemParametersInfoW(0x0014, 0, $origPath, 3) | Out-Null
            Write-Host "Restored original wallpaper: $origPath"
        }
    } catch {}
}

# Remove Windows startup entry and GPU preference entry.
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'SmartLiveWallpaper'
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\DirectX\UserGpuPreferences' -Name $exePath

# Remove Desktop shortcut.
if (Test-Path $shortcutPath) {
    Remove-Item $shortcutPath -Force
    Write-Host "Removed shortcut: $shortcutPath"
}

if ($PurgeData -and (Test-Path $dataDir)) {
    Remove-Item $dataDir -Recurse -Force
    Write-Host "Removed user data: $dataDir"
} elseif (-not $Silent -and (Test-Path $dataDir)) {
    Write-Host "Preserved settings and imported media in: $dataDir (run with -PurgeData to delete)."
}

# Remove installed program directory (defer if currently executing from inside $installDir).
if (Test-Path $installDir) {
    $runningInside = $PSScriptRoot -and ($PSScriptRoot.TrimEnd('\') -ieq $installDir.TrimEnd('\'))
    if ($runningInside) {
        Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$installDir`""
    } else {
        Remove-Item $installDir -Recurse -Force
    }
    Write-Host "Removed application directory: $installDir"
}

Write-Host 'SmartLiveWallpaper uninstall complete.'
