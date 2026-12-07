# AntiPilot

**Windows 11-style desktop control app & MCP host for Google Antigravity**, by **Realm**.

> **Note:** AntiPilot is currently built **for Google Antigravity only**. Support for Claude Code and Cursor is not available yet.

AntiPilot gives Google Antigravity DPI-aware screen capture, mouse, keyboard, and window control on Windows — backed by a native Windows 11 desktop host with a **Separate AI Cursor**, **Global Kill Switch**, **UIPI elevation support**, and an **auto-updating Windows installer**.

---

## Features

- **Separate AI Cursor:** Renders a floating click-through **`AI`** pointer on screen and keeps your own mouse cursor where you left it (briefly saving and restoring your cursor during clicks/scrolls).
- **Global Kill Switch:** Press `Ctrl + Shift + F12` (or `Ctrl + Alt + Pause`) at any time to immediately halt AI mouse/keyboard input and release held keys.
- **Granular Safety Toggles:** Independently enable or disable Mouse Control, Keyboard Input, Screen Capture, Window Focus/Listing, Click Indicator, and Separate AI Cursor.
- **UIPI & Admin Support:** Detects elevated (Administrator) foreground windows instead of failing silently, and includes a **Restart as Administrator** option.
- **Per-Monitor DPI Aware:** Uses `PerMonitorV2` DPI awareness so screenshot coordinates match `SendInput` / `SetCursorPos` 1:1 on scaled displays.
- **Windows 11 Fluent UI:** Native Light & Dark modes, NavigationView sidebar, live telemetry, and filterable Activity Log.
- **GitHub Auto-Updates:** Optional daily check against GitHub Releases (`releases/latest`); asks your permission before downloading and running `AntiPilotSetup.exe`.

---

## Installation (Recommended)

1. Download **`AntiPilotSetup.exe`** from the [Releases](../../releases) page.
2. Run **`AntiPilotSetup.exe`** and choose:
   - **Just for me** (`%LOCALAPPDATA%\Programs\AntiPilot`)
   - **All users (Admin)** (`C:\Program Files\AntiPilot`)
3. Optionally toggle Start Menu shortcut, Desktop shortcut, Windows sign-in tray launch, and **Connect Antigravity MCP plugin**.

Running a newer `AntiPilotSetup.exe` automatically detects and updates your existing installation.

---

## Antigravity MCP Setup

`AntiPilotSetup.exe` can link Antigravity automatically if the `antipilot` plugin exists. To configure it manually, point your Antigravity `mcp_config.json` to `AntiPilot.exe --mcp`:

```json
{
  "mcpServers": {
    "antipilot-pc": {
      "command": "C:\\Users\\<YOUR_USER>\\AppData\\Local\\Programs\\AntiPilot\\AntiPilot.exe",
      "args": ["--mcp"]
    }
  }
}
```

### Exposed MCP Tools
- **Screen & State:** `pc_screenshot`, `pc_get_state`
- **Mouse:** `pc_mouse_move`, `pc_mouse_click`, `pc_mouse_down`, `pc_mouse_up`, `pc_mouse_drag`, `pc_mouse_scroll`
- **Keyboard:** `pc_type_text`, `pc_key_press`, `pc_hotkey`
- **Windows & Timing:** `pc_list_windows`, `pc_focus_window`, `pc_wait`

---

## Building from Source

### Requirements
- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`net10.0-windows`)

### Publish App & Installer
```powershell
dotnet publish .\AntiPilot.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\dist
dotnet publish .\Installer\AntiPilotSetup.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\dist
```

This outputs `dist\AntiPilot.exe` and the standalone `dist\AntiPilotSetup.exe` (with `AntiPilot.exe` embedded).

---

## Uninstall

Uninstall anytime from **Windows Settings → Apps → Installed apps → AntiPilot PC Control**, from **Settings → Uninstall AntiPilot** inside the app, or by running:

```powershell
AntiPilot.exe --uninstall
```

---

## Community

Join the **[AntiPilot Discord](https://discord.gg/Mq52d89nu9)** for setup help, demos, bug reports, and release updates.

---

## License & Disclaimer

Licensed under the [MIT License](LICENSE).

Made by **Realm**. AntiPilot is an independent project and is not affiliated with, endorsed by, or sponsored by Google.
