from __future__ import annotations

import json
import os
import shutil
import socket
import subprocess
import sys
import threading
import time
from dataclasses import asdict, dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable

from . import APP_VERSION


def get_config_dir() -> Path:
    base = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config"))
    d = base / "antipilot"
    d.mkdir(parents=True, exist_ok=True)
    return d


def get_runtime_socket_path() -> Path:
    runtime = os.environ.get("XDG_RUNTIME_DIR")
    if runtime:
        return Path(runtime) / "antipilot.sock"
    return Path(f"/tmp/antipilot-{os.getuid()}.sock")


@dataclass
class HostSettings:
    state: str = "Armed"  # Armed | Paused | EmergencyStopped
    allow_mouse: bool = True
    allow_keyboard: bool = True
    allow_screenshots: bool = True
    allow_window_control: bool = True
    show_click_indicator: bool = True
    separate_ai_cursor: bool = True
    dark_mode: bool = True
    onboarding_seen: bool = False
    check_daily: bool = True

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


def load_settings() -> HostSettings:
    path = get_config_dir() / "settings.json"
    try:
        if path.exists():
            data = json.loads(path.read_text(encoding="utf-8"))
            valid = {f for f in HostSettings.__dataclass_fields__}
            filtered = {k: v for k, v in data.items() if k in valid and k != "state"}
            return HostSettings(**filtered)
    except Exception:
        pass
    return HostSettings()


def save_settings(settings: HostSettings) -> None:
    path = get_config_dir() / "settings.json"
    data = settings.to_dict()
    data.pop("state", None)  # Always start Armed cleanly unless paused interactively
    path.write_text(json.dumps(data, indent=2), encoding="utf-8")


@dataclass
class ActionLogEntry:
    timestamp: str
    action: str
    detail: str
    allowed: bool


@dataclass
class AntigravityEnvStatus:
    antigravity_installed: bool
    antigravity_path: str | None
    plugin_linked: bool
    plugin_installed: bool
    plugin_command: str | None
    config_path: str | None
    plugin_dir: str | None


def detect_antigravity_environment() -> AntigravityEnvStatus:
    home = Path.home()
    candidates = [
        home / ".local" / "bin" / "antigravity",
        Path("/usr/bin/antigravity"),
        Path("/usr/local/bin/antigravity"),
        home / ".local" / "bin" / "agy",
        Path("/usr/bin/agy"),
        home / ".gemini" / "antigravity",
    ]
    found: str | None = None
    for p in candidates:
        if p.exists():
            found = str(p)
            break
    if not found:
        found = shutil.which("antigravity") or shutil.which("agy")

    plugin_dir = home / ".gemini" / "config" / "plugins" / "antipilot"
    plugin_installed = (plugin_dir / "plugin.json").exists() and (plugin_dir / "skills" / "pc-control" / "SKILL.md").exists()
    plugin_cfg = plugin_dir / "mcp_config.json"
    global_cfg = home / ".gemini" / "config" / "mcp_config.json"

    linked_cmd = _read_mcp_command(plugin_cfg)
    cfg_path: str | None = str(plugin_cfg) if linked_cmd else None
    if not linked_cmd:
        linked_cmd = _read_mcp_command(global_cfg)
        if linked_cmd:
            cfg_path = str(global_cfg)

    return AntigravityEnvStatus(
        antigravity_installed=found is not None,
        antigravity_path=found,
        plugin_linked=bool(linked_cmd),
        plugin_installed=plugin_installed,
        plugin_command=linked_cmd,
        config_path=cfg_path,
        plugin_dir=str(plugin_dir) if plugin_installed else None,
    )


def _read_mcp_command(path: Path) -> str | None:
    try:
        if not path.exists():
            return None
        doc = json.loads(path.read_text(encoding="utf-8"))
        cmd = doc.get("mcpServers", {}).get("antipilot-pc", {}).get("command")
        return str(cmd) if cmd else None
    except Exception:
        return None


def get_linux_launch_command() -> list[str]:
    installed = Path("/usr/bin/antipilot")
    if installed.exists():
        return [str(installed), "--mcp"]
    return [sys.executable, "-m", "antipilot", "--mcp"]


