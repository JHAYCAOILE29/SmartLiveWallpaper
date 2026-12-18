# Changelog

## 1.0.1

### Video playback update

- Route HEVC/H.265 videos identified by Windows Shell metadata through the Windows Media Engine, while other videos continue using the existing WPF player.
- Set an explicit normal playback speed for the WPF player and preserve audio, volume, scaling, resize, and playback-status handling for HEVC videos.

### Desktop playback

- Fixed video playing invisibly behind the Windows 11 desktop. On raised desktops, a native layered window now hosts the WPF player between the icon view and Explorer's wallpaper. Classic desktops retain the WorkerW path.
- Enabled per-monitor DPI awareness for both processes and sized the player using physical desktop bounds.
- Added checks for window placement, a decodable video track and advancing playback. A failed or stalled player falls back to the static wallpaper, and the controller can reconnect after Explorer restarts.

### Settings and automation

- Added Apply Changes and Cancel Changes for staged edits. Failed video switches can roll back to the previous settings.
- Added worker status reporting, playback diagnostics and graceful worker shutdown. Gaming and battery modes stop the separate video and audio process and restore playback when the pause condition clears.

### Packaging

- Aligned the app and installer version with 1.0.1 and retained the original Inno Setup AppId for in-place upgrades.
- Package only the self-contained Windows x64 executable, verify the bundle before packaging and generate a SHA-256 sidecar.
- Stop the running app before replacing it and resume it in the tray after an upgrade. Remove matching v1.0.0 runtime files by hash so they cannot override bundled libraries.
- Preserve per-user data and startup registration. Desktop and Start menu shortcuts target the installed application; sign-in startup uses `--silent`.
