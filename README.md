# GlassDock

A clean, macOS-style floating frosted-glass dock for Windows 10/11 built with **C# 12, .NET 8, and WPF** (zero third-party UI frameworks).

## Features

- **Frosted Glass Design**: Floating rounded dock (22 px corners, 12 px screen-edge margin, 1 px translucent white rim, GPU-cached soft drop shadow) with Win32 Acrylic blur-behind (`SetWindowCompositionAttribute`), Windows Light/Dark theme sync, and automatic Reduced Transparency / Windows 10 solid-glass fallback.
- **macOS Hover Magnification & Bounce**: Pure GPU `RenderTransform` magnification (up to 1.6× with neighbor bell-curve scaling and ~200 ms spring physics) and two-hop launch bounce animations that stop completely at idle (`0%` CPU).
- **Pinned & Running Apps**: Supports `.exe`, `.lnk`, and UWP apps; drag to reorder, drag out to remove, drop shortcuts onto the dock to pin; event-driven Win32 window enumeration (`EnumWindows` + `SetWinEventHook`) with running dots, focus/minimize toggle on click, and right-click menus (`Open New Window`, `Pin/Unpin`, `Close Window`, `Quit`).
- **Taskbar Replacement**: Optional crash-safe native Windows taskbar hiding (always restored on exit, logoff, or crash), Auto-Hide on window overlap, AppBar screen-space reservation, Bottom/Left/Right placement, and Multi-Monitor support.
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
- **Downloads Fan-Out Stack & Recycle Bin**: Recent Downloads fan-out popup with cached Shell icons + Recycle Bin open/empty actions.
- **Clean Dock + Settings-Based Customization**: The dock stays minimal with zero add/gear buttons. Open the `760×520` Liquid Glass Settings window via **Right-click dock → Settings...**, **System Tray icon**, **`Ctrl+Alt+D`** (customizable), or **Right-click item → Edit in Settings**. Manage Items (Installed/Store apps, 16 Windows shortcuts, custom `.exe`/folder/file/website with favicon, drag-and-drop onto Settings, live reorder, Undo toast), Look (5 presets with Undo, accent swatches + hue strip, Clear/Frosted/Solid glass), Dock (icon size, spacing, magnification, multi-window dots + picker, auto-hide delay, startup), Widgets, and About (JSON Export/Import & Reset).

## Requirements & Running

- Windows 10 (19041+) or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

```powershell
cd E:\Jarom\GlassDock
dotnet run -c Release
```

Configuration and logs are stored in `%AppData%\GlassDock\`:
- `config.json` — Dock settings, pinned apps, and widget order
- `notes.json` — Sticky Notes data
- `log.txt` — Error and lifecycle diagnostics (capped at 2 MB)

## Publishing a Single `.exe`

**Self-contained single-file ReadyToRun executable (no .NET runtime required on target PC):**
```powershell
dotnet publish -c Release -r win-x64 `
  -p:SelfContained=true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishReadyToRun=true
```

**Compact framework-dependent single `.exe` (requires .NET 8 Desktop Runtime):**
```powershell
dotnet publish -c Release -r win-x64 `
  -p:SelfContained=false `
  -p:PublishSingleFile=true `
  -p:PublishReadyToRun=true
```

Output path: `bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\GlassDock.exe`

## Known Limitations

- **WPF Trimming**: `PublishTrimmed` is kept disabled because WPF XAML/BAML relies on reflection; ReadyToRun (`PublishReadyToRun=true`) is enabled instead for fast startup.
- **Windows 10 Acrylic**: On Windows 10 (builds `< 22000`) or when Windows Transparency Effects are turned off, GlassDock intentionally uses its solid glass-tinted surface fallback.
- **Desktop Monitor Brightness**: WMI `WmiMonitorBrightness` is supported primarily on laptop internal panels; on external desktop displays that do not expose WMI brightness, the brightness slider is hidden automatically.
- **Global `Alt+Space` Hotkey**: If another utility (such as PowerToys Run) already owns `Alt+Space`, GlassDock logs a warning instead of failing and Quick Launcher remains accessible from the dock's right-click menu.
- **Protected / Elevated Windows**: Standard (non-admin) GlassDock cannot inspect executable paths or send close messages to windows running as Administrator (UIPI restriction).