def install_antigravity_plugin() -> tuple[bool, str]:
    """Install the complete AntiPilot Antigravity plugin (~/.gemini/config/plugins/antipilot) in one click."""
    home = Path.home()
    plugin_dir = home / ".gemini" / "config" / "plugins" / "antipilot"
    cmd_parts = get_linux_launch_command()
    command = cmd_parts[0]
    args = cmd_parts[1:]

    try:
        (plugin_dir / "skills" / "pc-control").mkdir(parents=True, exist_ok=True)
        (plugin_dir / "rules").mkdir(parents=True, exist_ok=True)
        (plugin_dir / "assets").mkdir(parents=True, exist_ok=True)

        manifest = {
            "name": "antipilot",
            "displayName": "AntiPilot PC Control",
            "version": APP_VERSION,
            "author": {"name": "Realm"},
            "homepage": "https://github.com/Realm-OS-Official/AntiPilot",
            "repository": "https://github.com/Realm-OS-Official/AntiPilot-Plugin",
            "description": "Desktop mouse, keyboard, window, and screenshot control for Google Antigravity, by Realm.",
            "logo": "assets/logo.svg",
            "suggestedPrompts": [
                "Take a screenshot of my desktop and tell me what windows are open",
                "Open a text editor, type a quick checklist, and save it",
                "Help me navigate and click through an app on my screen",
            ],
        }
        (plugin_dir / "plugin.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")

        mcp_doc = {
            "mcpServers": {
                "antipilot-pc": {
                    "command": command,
                    "args": args,
                }
            }
        }
        (plugin_dir / "mcp_config.json").write_text(json.dumps(mcp_doc, indent=2), encoding="utf-8")

        (plugin_dir / "assets" / "logo.svg").write_text(
            '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128" width="128" height="128">\n'
            '  <rect x="10" y="10" width="108" height="108" rx="26" fill="#0F172A" stroke="#38BDF8" stroke-width="4"/>\n'
            '  <path d="M40 30 L40 90 L55 75 L69 99 L79 93 L65 69 L86 66 Z" fill="#F8FAFC" stroke="#0F172A" stroke-width="2" stroke-linejoin="round"/>\n'
            '  <circle cx="92" cy="36" r="11" fill="#22C55E"/>\n'
            '</svg>\n',
            encoding="utf-8",
        )

        (plugin_dir / "rules" / "AGENTS.md").write_text(
            "# AntiPilot PC Control (Global Plugin)\n\n"
            "You have desktop mouse, keyboard, window, and screenshot control via the `antipilot-pc` MCP server "
            "(`pc_screenshot`, `pc_get_state`, `pc_mouse_*`, `pc_type_text`, `pc_key_press`, `pc_hotkey`, "
            "`pc_list_windows`, `pc_focus_window`, `pc_wait`).\n\n"
            "- When the user asks you to control their PC, click on-screen UI, type into desktop apps, switch windows, "
            "or take a desktop screenshot, read and follow the `pc-control` skill.\n"
            "- Always observe first with `pc_screenshot` (or `pc_get_state`) before clicking, and verify with a follow-up `pc_screenshot`.\n"
            "- If AntiPilot reports `Paused` or `EmergencyStopped`, stop immediately and ask the user to resume in AntiPilot.\n",
            encoding="utf-8",
        )

        (plugin_dir / "skills" / "pc-control" / "SKILL.md").write_text(
            "---\n"
            "name: pc-control\n"
            "description: >-\n"
            "  Control the user's desktop mouse, keyboard, and windows visually using the AntiPilot MCP tools.\n"
            "  Use when the user asks you to click, type, drag, scroll, switch windows, or operate desktop applications.\n"
            "---\n\n"
            "# AntiPilot PC Control\n\n"
            "Use the `antipilot-pc` MCP tools (`pc_screenshot`, `pc_get_state`, `pc_mouse_*`, `pc_type_text`, "
            "`pc_key_press`, `pc_hotkey`, `pc_list_windows`, `pc_focus_window`, `pc_wait`) to operate the desktop.\n\n"
            "## Workflow\n\n"
            "1. **Observe first**: Call `pc_screenshot` (default `target: \"primary\"`, `drawCursor: true`) or `pc_get_state` before clicking.\n"
            "2. **Focus & Act**: Prefer `pc_focus_window` or `pc_hotkey` when faster; use `pc_mouse_click` and `pc_type_text` cleanly.\n"
            "3. **Verify**: Call `pc_wait` if needed and take a follow-up `pc_screenshot` after UI state changes.\n",
            encoding="utf-8",
        )
        return True, str(plugin_dir)
    except Exception as exc:
        return False, str(exc)


def is_autostart_enabled() -> bool:
    autostart_dir = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config")) / "autostart"
    return (autostart_dir / "antipilot.desktop").exists()


def set_autostart(enabled: bool) -> bool:
    autostart_dir = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config")) / "autostart"
    desktop_file = autostart_dir / "antipilot.desktop"
    try:
        if not enabled:
            if desktop_file.exists():
                desktop_file.unlink()
            return True
        autostart_dir.mkdir(parents=True, exist_ok=True)
        exec_cmd = "/usr/bin/antipilot --tray" if Path("/usr/bin/antipilot").exists() else f"{sys.executable} -m antipilot --tray"
        desktop_file.write_text(
            "[Desktop Entry]\n"
            "Type=Application\n"
            "Name=AntiPilot\n"
            "Comment=Start AntiPilot minimized to background\n"
            f"Exec={exec_cmd}\n"
            "Icon=antipilot\n"
            "Terminal=false\n"
            "X-GNOME-Autostart-enabled=true\n",
            encoding="utf-8",
        )
        return True
    except Exception:
        return False


