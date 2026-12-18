param(
    [switch]$BuildInstaller,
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

$releaseDir = Join-Path $PSScriptRoot 'bin\Release\net8.0-windows\win-x64'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\SmartLiveWallpaper'
$dataDir = Join-Path $env:LOCALAPPDATA 'SmartLiveWallpaper'
$releaseExePath = Join-Path $releaseDir 'SmartLiveWallpaper.exe'
$exePath = Join-Path $installDir 'SmartLiveWallpaper.exe'

# The controller is a tray app; closing Settings alone does not stop it.
$session = (Get-Process -Id $PID).SessionId
$running = @(Get-Process -Name 'SmartLiveWallpaper' -ErrorAction SilentlyContinue |
    Where-Object { $_.SessionId -eq $session -and
        ($_.Path -eq $releaseExePath -or (-not $BuildInstaller -and $_.Path -eq $exePath)) })
if ($running.Count) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', 'SmartLiveWallpaper.Controller.Wake', 'Out')
    try {
        $pipe.Connect(1000)
        $writer = [IO.StreamWriter]::new($pipe)
        $writer.WriteLine('SHUTDOWN')
        $writer.Dispose()
    } catch {
        Write-Warning "Controller shutdown request failed: $_"
    } finally {
        $pipe.Dispose()
    }
    foreach ($process in $running) {
        if (-not $process.WaitForExit(5000)) {
            throw "SmartLiveWallpaper PID $($process.Id) is still running. Exit it from the tray and retry."
        }
    }
}

New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

Write-Host "Publishing SmartLiveWallpaper (Release, win-x64, self-contained single-file) to $releaseDir..."
# The requested publish destination is also the SDK build directory. A fresh
# intermediate apphost there can make MSBuild skip GenerateSingleFileBundle.
& $dotnet build SmartLiveWallpaper.csproj -c Release -r win-x64 --self-contained true
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}
Remove-Item -LiteralPath $releaseExePath -Force
& $dotnet publish SmartLiveWallpaper.csproj `
    --no-build `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $releaseDir

if ($LASTEXITCODE -ne 0) {
    throw "Publish failed with exit code $LASTEXITCODE"
}

$appHost = Join-Path $PSScriptRoot 'obj\Release\net8.0-windows\win-x64\singlefilehost.exe'
if ((Get-Item $releaseExePath).Length -le (Get-Item $appHost).Length) {
    throw 'The single-file bundle is missing. Refusing to deploy the intermediate apphost.'
}
if ($BuildInstaller) {
    # Package without deploying over the version that Setup is going to upgrade.
    $iscc = Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    if (-not $iscc) {
        $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
                  "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                  "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if (-not $iscc) { throw 'Install Inno Setup 6 or put ISCC.exe on PATH.' }

    # v1.0.0 installed loose .NET assemblies. Generate a relative, hash-checked
    # cleanup list from MSBuild outputs, never from a user's installation.
    $objDir = Split-Path $appHost
    $outputs = Get-Content (Join-Path $objDir 'SmartLiveWallpaper.csproj.FileListAbsolute.txt')
    $runtimeFiles = foreach ($path in $outputs) {
        if (-not $path.StartsWith("$releaseDir\", [StringComparison]::OrdinalIgnoreCase)) { continue }
        $name = $path.Substring($releaseDir.Length + 1)
        if ($name -eq 'SmartLiveWallpaper.dll' -or
            $name -notmatch '^(?:createdump\.exe|(?:[a-z]{2}(?:-[a-z]+)?\\)?[a-z0-9_.-]+\.dll)$') { continue }
        $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        "  RemoveLegacyFile('$name', '$digest');"
    }
    if (-not ($runtimeFiles -match "'System\.Private\.CoreLib\.dll'")) { throw 'Missing runtime file list.' }
    $runtimeFiles | Set-Content -LiteralPath (Join-Path $objDir 'LegacyRuntime.iss') -Encoding ASCII

    & $iscc /Q (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed with exit code $LASTEXITCODE" }
    $installer = Get-Item (Join-Path $PSScriptRoot 'Distribution\SmartLiveWallpaper-Setup.exe')
    $hash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash
    "$hash  $($installer.Name)" | Set-Content -LiteralPath "$($installer.FullName).sha256" -Encoding ASCII
    Write-Host "Installer: $($installer.FullName) ($($installer.Length) bytes)"
    Write-Host "SHA-256: $hash"
    return
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
Copy-Item $releaseExePath $exePath -Force
Copy-Item (Join-Path $releaseDir 'SmartLiveWallpaper.pdb') $installDir -Force
if ((Get-FileHash $releaseExePath).Hash -ne (Get-FileHash $exePath).Hash) {
    throw 'Installed executable does not match the Release build.'
}
Copy-Item (Join-Path $PSScriptRoot 'uninstall.ps1') (Join-Path $installDir 'uninstall.ps1') -Force
Copy-Item (Join-Path $PSScriptRoot 'Uninstall.cmd') (Join-Path $installDir 'Uninstall.cmd') -Force

# Create Desktop shortcut pointing to the installed executable.
$desktopDir = [Environment]::GetFolderPath('Desktop')
if ([string]::IsNullOrWhiteSpace($desktopDir)) {
    $desktopDir = Join-Path $env:USERPROFILE 'Desktop'
}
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

# Preserve existing settings.json; synchronize startup entry if enabled or requested.
$settingsPath = Join-Path $dataDir 'settings.json'
$shouldEnableStartup = [bool]$EnableStartup
if (-not $shouldEnableStartup -and (Test-Path $settingsPath)) {
    try {
        $json = Get-Content $settingsPath -Raw | ConvertFrom-Json
        if ($json.RunAtStartup -eq $true) {
            $shouldEnableStartup = $true
        }
    } catch {}
}

if ($shouldEnableStartup) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not (Test-Path $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    Set-ItemProperty -Path $runKey -Name 'SmartLiveWallpaper' -Value "`"$exePath`" --silent"

    if ($EnableStartup -and (Test-Path $settingsPath)) {
        try {
            $json = Get-Content $settingsPath -Raw | ConvertFrom-Json
            $json | Add-Member -NotePropertyName 'RunAtStartup' -NotePropertyValue $true -Force
            $json | ConvertTo-Json -Depth 10 | Set-Content $settingsPath -Encoding UTF8
        } catch {}
    }
}

Write-Host "Release output: $releaseExePath"
Write-Host "Deployed to: $exePath"
Write-Host "Desktop shortcut: $shortcutPath"

if (-not $NoLaunch) {
    Start-Process -FilePath $exePath -WorkingDirectory $installDir
}
