# GlassDock

[Download the Windows installer](https://github.com/jarommagtibay/GlassDock/releases/latest/download/GlassDock-Setup.exe) · [Portable ZIP](https://github.com/jarommagtibay/GlassDock/releases/latest/download/GlassDock-Portable-win-x64.zip) · [Release notes and checksums](https://github.com/jarommagtibay/GlassDock/releases/latest)

A clean, macOS-style floating frosted-glass dock for Windows 10/11 built with **C# 12, .NET 10, and WPF** (zero third-party UI frameworks).

## Features

- **Frosted Glass Design**: Floating rounded dock (24 px corners, 12 px screen-edge margin, 1 px translucent white rim, GPU-cached soft drop shadow) with Win32 Acrylic blur-behind (`SetWindowCompositionAttribute`), Windows Light/Dark theme sync, and automatic Reduced Transparency / Windows 10 solid-glass fallback.
- **macOS Hover Magnification & Bounce**: Pure GPU `RenderTransform` magnification (up to 1.6× with neighbor bell-curve scaling and ~200 ms spring physics) and three-hop launch bounce animations that stop completely at idle.
- **Pinned & Running Apps**: Supports `.exe`, `.lnk`, and UWP apps; reorder or drop shortcuts in Settings → Items; event-driven Win32 window enumeration (`EnumWindows` + `SetWinEventHook`) with running dots, focus/minimize toggle on click, and right-click menus (`Open New Window`, `Pin/Unpin`, `Close Window`, `Quit`).
- **Taskbar Replacement**: Optional taskbar hiding with restoration on normal exit and recovery on relaunch after a forced exit, Auto-Hide on window overlap, AppBar screen-space reservation, Bottom/Left/Right placement, and Multi-Monitor support.
- **Modular Lazy-Loaded Widgets** (`IWidget`):
  1. **Clock & Calendar** — Live time tile + month calendar popup with today highlighted.
  2. **Spotify & Media Controls** — Windows Media Session API (`GlobalSystemMediaTransportControlsSessionManager`) with album art, progress bar, transport buttons, playing equalizer, plus optional Spotify Web API OAuth PKCE (`Client ID` in Settings).
  3. **Quick Settings** — Core Audio master volume/mute, async WMI brightness (hidden if unsupported), Wi-Fi/Bluetooth status + Windows Settings shortcuts, and battery status.
  4. **Weather** — Open-Meteo API (no key required), automatic IP or custom city location, 3-day forecast, 30-minute refresh.
  5. **Sticky Notes** — Multi-note editor autosaved to `%AppData%\GlassDock\notes.json`.
  6. **Clipboard History** — Event-driven last 15 text items with one-click copy back and clear.
  7. **Pomodoro Timer** — 25/5 focus/break timer with live circular progress ring on the dock icon and completion notification.
  8. **System Monitor** — Live CPU, RAM, and network sparkline graphs (polls every 2 s only while popup is open).
- **Spotlight-Style Quick Launcher (`Alt+Space`)**: Centered glass search bar for apps, files, and instant math expressions.
- **Downloads & Recycle Bin**: Nine newest completed files in your Windows Downloads folder, ordered by file creation time, with cached Shell icons + Recycle Bin open/empty actions.
- **Clean Dock + Settings-Based Customization**: The dock stays minimal with zero add/gear buttons. Open the `760×520` Liquid Glass Settings window via **Right-click dock → Settings...**, **System Tray icon**, **`Ctrl+Alt+D`** (customizable), or **Right-click item → Edit in Settings**. Manage Items (Installed/Store apps, 16 Windows shortcuts, custom `.exe`/folder/file/website with local globe icon, drag-and-drop onto Settings, live reorder, Undo toast), Look (5 presets with Undo, accent swatches + hue strip, Clear/Frosted/Solid glass), Dock (icon size, spacing, magnification, multi-window dots + picker, auto-hide delay, startup), Widgets, and About (JSON Export/Import & Reset).

## Install GlassDock for Windows x64

Use Windows 11 or Windows 10 build 19041 or later. Both packages include the .NET runtime.

- Run **GlassDock-Setup.exe** for a per-user installation with a Start Menu shortcut. Desktop and automatic startup are optional. Exit from the tray before updating or removing GlassDock in Installed Apps.
- Alternatively extract **GlassDock-Portable-win-x64.zip** and open **GlassDock.exe**. No installation is needed. Both versions share the same settings on this PC.

Open GlassDock again or press **Ctrl+Alt+D** to find Settings. Start with **Items → Add item**. If another app owns **Alt+Space**, right-click the dock and choose **Quick Launcher**. Sticky Notes runs on the primary dock only.

Settings, backup, notes and diagnostics live in `%AppData%\GlassDock\` and survive removal. Use About to export settings before experimenting. Import only trusted configurations, which can contain application paths and arguments. High-quality Clear glass and Frosted Settings use live backdrop sampling. Windows using it are excluded from screen captures. If a forced exit leaves the taskbar hidden, run GlassDock.exe with `--restore-taskbar` while the dock is closed. Check log.txt for errors.

## Build and test

Install the .NET 10 SDK, PowerShell 7 and Inno Setup 6 on Windows. From the repository root run

```powershell
dotnet run -c Release
# Exit the app before package tests
./build.ps1
```

The script restores, builds, runs the regression executable and writes the installer, ZIP, self-contained executable and SHA256SUMS.txt under **artifacts/1.0.0**. These builds are unsigned.

Run `powershell.exe -NoProfile -File tests/Smoke.ps1` on a disposable Windows test account with no installation or running instance and a saved default profile with a backup. It launches the portable and installed apps, cycles the glass styles, checks dock bounds and saved preferences, reinstalls, and removes the test installation. Leave startup, taskbar hiding and screen reservation off.
