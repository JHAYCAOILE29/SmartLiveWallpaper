# SmartLiveWallpaper 1.0.1

SmartLiveWallpaper is a lightweight Windows desktop application that places an MP4 video behind the desktop icons and automatically switches to a static image when gaming or battery-saving mode is active.

Version 1.0.1 fixes invisible video on newer Windows 11 desktops and routes HEVC/H.265 videos through the Windows Media Engine when Windows identifies the codec. It sizes the wallpaper to the physical desktop and checks playback progress before reporting that the video is active. See the [changelog](CHANGELOG.md) for details.

## Features

- Play MP4 videos as desktop live wallpapers, with **Fill**, **Fit**, and **Stretch** scaling.
- Use Windows Media Engine playback for HEVC/H.265 MP4 videos when the codec is identified by Windows.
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

## Install or upgrade

1. Obtain `SmartLiveWallpaper-Setup.exe` and its matching `.sha256` file. Local builds place both files in `Distribution`. Published versions are listed under [GitHub Releases](https://github.com/JHAYCAOILE29/SmartLiveWallpaper/releases).
2. Run Setup as your normal Windows user. Install over the existing version without uninstalling it. The desktop shortcut is selected by default. Existing startup registration is preserved, and new users can opt in during setup.
3. Launch SmartLiveWallpaper from the Start menu or desktop shortcut, then open Settings from its notification-area icon.

The default installation directory is `%LOCALAPPDATA%\Programs\SmartLiveWallpaper`. Settings, imported media, the original wallpaper backup and `app.log` live separately in `%LOCALAPPDATA%\SmartLiveWallpaper`. The installer contains only the self-contained application, not any user's data.

The installer is unsigned. To check its SHA-256 in PowerShell, run this in the directory containing both files. The result should be `True`:

```powershell
$expected = (Get-Content .\SmartLiveWallpaper-Setup.exe.sha256 -Raw).Split(' ')[0]
(Get-FileHash .\SmartLiveWallpaper-Setup.exe -Algorithm SHA256).Hash -eq $expected
```

## Configure wallpapers

Open Settings from the notification-area icon. Choose an MP4 video for live playback and select **Fill**, **Fit**, or **Stretch** to control its scaling. When importing a video, the application can extract a static fallback image automatically. You can instead choose a JPG, JPEG, or PNG image, or use the frame picker to capture a frame from the video.

Select **Apply Changes** to save the current choices or **Cancel Changes** to return to the last applied settings. If a replacement video fails to start, the app restores the previous configuration. The static image also serves as a fallback during gaming, on battery power, or when playback fails.

## Audio and volume

Turn on **Enable live wallpaper sound** to enable the video's audio, then use the volume slider to set a level from 0% to 100%. Audio is disabled by default.

## Automatic gaming mode

With **Gaming mode** enabled, SmartLiveWallpaper detects configured game processes and stops the live video worker, keeping the static wallpaper active while a game runs. The default list includes:

- Dota 2 (`dota2.exe`)
- League of Legends (`League of Legends.exe`)
- Valorant (`VALORANT-Win64-Shipping.exe`)

Other default entries include Genshin Impact, Roblox, Grand Theft Auto V, and Counter-Strike 2. Add or remove executable names in Settings to customize detection. The application checks process names; it does not require integration with game launchers.

To pause during the League of Legends lobby as well as matches, add `LeagueClient.exe` under **Registered Game Executables**, keep `League of Legends.exe`, and select **Apply Changes**. Playback can resume once both processes exit.

## Battery-saving mode

Enable **Battery saver** to switch to the static wallpaper when Windows reports that the device is running on battery power. Live playback can resume when the device is plugged in, provided gaming mode or another pause condition is not active.

## Automatic Windows startup

Enable **Start silently in hidden tray when signing into Windows** in Settings, or choose the startup task in the installer. Startup can also be disabled in Settings. The application runs in the notification area rather than as a persistent taskbar window.

## Build from source

Requirements: Windows 10/11 x64, the .NET 8 SDK, and Inno Setup 6 (tested with 6.7.3) for installer builds.

Build the self-contained win-x64 Release bundle, compile `installer.iss` and generate the checksum without deploying the application:

```powershell
.\build.ps1 -BuildInstaller
```

The application output is `bin\Release\net8.0-windows\win-x64\SmartLiveWallpaper.exe`. The installer and checksum are `Distribution\SmartLiveWallpaper-Setup.exe` and `Distribution\SmartLiveWallpaper-Setup.exe.sha256`. Use the script so the .NET intermediate launcher cannot be mistaken for the published bundle.

To deploy directly to the current Windows user for development, run:

```powershell
.\build.ps1
```

For direct deployment, add `-EnableStartup` to enable sign-in startup or `-NoLaunch` to skip launching the application.

## Known limitations

- The application and installer target 64-bit Windows only.
- Live wallpapers use MP4 video files; static images support JPG, JPEG, and PNG. HEVC playback depends on Windows identifying the video codec and having the required system codec support.
- Desktop video embedding depends on the Windows Explorer desktop shell and its WorkerW window behavior. Shell changes or third-party desktop customization software may affect playback.
- Automatic game detection matches executable names. Games with different process names must be added in Settings.
- Windows SmartScreen may warn because the installer is unsigned.

## Developer

Created by **Andrie James Caoile**.

## License

This project is licensed under the [Apache License 2.0](LICENSE).
