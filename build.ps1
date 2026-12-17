param(
    [switch]$EnableStartup,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $dotnet) {
    $fallbackDotnet = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path $fallbackDotnet) {
        $dotnet = $fallbackDotnet
    } else {
        throw 'Install the .NET 8 SDK from https://dotnet.microsoft.com/download/dotnet/8.0 first.'
    }
}

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\SmartLiveWallpaper'
$dataDir = Join-Path $env:LOCALAPPDATA 'SmartLiveWallpaper'
$exePath = Join-Path $installDir 'SmartLiveWallpaper.exe'

# Stop any running instances before replacing binaries, while preserving %LOCALAPPDATA%\SmartLiveWallpaper settings & media.
Get-Process -Name 'SmartLiveWallpaper' -ErrorAction SilentlyContinue | ForEach-Object {
    try { $_.Kill(); $_.WaitForExit(3000) | Out-Null } catch {}
}
Start-Sleep -Milliseconds 300

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null

Write-Host "Publishing SmartLiveWallpaper (Release, win-x64, self-contained single-file)..."
& $dotnet publish SmartLiveWallpaper.csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $installDir

if ($LASTEXITCODE -ne 0) {
    throw "Publish failed with exit code $LASTEXITCODE"
}

Copy-Item (Join-Path $PSScriptRoot 'uninstall.ps1') (Join-Path $installDir 'uninstall.ps1') -Force
Copy-Item (Join-Path $PSScriptRoot 'Uninstall.cmd') (Join-Path $installDir 'Uninstall.cmd') -Force

# Create Desktop shortcut pointing to the installed executable.
$desktopDir = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktopDir 'SmartLiveWallpaper.lnk'
$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $installDir
$shortcut.IconLocation = "$exePath,0"
$shortcut.Description = 'SmartLiveWallpaper - Native Live Wallpaper'
$shortcut.Save()

# Prefer Intel integrated graphics for the installed executable.
$gpuKey = 'HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'
if (-not (Test-Path $gpuKey)) {
    New-Item -Path $gpuKey -Force | Out-Null
}
Set-ItemProperty -Path $gpuKey -Name $exePath -Value 'GpuPreference=1;'

# Preserve existing settings.json; optionally enable startup when requested.
$settingsPath = Join-Path $dataDir 'settings.json'
if ($EnableStartup) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not (Test-Path $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    Set-ItemProperty -Path $runKey -Name 'SmartLiveWallpaper' -Value "`"$exePath`" --silent"

    if (Test-Path $settingsPath) {
        try {
            $json = Get-Content $settingsPath -Raw | ConvertFrom-Json
            $json | Add-Member -NotePropertyName 'RunAtStartup' -NotePropertyValue $true -Force
            $json | ConvertTo-Json -Depth 10 | Set-Content $settingsPath -Encoding UTF8
        } catch {}
    }
}

Write-Host "Deployed to: $exePath"
Write-Host "Desktop shortcut: $shortcutPath"

if (-not $NoLaunch) {
    Start-Process -FilePath $exePath -WorkingDirectory $installDir
}
