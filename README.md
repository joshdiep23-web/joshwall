# JoshWall

Free Windows app: live web pages as interactive wallpapers (one per monitor) and an idle screen saver.

- Sign in once. Session cookies get a 30-day expiry, so the sign-in survives restarts (the reason Lively kept losing it).
- Wallpaper windows stay under every other window and take mouse and keyboard input.
- Screen saver: after N idle minutes, full screen on every monitor; any input closes it. It skips while a game, video or presentation is full screen.
- Tray icon (JW): Sign in, Reload, Swap monitors, Hide, Mute, Start screen saver now, Screen saver on/off, Start with Windows, Edit pages, Exit.
- Settings: %LOCALAPPDATA%\JoshWall\settings.json (Wallpapers list = monitor 1, monitor 2...; monitor 1 is the main display).
- Needs the WebView2 runtime, which is built into Windows 11.

Build: push to main; GitHub Actions publishes a single JoshWall.exe as a release.