def link_antigravity_mcp(allow_global_fallback: bool = True) -> tuple[bool, str]:
    home = Path.home()
    plugin_cfg = home / ".gemini" / "config" / "plugins" / "antipilot" / "mcp_config.json"
    cmd_parts = get_linux_launch_command()
    command = cmd_parts[0]
    args = cmd_parts[1:]

    try:
        if plugin_cfg.exists():
            doc = json.loads(plugin_cfg.read_text(encoding="utf-8"))
            srv = doc.get("mcpServers", {}).get("antipilot-pc")
            if isinstance(srv, dict):
                srv["command"] = command
                srv["args"] = args
                plugin_cfg.write_text(json.dumps(doc, indent=2), encoding="utf-8")
                return True, str(plugin_cfg)

        if not allow_global_fallback:
            return False, "Plugin config not found"

        global_cfg = home / ".gemini" / "config" / "mcp_config.json"
        global_cfg.parent.mkdir(parents=True, exist_ok=True)
        doc = json.loads(global_cfg.read_text(encoding="utf-8")) if global_cfg.exists() else {}
        if not isinstance(doc, dict):
            doc = {}
        servers = doc.setdefault("mcpServers", {})
        servers["antipilot-pc"] = {"command": command, "args": args}
        global_cfg.write_text(json.dumps(doc, indent=2), encoding="utf-8")
        return True, str(global_cfg)
    except Exception as exc:
        return False, str(exc)


class SocketServer:
    def __init__(self, handler: Callable[[dict[str, Any]], dict[str, Any]]) -> None:
        self._handler = handler
        self._sock_path = get_runtime_socket_path()
        self._srv: socket.socket | None = None
        self._running = False

    def start(self) -> None:
        if self._sock_path.exists():
            try:
                self._sock_path.unlink()
            except OSError:
                pass
        self._sock_path.parent.mkdir(parents=True, exist_ok=True)
        self._srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self._srv.bind(str(self._sock_path))
        os.chmod(self._sock_path, 0o600)
        self._srv.listen(8)
        self._running = True
        threading.Thread(target=self._accept_loop, daemon=True).start()

    def stop(self) -> None:
        self._running = False
        try:
            if self._srv:
                self._srv.close()
        except Exception:
            pass
        try:
            if self._sock_path.exists():
                self._sock_path.unlink()
        except Exception:
            pass

    def _accept_loop(self) -> None:
        assert self._srv is not None
        while self._running:
            try:
                conn, _ = self._srv.accept()
                threading.Thread(target=self._handle_conn, args=(conn,), daemon=True).start()
            except OSError:
                break

    def _handle_conn(self, conn: socket.socket) -> None:
        with conn:
            f = conn.makefile("rwb")
            while True:
                line = f.readline()
                if not line:
                    break
                try:
                    req = json.loads(line.decode("utf-8"))
                    resp = self._handler(req)
                except Exception as exc:
                    resp = {"ok": False, "error": str(exc)}
                f.write((json.dumps(resp) + "\n").encode("utf-8"))
                f.flush()


def send_or_autolaunch(action: str, params: dict[str, Any]) -> dict[str, Any]:
    sock_path = get_runtime_socket_path()
    try:
        return _send_raw(sock_path, action, params)
    except (FileNotFoundError, ConnectionRefusedError):
        launch = get_linux_launch_command()
        args = [launch[0], "--tray"] if launch[0].endswith("antipilot") else [sys.executable, "-m", "antipilot", "--tray"]
        subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
        deadline = time.monotonic() + 8.0
        while time.monotonic() < deadline:
            time.sleep(0.25)
            try:
                return _send_raw(sock_path, action, params)
            except (FileNotFoundError, ConnectionRefusedError):
                continue
        return {"ok": False, "error": "AntiPilot host is not running and failed to start."}


def _send_raw(sock_path: Path, action: str, params: dict[str, Any]) -> dict[str, Any]:
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as s:
        s.settimeout(30.0)
        s.connect(str(sock_path))
        payload = json.dumps({"action": action, "params": params}) + "\n"
        s.sendall(payload.encode("utf-8"))
        buf = bytearray()
        while True:
            chunk = s.recv(65536)
            if not chunk:
                break
            buf.extend(chunk)
            if b"\n" in chunk:
                break
        return json.loads(bytes(buf).decode("utf-8").splitlines()[0])


def now_hhmmss() -> str:
    return datetime.now().strftime("%H:%M:%S")
