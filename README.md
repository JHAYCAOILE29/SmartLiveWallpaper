# SmartLiveWallpaper

SmartLiveWallpaper is a lightweight Windows desktop application that places an MP4 video behind the desktop icons and automatically switches to a static image when gaming or battery-saving mode is active.

## Features

- Play MP4 videos as desktop live wallpapers, with **Fill**, **Fit**, and **Stretch** scaling.
- Select a JPG, JPEG, or PNG static wallpaper, or capture a still frame from the selected video.
- Enable or disable wallpaper audio and adjust volume from 0% to 100%.
- Automatically pause live playback and use the static wallpaper while a supported game is running. Default game detection includes Dota 2, League of Legends, and Valorant; additional executable names can be configured in Settings.
- Switch to the static wallpaper when running on battery power.
- Optionally start quietly in the Windows notification area when you sign in.
- Recover wallpaper playback after common desktop shell, sleep, and hibernation transitions.

## System requirements

- Windows 10 or Windows 11, 64-bit.
- An interactive Windows desktop session.
- The installer is self-contained and does not require a separate .NET runtime installation.

## Installation

1. Download `SmartLiveWallpaper-Setup.exe` from the [latest GitHub Release](https://github.com/JHAYCAOILE29/SmartLiveWallpaper/releases/latest).
2. Run the installer and follow its prompts. The optional startup task can add SmartLiveWallpaper to Windows sign-in startup.
3. Launch SmartLiveWallpaper from the Start menu or desktop shortcut, then open Settings from its notification-area icon.

The installer is not code-signed. Windows SmartScreen may show a warning; verify the downloaded file using the SHA-256 checksum published with the release before deciding whether to run it.

## Configure wallpapers

Open Settings from the notification-area icon. Choose an MP4 video for live playback and select **Fill**, **Fit**, or **Stretch** to control its scaling. When importing a video, the application can extract a static fallback image automatically. You can instead choose a JPG, JPEG, or PNG image, or use the frame picker to capture a frame from the video.

Enable or disable **Live wallpaper** in Settings to control playback. The configured static image is used when playback is paused by gaming or battery-saving mode.

## Audio and volume

Turn on **Enable live wallpaper sound** to enable the video's audio, then use the volume slider to set a level from 0% to 100%. Audio is disabled by default.

## Automatic gaming mode

With **Gaming mode** enabled, SmartLiveWallpaper detects configured game processes and stops the live video worker, keeping the static wallpaper active while a game runs. The default list includes:

- Dota 2 (`dota2.exe`)
- League of Legends (`League of Legends.exe`)
- Valorant (`VALORANT-Win64-Shipping.exe`)

Other default entries include Genshin Impact, Roblox, Grand Theft Auto V, and Counter-Strike 2. Add or remove executable names in Settings to customize detection. The application checks process names; it does not require integration with game launchers.

## Battery-saving mode

Enable **Battery saver** to switch to the static wallpaper when Windows reports that the device is running on battery power. Live playback can resume when the device is plugged in, provided gaming mode or another pause condition is not active.

## Automatic Windows startup

Enable **Start silently in hidden tray when signing into Windows** in Settings, or choose the startup task in the installer. Startup can also be disabled in Settings. The application runs in the notification area rather than as a persistent taskbar window.

## Build from source

Requirements: Windows 10/11 x64 and the .NET 8 SDK.

Build and publish the self-contained Windows x64 application:

```powershell
dotnet publish .\SmartLiveWallpaper.csproj -c Release -r win-x64 --self-contained true
```

To deploy the published application to the current Windows user, run:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

To enable automatic startup during deployment, add `-EnableStartup`; use `-NoLaunch` to skip launching the application when deployment completes. The Inno Setup configuration is in `installer.iss` and expects published files in `bin\Release\net8.0-windows\win-x64`. The setup executable is generated under `Distribution` when the installer is compiled with Inno Setup.

## Known limitations

- The application and installer target 64-bit Windows only.
- Live wallpapers use MP4 video files; static images support JPG, JPEG, and PNG.
- Desktop video embedding depends on the Windows Explorer desktop shell and its WorkerW window behavior. Shell changes or third-party desktop customization software may affect playback.
- Automatic game detection matches executable names. Games with different process names must be added in Settings.
- Windows SmartScreen may warn because the installer is unsigned.

## Developer

Created by **Andrie James Caoile**.

## License

This project is licensed under the [Apache License 2.0](LICENSE).
