# MonitorDock

Native Windows 11 system-tray flyout, CLI (`mdock.exe`), local JSON plugin system, and optional HTTP bridge for controlling your monitor hardware via DDC/CI, software Night Mode + Extra-Dim, refresh rate, and Windows theme.

## Features
- **Hardware Monitor Control (DDC/CI / MCCS)**:
  - Brightness (`0x10`) & Contrast (`0x12`)
  - Monitor Color Presets (`0x14`: Warm 6500K, Standard 7500K, Cool 9300K, User)
  - Hardware Red / Green / Blue Gain (`0x16` / `0x18` / `0x1A`)
  - Input Source Switching (`0x60`: HDMI-1, VGA-1, DisplayPort, etc.)
  - Refresh Rate Switching (`50 / 60 / 75 / 100 Hz`)
  - Display Sleep (`SC_MONITORPOWER`), Hardware Power (`0xD6`), and OSD Color/Luminance Reset (`0x05` / `0x08`)
- **Unified Night Mode & Extra-Dim**:
  - Smooth Kelvin warmth slider (`1900K – 6500K`) + Extra-Dim (`0 – 65%`) via GDI gamma ramps (with automatic click-through overlay fallback if HDR/driver clamps gamma)
  - Cleanly restores original display gamma on toggle-off or app exit
- **Windows Integration**:
  - Windows 11 Dark / Light Mode toggle
  - Global Hotkeys: `Ctrl+Alt+M` (flyout), `Ctrl+Alt+G` (Game Mode), `Ctrl+Alt+Up` / `Down` (±10% brightness), `Ctrl+Alt+N` (Night Mode)
  - `mdock.exe` CLI (automatically syncs with running tray UI via Named Pipe `MonitorDock.IPC`, or runs standalone)
  - Opt-in Local HTTP API (`http://127.0.0.1:47821/`) for Stream Deck / AutoHotkey / scripts
  - JSON Plugin System (`plugins/*.json`) for custom presets, VCP sliders, VCP buttons, and commands

## Keyboard Shortcuts
| Shortcut | Action | Scope |
| --- | --- | --- |
| `Ctrl + Alt + M` | Show / hide the MonitorDock flyout | Global |
| `Ctrl + Alt + Up` | Increase brightness (`+10%`) | Global |
| `Ctrl + Alt + Down` | Decrease brightness (`-10%`) | Global |
| `Ctrl + Alt + N` | Toggle Night Mode on / off | Global |
| `Ctrl + Alt + G` | Toggle Gaming performance mode (Balanced ↔ Gaming) | Global |
| `Esc` | Close the flyout window | Flyout focused |

*(Global hotkeys can be enabled or disabled anytime under **System → Global Hotkeys**.)*

## Quick Install (Prebuilt Release — No .NET Required)
1. Download **`MonitorDock-v0.1.1-win64.rar`** from the [Releases](https://github.com/NEWTOMORE/MonitorDock/releases) page.
2. **Extract** the archive to a folder (right-click → Extract).
3. Double-click **`Install.bat`** (or run `MonitorDock.exe` directly for portable use).
   - Installs to `%LocalAppData%\MonitorDock`, creates Desktop & Start Menu shortcuts, adds `mdock` to User `PATH`, enables minimized startup, and launches MonitorDock in the tray.

## Build from Source (Requires .NET 10 SDK)
1. Build & install permanently to `%LocalAppData%\MonitorDock`:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-MonitorDock.ps1 -Startup -AddToPath -LaunchNow
   ```
   *(Omit `-Startup` or `-AddToPath` if you prefer not to add logon startup or modify `PATH`.)*
2. Or launch via the **MonitorDock** Desktop / Start Menu shortcut (or `dist\MonitorDock.exe`).

## CLI Examples (`mdock.exe`)
```powershell
.\dist\mdock.exe status
.\dist\mdock.exe brightness 75
.\dist\mdock.exe brightness -10
.\dist\mdock.exe contrast 55
.\dist\mdock.exe nightmode on 3400
.\dist\mdock.exe nightmode off
.\dist\mdock.exe extradim 20
.\dist\mdock.exe darkmode toggle
.\dist\mdock.exe colorpreset warm
.\dist\mdock.exe rgb 50 48 45
.\dist\mdock.exe hz 100
.\dist\mdock.exe preset Night
.\dist\mdock.exe rgb-check
```

## JSON Plugin Format
Drop any `.json` file into `dist\plugins\` or `%AppData%\MonitorDock\plugins\` and click **Reload** in the **Plugins** tab:
- `"kind": "preset"` — Applies brightness, contrast, night mode, color temp, extra dim, color preset, refresh rate, and dark mode
- `"kind": "vcp_slider"` — Exposes any hex DDC/CI VCP code (e.g. `"0x10"`, `"0x62"`) as a live slider
- `"kind": "vcp_action"` — One-click button sending a specific VCP code and integer value
- `"kind": "command"` — Launches a local executable or URI

## Why Case RGB Cannot Be Controlled in Software (Hardware Note)
If you see **0 RGB/ARGB headers** in the **System → Case RGB Hardware Scan** card (for example on a **Gigabyte B450M K** motherboard):
- The motherboard has no 4-pin 12V RGB header, no 3-pin 5V ARGB header, and no onboard RGB controller chip.
- Your case fans/LEDs are powered directly from the PSU (Molex/SATA) or controlled by a physical case LED/reset switch or IR remote — Windows has no data connection to them.
- **How to get software RGB control later:** If your fans use standard 3-pin 5V ARGB connectors, connect them to a **USB-to-ARGB controller** plugged into one of the motherboard's internal USB 2.0 headers.
