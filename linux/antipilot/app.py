from __future__ import annotations

import json
import os
import subprocess
import threading
import time
import urllib.request
from pathlib import Path
from typing import Any, Callable

import gi

gi.require_version("Adw", "1")
gi.require_version("Gdk", "4.0")
gi.require_version("GdkPixbuf", "2.0")
gi.require_version("Gio", "2.0")
gi.require_version("GLib", "2.0")
gi.require_version("Gtk", "4.0")
from gi.repository import Adw, Gdk, GdkPixbuf, Gio, GLib, Gtk, Pango  # noqa: E402

from . import ANTIGRAVITY_DOWNLOAD_URL, APP_NAME, APP_VERSION, GITHUB_REPO, PLUGIN_REPO
from .backend import LinuxDesktopBackend, get_monitors_metadata, get_virtual_bounds
from .overlay import LinuxOverlayManager
from .protocol import (
    ActionLogEntry,
    HostSettings,
    SocketServer,
    detect_antigravity_environment,
    install_antigravity_plugin,
    is_autostart_enabled,
    load_settings,
    now_hhmmss,
    save_settings,
    set_autostart,
)

LOGO_SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="20" height="20">
  <defs>
    <linearGradient id="g" x1="0" y1="0" x2="1" y2="1">
      <stop offset="0%" stop-color="#2563EB"/>
      <stop offset="55%" stop-color="#7C3AED"/>
      <stop offset="100%" stop-color="#EF4444"/>
    </linearGradient>
  </defs>
  <path d="M16 10 L16 52 L27 41.5 L37 56 L43.5 52 L33.5 37.5 L48 35 Z" fill="{cursor_fill}"/>
  <circle cx="48" cy="14" r="7" fill="url(#g)"/>
</svg>
"""

APP_CSS = """
window.antipilot-window,
window.antipilot-window > contents {
  background-color: #0b0d12;
  color: #f8fafc;
  font-family: "Inter", "Plus Jakarta Sans", "Cantarell", sans-serif;
  border-radius: 12px;
}
window.antipilot-window.ap-light,
window.antipilot-window.ap-light > contents {
  background-color: #ffffff;
  color: #111111;
}
.ap-frame {
  background-color: #0b0d12;
  border: 1px solid #242a38;
  border-radius: 12px;
}
.ap-light .ap-frame {
  background-color: #ffffff;
  border: 1px solid #e5e7eb;
}
.ap-titlebar {
  background-color: #0f1117;
  border-bottom: 1px solid #1c202b;
  border-top-left-radius: 12px;
  border-top-right-radius: 12px;
  min-height: 44px;
  padding: 0 8px 0 16px;
}
.ap-light .ap-titlebar {
  background-color: #fafafb;
  border-bottom: 1px solid #eceef2;
}
.ap-title-main {
  font-size: 13.5px;
  font-weight: 600;
  color: #f8fafc;
}
.ap-light .ap-title-main { color: #111111; }
.ap-title-sub {
  font-size: 11.5px;
  color: #94a3b8;
}
.ap-light .ap-title-sub { color: #5f6368; }
.ap-chip {
  background-color: #1a1e29;
  border: 1px solid #242a38;
  border-radius: 10px;
  padding: 2px 9px;
  font-size: 11px;
  color: #94a3b8;
}
.ap-light .ap-chip {
  background-color: #f1f3f5;
  border-color: #e5e7eb;
  color: #5f6368;
}
.ap-chip-success {
  background-color: #0e221b;
  border: 1px solid #1d4233;
  color: #a7f3d0;
}
.ap-light .ap-chip-success {
  background-color: #ecfdf5;
  border-color: #a7f3d0;
  color: #065f46;
}
button.ap-caption-btn {
  background: transparent;
  background-image: none;
  border: none;
  box-shadow: none;
  border-radius: 8px;
  min-width: 38px;
  min-height: 32px;
  padding: 0;
  color: #94a3b8;
  font-size: 13px;
}
button.ap-caption-btn:hover {
  background-color: #212634;
  color: #f8fafc;
}
.ap-light button.ap-caption-btn { color: #5f6368; }
.ap-light button.ap-caption-btn:hover {
  background-color: #eaecef;
  color: #111111;
}
.ap-sidebar {
  background-color: #0f1117;
  border-right: 1px solid #1c202b;
  border-bottom-left-radius: 12px;
  padding: 10px 0 12px 0;
}
.ap-light .ap-sidebar {
  background-color: #fafafb;
  border-right: 1px solid #eceef2;
}
button.ap-nav-item {
  background: transparent;
  background-image: none;
  border: none;
  box-shadow: none;
  border-radius: 10px;
  min-height: 38px;
  margin: 2px 10px;
  padding: 0 12px 0 8px;
  color: #94a3b8;
  font-size: 13.5px;
  font-weight: 500;
}
button.ap-nav-item:hover {
  background-color: #212634;
  color: #f8fafc;
}
button.ap-nav-item.active {
  background-color: #192236;
  color: #f8fafc;
  font-weight: 600;
}
.ap-light button.ap-nav-item { color: #5f6368; }
.ap-light button.ap-nav-item:hover {
  background-color: #eaecef;
  color: #111111;
}
.ap-light button.ap-nav-item.active {
  background-color: #eef2ff;
  color: #111111;
}
.ap-nav-indicator {
  min-width: 3px;
  min-height: 16px;
  border-radius: 2px;
  background-color: transparent;
}
button.ap-nav-item.active .ap-nav-indicator {
  background-color: #3b82f6;
}
.ap-light button.ap-nav-item.active .ap-nav-indicator {
  background-color: #2563eb;
}
.ap-nav-icon {
  color: #94a3b8;
}
button.ap-nav-item.active .ap-nav-icon {
  color: #3b82f6;
}
.ap-light button.ap-nav-item.active .ap-nav-icon {
  color: #2563eb;
}
.ap-page-title {
  font-size: 22px;
  font-weight: 600;
  color: #f8fafc;
}
.ap-light .ap-page-title { color: #111111; }
.ap-page-sub {
  font-size: 12.5px;
  color: #94a3b8;
}
.ap-light .ap-page-sub { color: #5f6368; }
.ap-card {
  background-color: #141720;
  border: 1px solid #242a38;
  border-radius: 14px;
  padding: 16px 18px;
}
.ap-light .ap-card {
  background-color: #f8f9fa;
  border-color: #e5e7eb;
}
.ap-card-title {
  font-size: 14.5px;
  font-weight: 600;
  color: #f8fafc;
}
.ap-light .ap-card-title { color: #111111; }
.ap-subcard {
  background-color: #1a1e29;
  border: 1px solid #242a38;
  border-radius: 10px;
  padding: 9px 12px;
}
.ap-light .ap-subcard {
  background-color: #f1f3f5;
  border-color: #e5e7eb;
}
.ap-dim {
  font-size: 11.5px;
  color: #94a3b8;
}
.ap-light .ap-dim { color: #5f6368; }
.ap-micro {
  font-size: 10px;
  font-weight: 700;
  letter-spacing: 0.4px;
  color: #94a3b8;
}
.ap-light .ap-micro { color: #5f6368; }
.ap-hero {
  border-radius: 14px;
  border: 1px solid #242a38;
  padding: 0;
}
.ap-hero-armed { background-color: #0e221b; }
.ap-hero-paused { background-color: #261e0e; }
.ap-hero-stopped { background-color: #291216; }
.ap-light .ap-hero { border-color: #e5e7eb; }
.ap-light .ap-hero-armed { background-color: #ecfdf5; }
.ap-light .ap-hero-paused { background-color: #fffbeb; }
.ap-light .ap-hero-stopped { background-color: #fef2f2; }
.ap-rainbow-bar {
  min-height: 2px;
  border-top-left-radius: 14px;
  border-top-right-radius: 14px;
  background-image: linear-gradient(90deg, #2563eb, #7c3aed, #ef4444);
}
.ap-pulse-dot {
  min-width: 10px;
  min-height: 10px;
  border-radius: 999px;
}
.ap-dot-ok { background-color: #34d399; }
.ap-dot-warn { background-color: #fbbf24; }
.ap-dot-crit { background-color: #ef4444; }
.ap-hero-title {
  font-size: 18px;
  font-weight: 600;
}
.ap-hero-sub {
  font-size: 12.5px;
  opacity: 0.9;
}
.ap-fg-ok { color: #a7f3d0; }
.ap-fg-warn { color: #fde68a; }
.ap-fg-crit { color: #fecaca; }
.ap-light .ap-fg-ok { color: #065f46; }
.ap-light .ap-fg-warn { color: #92400e; }
.ap-light .ap-fg-crit { color: #991b1b; }

button.ap-btn-accent {
  background-color: #ffffff;
  background-image: none;
  color: #0b0d12;
  border: none;
  box-shadow: none;
  border-radius: 17px;
  padding: 8px 18px;
  font-size: 13px;
  font-weight: 600;
}
button.ap-btn-accent:hover { background-color: #e2e8f0; }
.ap-light button.ap-btn-accent {
  background-color: #111111;
  color: #ffffff;
}
.ap-light button.ap-btn-accent:hover { background-color: #27272a; }

button.ap-btn-secondary {
  background-color: #1a1e29;
  background-image: none;
  color: #f8fafc;
  border: 1px solid #242a38;
  box-shadow: none;
  border-radius: 17px;
  padding: 8px 16px;
  font-size: 13px;
  font-weight: 500;
}
button.ap-btn-secondary:hover { background-color: #212634; }
.ap-light button.ap-btn-secondary {
  background-color: #f1f3f5;
  color: #111111;
  border-color: #e5e7eb;
}
.ap-light button.ap-btn-secondary:hover { background-color: #eaecef; }

button.ap-btn-danger {
  background-color: #ef4444;
  background-image: none;
  color: #ffffff;
  border: none;
  box-shadow: none;
  border-radius: 17px;
  padding: 8px 18px;
  font-size: 13px;
  font-weight: 600;
}
button.ap-btn-danger:hover { opacity: 0.9; }

button.ap-filter-pill {
  background-color: #141720;
  background-image: none;
  color: #94a3b8;
  border: 1px solid #242a38;
  box-shadow: none;
  border-radius: 15px;
  padding: 6px 14px;
  font-size: 12.5px;
}
button.ap-filter-pill:hover { background-color: #212634; }
button.ap-filter-pill.active {
  background-color: #192236;
  border-color: #3b82f6;
  color: #f8fafc;
  font-weight: 600;
}
.ap-light button.ap-filter-pill {
  background-color: #f8f9fa;
  color: #5f6368;
  border-color: #e5e7eb;
}
.ap-light button.ap-filter-pill.active {
  background-color: #eef2ff;
  border-color: #2563eb;
  color: #111111;
}

.ap-badge-ok {
  background-color: #0e221b;
  color: #a7f3d0;
  border-radius: 10px;
  padding: 3px 10px;
  font-size: 11px;
  font-weight: 600;
}
.ap-badge-warn {
  background-color: #261e0e;
  color: #fde68a;
  border-radius: 10px;
  padding: 3px 10px;
  font-size: 11px;
  font-weight: 600;
}
.ap-light .ap-badge-ok { background-color: #ecfdf5; color: #065f46; }
.ap-light .ap-badge-warn { background-color: #fffbeb; color: #92400e; }

.ap-divider {
  background-color: #1c202b;
  min-height: 1px;
}
.ap-light .ap-divider { background-color: #eceef2; }

switch {
  background-color: transparent;
  border: 1.5px solid #94a3b8;
  border-radius: 10px;
  min-width: 40px;
  min-height: 20px;
}
switch:checked {
  background-color: #3b82f6;
  border-color: #3b82f6;
}
.ap-light switch:checked {
  background-color: #2563eb;
  border-color: #2563eb;
}
switch slider {
  min-width: 14px;
  min-height: 14px;
  border-radius: 7px;
  background-color: #94a3b8;
  margin: 2px;
}
switch:checked slider {
  background-color: #ffffff;
}
.ap-green-num {
  color: #34d399;
  font-size: 14px;
  font-weight: 600;
}
.ap-light .ap-green-num { color: #10b981; }
.ap-blue-num {
  color: #3b82f6;
  font-size: 14px;
  font-weight: 600;
}
.ap-light .ap-blue-num { color: #2563eb; }
.ap-mono {
  font-family: "JetBrains Mono", "Consolas", monospace;
  font-size: 12px;
  color: #94a3b8;
}
.ap-light .ap-mono { color: #5f6368; }
textview.ap-logview,
textview.ap-logview text {
  background-color: transparent;
  color: #f8fafc;
  font-family: "JetBrains Mono", "Consolas", monospace;
  font-size: 12px;
}
.ap-light textview.ap-logview text {
  color: #111111;
}
"""


def _svg_to_texture(svg_markup: str) -> Gdk.Texture | None:
    try:
        loader = GdkPixbuf.PixbufLoader.new_with_type("svg")
        loader.write(svg_markup.encode("utf-8"))
        loader.close()
        pb = loader.get_pixbuf()
        if pb:
            return Gdk.Texture.new_for_pixbuf(pb)
    except Exception:
        pass
    return None


def _get_screenshots_dir() -> Path:
    d = Path.home() / "Pictures" / "AntiPilot"
    d.mkdir(parents=True, exist_ok=True)
    return d


class AntiPilotController:
    def __init__(self, backend: LinuxDesktopBackend, overlay: LinuxOverlayManager | None = None) -> None:
        self.backend = backend
        self.settings: HostSettings = load_settings()
        self.logs: list[ActionLogEntry] = []
        self._lock = threading.Lock()
        self.on_changed: list[Callable[[], Any]] = []
        self.ai_cursor_x: int = getattr(backend, "ai_x", 0)
        self.ai_cursor_y: int = getattr(backend, "ai_y", 0)
        self.overlay = overlay if overlay is not None else LinuxOverlayManager()

    def sync_overlay(self) -> None:
        with self._lock:
            vis = bool(self.settings.separate_ai_cursor) and self.settings.state == "Armed"
            st = self.settings.state
            ax, ay = self.ai_cursor_x, self.ai_cursor_y
        self.overlay.update_cursor(ax, ay, vis, st)

    def add_log(self, action: str, detail: str, allowed: bool) -> None:
        entry = ActionLogEntry(now_hhmmss(), action, detail, allowed)
        with self._lock:
            self.logs.append(entry)
            if len(self.logs) > 400:
                self.logs.pop(0)
        self._notify()

    def _notify(self) -> None:
        for cb in self.on_changed:
            GLib.idle_add(cb)

    def set_state(self, new_state: str, reason: str) -> None:
        with self._lock:
            self.settings.state = new_state
        self.sync_overlay()
        self.add_log("STATE_CHANGE", f"{new_state} ({reason})", True)

    def handle_ipc(self, req: dict[str, Any]) -> dict[str, Any]:
        action = req.get("action", "")
        params = req.get("params") or {}

        with self._lock:
            snap = HostSettings(**self.settings.to_dict())

        if action == "get_state":
            cx, cy = self.backend.get_cursor_pos()
            mons = [m.__dict__ for m in get_monitors_metadata()]
            return {
                "ok": True,
                "data": {
                    "state": snap.state,
                    "session_type": self.backend.session_type,
                    "wayland_authorized": self.backend.portal.ready if self.backend.portal else True,
                    "permissions": {
                        "mouse": snap.allow_mouse,
                        "keyboard": snap.allow_keyboard,
                        "screenshots": snap.allow_screenshots,
                        "windowControl": snap.allow_window_control,
                        "separateAiCursor": snap.separate_ai_cursor,
                        "clickIndicator": snap.show_click_indicator,
                    },
                    "cursor": {"x": cx, "y": cy},
                    "ai_cursor": {"x": self.ai_cursor_x, "y": self.ai_cursor_y},
                    "monitors": mons,
                    "virtualScreen": dict(zip(["x", "y", "width", "height"], get_virtual_bounds())),
                },
            }

        if snap.state != "Armed":
            self.add_log(action, f"Blocked ({snap.state})", False)
            return {
                "ok": False,
                "error": f"AntiPilot is currently {snap.state}. Open AntiPilot and click Resume AI Control.",
            }

        try:
            if action == "wait":
                ms = max(1, min(30000, int(params.get("ms", 500))))
                time.sleep(ms / 1000.0)
                self.add_log(action, f"{ms}ms", True)
                return {"ok": True, "data": {"waited_ms": ms}}

            if action == "screenshot":
                if not snap.allow_screenshots:
                    self.add_log(action, "Screen Capture disabled", False)
                    return {"ok": False, "error": "Screen Capture is disabled in AntiPilot."}
                res = self.backend.capture_screenshot(
                    draw_cursor=bool(params.get("include_cursor", params.get("drawCursor", True))),
                    draw_grid=bool(params.get("draw_grid", params.get("drawGrid", False))),
                    max_width=int(params["max_width"]) if params.get("max_width") is not None else None,
                )
                meta = res["meta"]
                self.add_log(action, f"{meta['Width']}x{meta['Height']} ({meta['Backend']})", True)
                return {"ok": True, "imageBase64": res["imageBase64"], "data": meta}

            if action in ("mouse_move", "mouse_click", "mouse_down", "mouse_up", "mouse_drag", "mouse_scroll"):
                if not snap.allow_mouse:
                    self.add_log(action, "Mouse Control disabled", False)
                    return {"ok": False, "error": "Mouse Control is disabled in AntiPilot."}
                if action == "mouse_move":
                    x, y = int(params["x"]), int(params["y"])
                    self.ai_cursor_x, self.ai_cursor_y = self.backend.move_mouse(x, y)
                    self.sync_overlay()
                    self.add_log(action, f"({x}, {y})", True)
                    return {"ok": True, "data": {"x": self.ai_cursor_x, "y": self.ai_cursor_y}}
                if action == "mouse_click":
                    x = int(params["x"]) if params.get("x") is not None else None
                    y = int(params["y"]) if params.get("y") is not None else None
                    btn = str(params.get("button", "left"))
                    clicks = int(params.get("clicks", 1))
                    ax, ay = self.backend.mouse_click(x, y, btn, clicks)
                    self.ai_cursor_x, self.ai_cursor_y = ax, ay
                    self.sync_overlay()
                    if snap.show_click_indicator:
                        self.overlay.trigger_ripple(ax, ay, btn)
                    self.add_log(action, f"{btn} x{clicks} @ ({ax}, {ay})", True)
                    return {"ok": True, "data": {"x": ax, "y": ay}}
                if action == "mouse_down":
                    x = int(params["x"]) if params.get("x") is not None else None
                    y = int(params["y"]) if params.get("y") is not None else None
                    ax, ay = self.backend.mouse_button(x, y, str(params.get("button", "left")), True)
                    self.ai_cursor_x, self.ai_cursor_y = ax, ay
                    self.sync_overlay()
                    self.add_log(action, f"({ax}, {ay})", True)
                    return {"ok": True, "data": {"x": ax, "y": ay}}
                if action == "mouse_up":
                    x = int(params["x"]) if params.get("x") is not None else None
                    y = int(params["y"]) if params.get("y") is not None else None
                    ax, ay = self.backend.mouse_button(x, y, str(params.get("button", "left")), False)
                    self.ai_cursor_x, self.ai_cursor_y = ax, ay
                    self.sync_overlay()
                    self.add_log(action, f"({ax}, {ay})", True)
                    return {"ok": True, "data": {"x": ax, "y": ay}}
                if action == "mouse_drag":
                    sx = int(params["start_x"] if "start_x" in params else params["startX"])
                    sy = int(params["start_y"] if "start_y" in params else params["startY"])
                    ex = int(params["end_x"] if "end_x" in params else params["endX"])
                    ey = int(params["end_y"] if "end_y" in params else params["endY"])
                    dur = int(params.get("duration_ms", params.get("durationMs", 250)))
                    ax, ay = self.backend.mouse_drag(sx, sy, ex, ey, str(params.get("button", "left")), dur)
                    self.ai_cursor_x, self.ai_cursor_y = ax, ay
                    self.sync_overlay()
                    self.add_log(action, f"({sx},{sy}) -> ({ex},{ey})", True)
                    return {"ok": True, "data": {"endX": ax, "endY": ay}}
                if action == "mouse_scroll":
                    dy = int(params.get("delta_y", params.get("delta", 0)))
                    dx = int(params.get("delta_x", 0))
                    x = int(params["x"]) if params.get("x") is not None else None
                    y = int(params["y"]) if params.get("y") is not None else None
                    self.backend.mouse_scroll(dx, dy, x, y)
                    self.add_log(action, f"dx={dx}, dy={dy}", True)
                    return {"ok": True, "data": {"delta_x": dx, "delta_y": dy}}

            if action in ("type_text", "key_press", "hotkey"):
                if not snap.allow_keyboard:
                    self.add_log(action, "Keyboard Input disabled", False)
                    return {"ok": False, "error": "Keyboard Input is disabled in AntiPilot."}
                if action == "type_text":
                    txt = str(params.get("text", ""))
                    interval_ms = int(params.get("interval_ms", 0))
                    press_enter = bool(params.get("press_enter", params.get("pressEnter", False)))
                    self.backend.type_text(txt, interval_ms=interval_ms)
                    if press_enter:
                        self.backend.key_press("enter", 1)
                    self.add_log(action, f"{len(txt)} chars" + (" + Enter" if press_enter else ""), True)
                    return {"ok": True, "data": {"typed_chars": len(txt), "pressed_enter": press_enter}}
                if action == "key_press":
                    key = str(params["key"])
                    presses = int(params.get("presses", 1))
                    self.backend.key_press(key, presses)
                    self.add_log(action, f"{key} x{presses}", True)
                    return {"ok": True, "data": {"key": key}}
                if action == "hotkey":
                    keys = [str(k) for k in params.get("keys", [])]
                    self.backend.hotkey(keys)
                    self.add_log(action, "+".join(keys), True)
                    return {"ok": True, "data": {"keys": keys}}

            if action in ("list_windows", "focus_window"):
                if not snap.allow_window_control:
                    self.add_log(action, "Window Control disabled", False)
                    return {"ok": False, "error": "Window Control is disabled in AntiPilot."}
                if action == "list_windows":
                    wins = self.backend.list_windows()
                    self.add_log(action, f"{len(wins)} windows", True)
                    return {"ok": True, "data": {"windows": wins, "session_type": self.backend.session_type}}
                if action == "focus_window":
                    res = self.backend.focus_window(params.get("hwnd"), params.get("title"))
                    self.add_log(action, json.dumps(res), True)
                    return {"ok": True, "data": res}

            return {"ok": False, "error": f"Unknown action: {action}"}
        except Exception as exc:
            self.add_log(action, f"Error: {exc}", False)
            return {"ok": False, "error": str(exc)}


class AntiPilotWindow(Adw.ApplicationWindow):
    def __init__(self, app: Adw.Application, controller: AntiPilotController) -> None:
        super().__init__(application=app, title=APP_NAME)
        self.set_default_size(900, 640)
        self.set_size_request(760, 540)
        self.set_decorated(False)
        self.controller = controller
        self._suppress_ui_events = False
        self._log_filter = "all"
        self.add_css_class("antipilot-window")

        self.toast_overlay = Adw.ToastOverlay()
        self.set_content(self.toast_overlay)

        frame = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True, vexpand=True)
        frame.add_css_class("ap-frame")
        self.toast_overlay.set_child(frame)

        # Frameless Title Bar matching Windows MainWindow.xaml
        title_handle = Gtk.WindowHandle()
        title_bar = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=0)
        title_bar.add_css_class("ap-titlebar")
        title_handle.set_child(title_bar)

        left_lockup = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=0, valign=Gtk.Align.CENTER, hexpand=True)
        self.logo_img = Gtk.Image(pixel_size=20, margin_end=10)
        left_lockup.append(self.logo_img)

        lbl_app = Gtk.Label(label="AntiPilot")
        lbl_app.add_css_class("ap-title-main")
        left_lockup.append(lbl_app)

        lbl_for = Gtk.Label(label="for Google Antigravity", margin_start=6)
        lbl_for.add_css_class("ap-title-sub")
        left_lockup.append(lbl_for)

        sess_label = "Wayland" if self.controller.backend.session_type == "wayland" else "X11"
        self.session_chip = Gtk.Label(label=sess_label, margin_start=10)
        self.session_chip.add_css_class("ap-chip")
        left_lockup.append(self.session_chip)
        title_bar.append(left_lockup)

        caption_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=2, valign=Gtk.Align.CENTER)
        self.btn_theme = Gtk.Button(tooltip_text="Toggle Light / Dark Mode")
        self.btn_theme.add_css_class("ap-caption-btn")
        self.btn_theme.connect("clicked", self._toggle_theme)
        caption_box.append(self.btn_theme)

        btn_min = Gtk.Button(label="─", tooltip_text="Minimize")
        btn_min.add_css_class("ap-caption-btn")
        btn_min.connect("clicked", lambda _: self.minimize())
        caption_box.append(btn_min)

        btn_max = Gtk.Button(label="□", tooltip_text="Maximize / Restore")
        btn_max.add_css_class("ap-caption-btn")
        btn_max.connect("clicked", self._toggle_maximize)
        caption_box.append(btn_max)

        btn_close = Gtk.Button(label="✕", tooltip_text="Hide to Background")
        btn_close.add_css_class("ap-caption-btn")
        btn_close.connect("clicked", lambda _: self.set_visible(False))
        caption_box.append(btn_close)

        title_bar.append(caption_box)
        frame.append(title_handle)

        # Body: 216px Left Navigation Rail + Content Grid
        body = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, vexpand=True, hexpand=True)
        frame.append(body)

        sidebar = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, width_request=216)
        sidebar.add_css_class("ap-sidebar")
        body.append(sidebar)

        nav_list = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, vexpand=True)
        sidebar.append(nav_list)

        self.stack = Gtk.Stack(transition_type=Gtk.StackTransitionType.CROSSFADE, hexpand=True, vexpand=True)
        body.append(self.stack)

        self.nav_buttons: dict[str, Gtk.Button] = {}
        nav_items = [
            ("control", "go-home-symbolic", "Control"),
            ("guide", "dialog-information-symbolic", "Quick Start"),
            ("activity", "document-open-recent-symbolic", "Activity Log"),
            ("system", "video-display-symbolic", "System & Displays"),
            ("settings", "emblem-system-symbolic", "Settings"),
        ]
        for key, icon_name, label in nav_items:
            btn = Gtk.Button()
            btn.add_css_class("ap-nav-item")
            row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=0)
            ind = Gtk.Box(valign=Gtk.Align.CENTER)
            ind.add_css_class("ap-nav-indicator")
            ico = Gtk.Image.new_from_icon_name(icon_name)
            ico.set_pixel_size(15)
            ico.set_margin_start(6)
            ico.set_margin_end(8)
            ico.add_css_class("ap-nav-icon")
            txt = Gtk.Label(label=label, xalign=0, hexpand=True)
            row.append(ind)
            row.append(ico)
            row.append(txt)
            btn.set_child(row)
            btn.connect("clicked", self._on_nav_clicked, key)
            nav_list.append(btn)
            self.nav_buttons[key] = btn

        sidebar_footer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_start=10, margin_end=10)
        lbl_ver = Gtk.Label(label=f"AntiPilot v{APP_VERSION} • by Realm", xalign=0, margin_start=8, margin_bottom=8)
        lbl_ver.add_css_class("ap-dim")
        sidebar_footer.append(lbl_ver)

        btn_exit = Gtk.Button(label="Exit Host", hexpand=True)
        btn_exit.add_css_class("ap-btn-secondary")
        btn_exit.connect("clicked", lambda _: self.get_application().quit())
        sidebar_footer.append(btn_exit)
        sidebar.append(sidebar_footer)

        # Build the 5 pages identical to Windows MainWindow.xaml
        self.stack.add_named(self._build_control_page(), "control")
        self.stack.add_named(self._build_guide_page(), "guide")
        self.stack.add_named(self._build_activity_page(), "activity")
        self.stack.add_named(self._build_system_page(), "system")
        self.stack.add_named(self._build_settings_page(), "settings")

        self._apply_theme_class()
        self.controller.on_changed.append(self._refresh_ui)
        self._refresh_guide()
        self._refresh_install_info()
        self._refresh_ui()

        env = detect_antigravity_environment()
        start_tab = "guide" if (not self.controller.settings.onboarding_seen or not env.antigravity_installed or not (env.plugin_installed and env.plugin_linked)) else "control"
        if not self.controller.settings.onboarding_seen:
            self.controller.settings.onboarding_seen = True
            save_settings(self.controller.settings)
        self._select_nav(start_tab)

        GLib.timeout_add(350, self._tick_telemetry)

    def _toggle_maximize(self, _btn: Gtk.Button) -> None:
        if self.is_maximized():
            self.unmaximize()
        else:
            self.maximize()

    def _apply_theme_class(self) -> None:
        style_mgr = Adw.StyleManager.get_default()
        is_dark = self.controller.settings.dark_mode
        if is_dark:
            style_mgr.set_color_scheme(Adw.ColorScheme.FORCE_DARK)
            self.remove_css_class("ap-light")
            self.btn_theme.set_label("☀")
        else:
            style_mgr.set_color_scheme(Adw.ColorScheme.FORCE_LIGHT)
            self.add_css_class("ap-light")
            self.btn_theme.set_label("☾")

        cursor_fill = "#F8FAFC" if is_dark else "#111111"
        tex = _svg_to_texture(LOGO_SVG.format(cursor_fill=cursor_fill))
        if tex:
            self.logo_img.set_from_paintable(tex)

        self._suppress_ui_events = True
        if hasattr(self, "sw_dark"):
            self.sw_dark.set_active(is_dark)
        self._suppress_ui_events = False

    def _toggle_theme(self, _btn: Gtk.Widget) -> None:
        self.controller.settings.dark_mode = not self.controller.settings.dark_mode
        save_settings(self.controller.settings)
        self._apply_theme_class()

    def _select_nav(self, key: str) -> None:
        for k, btn in self.nav_buttons.items():
            if k == key:
                btn.add_css_class("active")
            else:
                btn.remove_css_class("active")
        self.stack.set_visible_child_name(key)
        if key == "guide":
            self._refresh_guide()
        elif key == "system":
            self._refresh_system()
        elif key == "settings":
            self._refresh_install_info()

    def _on_nav_clicked(self, _btn: Gtk.Button, key: str) -> None:
        self._select_nav(key)

    # ── PAGE 1: CONTROL ──────────────────────────────────────────────────────
    def _build_control_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        top_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_bottom=14)
        hdr = Gtk.Label(label="Desktop Control", xalign=0, hexpand=True)
        hdr.add_css_class("ap-page-title")
        host_chip = Gtk.Label(label="Antigravity MCP Host", valign=Gtk.Align.CENTER)
        host_chip.add_css_class("ap-chip")
        top_row.append(hdr)
        top_row.append(host_chip)
        box.append(top_row)

        # Hero Status Card with 2px full-bleed rainbow bar
        self.hero_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_bottom=14)
        self.hero_box.add_css_class("ap-hero")
        self.hero_box.add_css_class("ap-hero-armed")
        rainbow = Gtk.Box()
        rainbow.add_css_class("ap-rainbow-bar")
        self.hero_box.append(rainbow)

        hero_top = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_top=16, margin_start=20, margin_end=20)
        hero_left = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=12, hexpand=True, valign=Gtk.Align.CENTER)
        self.status_dot = Gtk.Box(valign=Gtk.Align.CENTER)
        self.status_dot.add_css_class("ap-pulse-dot")
        self.status_dot.add_css_class("ap-dot-ok")
        hero_left.append(self.status_dot)

        hero_titles = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        self.lbl_hero_state = Gtk.Label(label="ARMED", xalign=0)
        self.lbl_hero_state.add_css_class("ap-hero-title")
        self.lbl_hero_state.add_css_class("ap-fg-ok")
        self.lbl_hero_sub = Gtk.Label(label="AI mouse, keyboard & screen control is active", xalign=0)
        self.lbl_hero_sub.add_css_class("ap-hero-sub")
        self.lbl_hero_sub.add_css_class("ap-fg-ok")
        hero_titles.append(self.lbl_hero_state)
        hero_titles.append(self.lbl_hero_sub)
        hero_left.append(hero_titles)
        hero_top.append(hero_left)

        self.lbl_kill_pill = Gtk.Label(label="Emergency Stop: App / Tray", valign=Gtk.Align.START)
        self.lbl_kill_pill.add_css_class("ap-chip")
        hero_top.append(self.lbl_kill_pill)
        self.hero_box.append(hero_top)

        btn_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_top=16, margin_bottom=18, margin_start=20, margin_end=20)
        self.btn_pause = Gtk.Button(label="Pause AI Control")
        self.btn_pause.add_css_class("ap-btn-accent")
        self.btn_pause.connect("clicked", self._on_pause_clicked)

        btn_stop = Gtk.Button(label="Emergency Stop")
        btn_stop.add_css_class("ap-btn-danger")
        btn_stop.connect("clicked", lambda _: self.controller.set_state("EmergencyStopped", "Stop button"))

        self.btn_portal = Gtk.Button(label="Authorize Wayland Access")
        self.btn_portal.add_css_class("ap-btn-secondary")
        self.btn_portal.connect("clicked", self._on_authorize_wayland)
        if self.controller.backend.session_type != "wayland":
            self.btn_portal.set_label("X11 Session Active")
            self.btn_portal.set_sensitive(False)

        btn_row.append(self.btn_pause)
        btn_row.append(btn_stop)
        btn_row.append(self.btn_portal)
        self.hero_box.append(btn_row)
        box.append(self.hero_box)

        # Two-column grid (1.25 : 1 proportion)
        cols = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=12, hexpand=True)
        box.append(cols)

        # Left Card: Permissions & Cursor
        perm_card = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0, hexpand=True)
        perm_card.add_css_class("ap-card")
        perm_title = Gtk.Label(label="Permissions & Cursor", xalign=0, margin_bottom=12)
        perm_title.add_css_class("ap-card-title")
        perm_card.append(perm_title)

        self.sw_ai_cursor = self._make_perm_row(
            perm_card,
            "Separate AI Cursor",
            "Keep your mouse free while Anti uses an AI pointer",
            self.controller.settings.separate_ai_cursor,
            "separate_ai_cursor",
            bold=True,
        )
        div = Gtk.Box(margin_top=2, margin_bottom=12)
        div.add_css_class("ap-divider")
        perm_card.append(div)

        self.sw_mouse = self._make_perm_row(perm_card, "Mouse Control", "Move, click, drag, and scroll", self.controller.settings.allow_mouse, "allow_mouse")
        self.sw_kbd = self._make_perm_row(perm_card, "Keyboard Input", "Type text and trigger hotkeys", self.controller.settings.allow_keyboard, "allow_keyboard")
        self.sw_screen = self._make_perm_row(perm_card, "Screen Capture", "Read display frames & cursor", self.controller.settings.allow_screenshots, "allow_screenshots")
        self.sw_win = self._make_perm_row(perm_card, "Window Focus & List", "Inspect and switch windows", self.controller.settings.allow_window_control, "allow_window_control")
        self.sw_ripple = self._make_perm_row(perm_card, "Click Indicator", "Show brief ring on AI clicks", self.controller.settings.show_click_indicator, "show_click_indicator", bottom_margin=0)
        cols.append(perm_card)

        # Right Card: Live Telemetry
        tele_card = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0, width_request=280)
        tele_card.add_css_class("ap-card")
        tele_title = Gtk.Label(label="Live Telemetry", xalign=0, margin_bottom=12)
        tele_title.add_css_class("ap-card-title")
        tele_card.append(tele_title)

        sub1 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, homogeneous=True, margin_bottom=8)
        sub1.add_css_class("ap-subcard")
        ai_col = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        lbl_ai_k = Gtk.Label(label="AI CURSOR", xalign=0)
        lbl_ai_k.add_css_class("ap-micro")
        self.lbl_ai_cursor = Gtk.Label(label="0, 0", xalign=0, margin_top=2)
        self.lbl_ai_cursor.add_css_class("ap-green-num")
        ai_col.append(lbl_ai_k)
        ai_col.append(self.lbl_ai_cursor)

        my_col = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        lbl_my_k = Gtk.Label(label="YOUR CURSOR", xalign=0)
        lbl_my_k.add_css_class("ap-micro")
        self.lbl_cursor = Gtk.Label(label="0, 0", xalign=0, margin_top=2)
        self.lbl_cursor.add_css_class("ap-blue-num")
        my_col.append(lbl_my_k)
        my_col.append(self.lbl_cursor)

        sub1.append(ai_col)
        sub1.append(my_col)
        tele_card.append(sub1)

        sub2 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_bottom=8)
        sub2.add_css_class("ap-subcard")
        lbl_win_k = Gtk.Label(label="ACTIVE SESSION / PORTAL", xalign=0)
        lbl_win_k.add_css_class("ap-micro")
        self.lbl_live_session = Gtk.Label(label="—", xalign=0, margin_top=2, ellipsize=Pango.EllipsizeMode.END)
        self.lbl_portal = Gtk.Label(label="", xalign=0, margin_top=2)
        self.lbl_portal.add_css_class("ap-dim")
        sub2.append(lbl_win_k)
        sub2.append(self.lbl_live_session)
        sub2.append(self.lbl_portal)
        tele_card.append(sub2)

        sub3 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_bottom=12)
        sub3.add_css_class("ap-subcard")
        lbl_dsp_k = Gtk.Label(label="DISPLAY & DPI", xalign=0)
        lbl_dsp_k.add_css_class("ap-micro")
        self.lbl_live_display = Gtk.Label(label="—", xalign=0, margin_top=2)
        sub3.append(lbl_dsp_k)
        sub3.append(self.lbl_live_display)
        tele_card.append(sub3)

        btn_shots = Gtk.Button(label="Open Screenshots Folder", hexpand=True)
        btn_shots.add_css_class("ap-btn-secondary")
        btn_shots.connect("clicked", self._open_screenshots_folder)
        tele_card.append(btn_shots)

        cols.append(tele_card)
        return scroll

    def _make_perm_row(
        self,
        parent: Gtk.Box,
        title: str,
        subtitle: str,
        initial: bool,
        attr: str,
        bold: bool = False,
        bottom_margin: int = 12,
    ) -> Gtk.Switch:
        row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=12, margin_bottom=bottom_margin)
        txt_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True, valign=Gtk.Align.CENTER)
        t_lbl = Gtk.Label(label=title, xalign=0)
        if bold:
            t_lbl.set_markup(f"<b>{GLib.markup_escape_text(title)}</b>")
        s_lbl = Gtk.Label(label=subtitle, xalign=0)
        s_lbl.add_css_class("ap-dim")
        txt_box.append(t_lbl)
        txt_box.append(s_lbl)

        sw = Gtk.Switch(active=initial, valign=Gtk.Align.CENTER)
        sw.connect("notify::active", self._on_perm_switch, attr)
        row.append(txt_box)
        row.append(sw)
        parent.append(row)
        return sw

    def _on_perm_switch(self, sw: Gtk.Switch, _pspec: Any, attr: str) -> None:
        if self._suppress_ui_events:
            return
        setattr(self.controller.settings, attr, sw.get_active())
        save_settings(self.controller.settings)
        if attr == "separate_ai_cursor":
            self.controller.sync_overlay()

    def _on_pause_clicked(self, _btn: Gtk.Button) -> None:
        next_state = "Paused" if self.controller.settings.state == "Armed" else "Armed"
        self.controller.set_state(next_state, "Toggle button")

    def _on_authorize_wayland(self, _btn: Gtk.Button) -> None:
        def worker() -> None:
            _ok, msg = self.controller.backend.authorize_wayland()
            GLib.idle_add(self._show_toast, msg)
            GLib.idle_add(self._refresh_ui)

        threading.Thread(target=worker, daemon=True).start()

    def _open_screenshots_folder(self, _btn: Gtk.Widget) -> None:
        path = _get_screenshots_dir()
        Gio.AppInfo.launch_default_for_uri(path.as_uri(), None)

    # ── PAGE 2: QUICK START GUIDE ────────────────────────────────────────────
    def _build_guide_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        top = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_bottom=14)
        titles = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True)
        hdr = Gtk.Label(label="Quick Start Guide", xalign=0)
        hdr.add_css_class("ap-page-title")
        sub = Gtk.Label(label="Automatic Google Antigravity check, plugin setup, and usage walkthrough", xalign=0)
        sub.add_css_class("ap-page-sub")
        titles.append(hdr)
        titles.append(sub)
        btn_recheck = Gtk.Button(label="Re-check Setup", valign=Gtk.Align.CENTER)
        btn_recheck.add_css_class("ap-btn-secondary")
        btn_recheck.connect("clicked", lambda _: self._refresh_guide())
        top.append(titles)
        top.append(btn_recheck)
        box.append(top)

        # Card 1: Install Antigravity
        c1 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0, margin_bottom=12)
        c1.add_css_class("ap-card")
        r1 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_bottom=6)
        t1 = Gtk.Label(label="1. Install Google Antigravity", xalign=0, hexpand=True)
        t1.add_css_class("ap-card-title")
        self.lbl_agy_badge = Gtk.Label(label="Checking...")
        self.lbl_agy_badge.add_css_class("ap-badge-warn")
        r1.append(t1)
        r1.append(self.lbl_agy_badge)
        c1.append(r1)

        self.lbl_agy_detail = Gtk.Label(label="", xalign=0, wrap=True, margin_bottom=12)
        self.lbl_agy_detail.add_css_class("ap-page-sub")
        c1.append(self.lbl_agy_detail)

        act1 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        self.btn_dl_agy = Gtk.Button(label="Download Google Antigravity")
        self.btn_dl_agy.add_css_class("ap-btn-accent")
        self.btn_dl_agy.connect("clicked", lambda _: Gio.AppInfo.launch_default_for_uri(ANTIGRAVITY_DOWNLOAD_URL, None))
        btn_chk = Gtk.Button(label="Check Again")
        btn_chk.add_css_class("ap-btn-secondary")
        btn_chk.connect("clicked", lambda _: self._refresh_guide())
        act1.append(self.btn_dl_agy)
        act1.append(btn_chk)
        c1.append(act1)
        box.append(c1)

        # Card 2: Single-Click Install Plugin
        c2 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0, margin_bottom=12)
        c2.add_css_class("ap-card")
        r2 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_bottom=6)
        t2 = Gtk.Label(label="2. Install AntiPilot Plugin (antipilot-pc)", xalign=0, hexpand=True)
        t2.add_css_class("ap-card-title")
        self.lbl_plugin_badge = Gtk.Label(label="Checking...")
        self.lbl_plugin_badge.add_css_class("ap-badge-warn")
        r2.append(t2)
        r2.append(self.lbl_plugin_badge)
        c2.append(r2)

        self.lbl_plugin_detail = Gtk.Label(label="", xalign=0, wrap=True, margin_bottom=12)
        self.lbl_plugin_detail.add_css_class("ap-page-sub")
        c2.append(self.lbl_plugin_detail)

        act2 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btn_install_plugin = Gtk.Button(label="Install Plugin to Antigravity")
        btn_install_plugin.add_css_class("ap-btn-accent")
        btn_install_plugin.connect("clicked", self._on_install_plugin)
        btn_plugin = Gtk.Button(label="Open Plugin Repo")
        btn_plugin.add_css_class("ap-btn-secondary")
        btn_plugin.connect("clicked", lambda _: Gio.AppInfo.launch_default_for_uri(PLUGIN_REPO, None))
        act2.append(btn_install_plugin)
        act2.append(btn_plugin)
        c2.append(act2)
        box.append(c2)

        # Card 3: How to Use AntiPilot
        c3 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        c3.add_css_class("ap-card")
        t3 = Gtk.Label(label="3. How to Use AntiPilot", xalign=0, margin_bottom=10)
        t3.add_css_class("ap-card-title")
        c3.append(t3)

        for tip in [
            "• Keep AntiPilot open (or running in background) in the ARMED state with the permissions you want enabled.",
            "• Open Google Antigravity and type /pc-control followed by a task—for example: \"/pc-control Take a screenshot and summarize open windows\".",
            "• On Wayland desktops (Zorin OS / Ubuntu / Debian GNOME), click Authorize Wayland Access once on the Control tab.",
            "• Click Emergency Stop at any time to immediately halt AI mouse and keyboard input.",
        ]:
            lbl_tip = Gtk.Label(label=tip, xalign=0, wrap=True, margin_bottom=6)
            lbl_tip.add_css_class("ap-page-sub")
            c3.append(lbl_tip)

        btn_go = Gtk.Button(label="Go to Control Dashboard", halign=Gtk.Align.START, margin_top=6)
        btn_go.add_css_class("ap-btn-accent")
        btn_go.connect("clicked", lambda _: self._select_nav("control"))
        c3.append(btn_go)
        box.append(c3)

        return scroll

    def _on_install_plugin(self, _btn: Gtk.Button) -> None:
        ok, target = install_antigravity_plugin()
        self._refresh_guide()
        self._refresh_install_info()
        self._show_toast(f"Installed AntiPilot plugin & MCP in {target}" if ok else f"Plugin install failed: {target}")

    # ── PAGE 3: ACTIVITY LOG ─────────────────────────────────────────────────
    def _build_activity_page(self) -> Gtk.Widget:
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)

        top = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_bottom=12)
        titles = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True)
        hdr = Gtk.Label(label="Activity Log", xalign=0)
        hdr.add_css_class("ap-page-title")
        sub = Gtk.Label(label="Real-time audit trail of mouse, keyboard, and screen actions", xalign=0)
        sub.add_css_class("ap-page-sub")
        titles.append(hdr)
        titles.append(sub)

        btns = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, valign=Gtk.Align.CENTER)
        btn_shots = Gtk.Button(label="Screenshots")
        btn_shots.add_css_class("ap-btn-secondary")
        btn_shots.connect("clicked", self._open_screenshots_folder)
        btn_clr = Gtk.Button(label="Clear Log")
        btn_clr.add_css_class("ap-btn-secondary")
        btn_clr.connect("clicked", self._on_clear_log)
        btns.append(btn_shots)
        btns.append(btn_clr)
        top.append(titles)
        top.append(btns)
        box.append(top)

        filter_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6, margin_bottom=12)
        self.filter_btns: dict[str, Gtk.Button] = {}
        for key, lbl in (("all", "All"), ("allowed", "Allowed"), ("blocked", "Blocked")):
            b = Gtk.Button(label=lbl)
            b.add_css_class("ap-filter-pill")
            if key == "all":
                b.add_css_class("active")
            b.connect("clicked", self._on_filter_clicked, key)
            filter_row.append(b)
            self.filter_btns[key] = b
        box.append(filter_row)

        self.log_buffer = Gtk.TextBuffer()
        tv = Gtk.TextView(buffer=self.log_buffer, editable=False, monospace=True, top_margin=4, bottom_margin=4, left_margin=4, right_margin=4)
        tv.add_css_class("ap-logview")
        sc = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        sc.set_child(tv)
        sc.add_css_class("ap-card")
        box.append(sc)
        return box

    def _on_filter_clicked(self, _btn: Gtk.Button, key: str) -> None:
        self._log_filter = key
        for k, b in self.filter_btns.items():
            if k == key:
                b.add_css_class("active")
            else:
                b.remove_css_class("active")
        self._refresh_ui()

    def _on_clear_log(self, _btn: Gtk.Button) -> None:
        self.controller.logs.clear()
        self._refresh_ui()

    # ── PAGE 4: SYSTEM & DISPLAYS ────────────────────────────────────────────
    def _build_system_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        top = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, margin_bottom=14)
        titles = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True)
        hdr = Gtk.Label(label="System & Displays", xalign=0)
        hdr.add_css_class("ap-page-title")
        sub = Gtk.Label(label="Monitors, DPI scaling, session portal status, and open windows", xalign=0)
        sub.add_css_class("ap-page-sub")
        titles.append(hdr)
        titles.append(sub)
        btn_ref = Gtk.Button(label="Refresh", valign=Gtk.Align.CENTER)
        btn_ref.add_css_class("ap-btn-secondary")
        btn_ref.connect("clicked", lambda _: self._refresh_system())
        top.append(titles)
        top.append(btn_ref)
        box.append(top)

        c1 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8, margin_bottom=12)
        c1.add_css_class("ap-card")
        t1 = Gtk.Label(label="Connected Displays", xalign=0)
        t1.add_css_class("ap-card-title")
        self.lbl_displays = Gtk.Label(label="Loading...", xalign=0, wrap=True)
        self.lbl_displays.add_css_class("ap-mono")
        c1.append(t1)
        c1.append(self.lbl_displays)
        box.append(c1)

        c2 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        c2.add_css_class("ap-card")
        t2 = Gtk.Label(label="Visible Top-Level Windows", xalign=0)
        t2.add_css_class("ap-card-title")
        self.lbl_windows = Gtk.Label(label="Loading...", xalign=0, wrap=True)
        self.lbl_windows.add_css_class("ap-mono")
        sc_w = Gtk.ScrolledWindow(min_content_height=220)
        sc_w.set_child(self.lbl_windows)
        c2.append(t2)
        c2.append(sc_w)
        box.append(c2)

        self._refresh_system()
        return scroll

    # ── PAGE 5: SETTINGS ─────────────────────────────────────────────────────
    def _build_settings_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        hdr = Gtk.Label(label="Settings", xalign=0, margin_bottom=14)
        hdr.add_css_class("ap-page-title")
        box.append(hdr)

        # Card 1: Appearance & Startup
        c1 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0, margin_bottom=12)
        c1.add_css_class("ap-card")
        t1 = Gtk.Label(label="Appearance & Startup", xalign=0, margin_bottom=12)
        t1.add_css_class("ap-card-title")
        c1.append(t1)

        self.sw_dark = self._make_custom_switch(
            c1,
            "Dark Mode",
            "Use obsidian dark theme",
            self.controller.settings.dark_mode,
            self._on_dark_switch,
            bottom_margin=12,
        )
        div = Gtk.Box(margin_bottom=12)
        div.add_css_class("ap-divider")
        c1.append(div)
        self.sw_autostart = self._make_custom_switch(
            c1,
            "Launch in Background on Sign-In",
            "Start AntiPilot minimized at desktop login",
            is_autostart_enabled(),
            self._on_autostart_switch,
            bottom_margin=0,
        )
        box.append(c1)

        # Card 2: Installation & Antigravity Plugin
        c2 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0, margin_bottom=12)
        c2.add_css_class("ap-card")
        t2 = Gtk.Label(label="Installation & Antigravity Plugin", xalign=0, margin_bottom=8)
        t2.add_css_class("ap-card-title")
        c2.append(t2)

        self.lbl_install_path = Gtk.Label(label="Executable: —", xalign=0, wrap=True, margin_bottom=4)
        self.lbl_install_path.add_css_class("ap-dim")
        self.lbl_mcp_link_path = Gtk.Label(label="Antigravity Plugin target: —", xalign=0, wrap=True, margin_bottom=12)
        self.lbl_mcp_link_path.add_css_class("ap-dim")
        c2.append(self.lbl_install_path)
        c2.append(self.lbl_mcp_link_path)

        btn_row2 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        btn_inst = Gtk.Button(label="Install Plugin to Antigravity")
        btn_inst.add_css_class("ap-btn-accent")
        btn_inst.connect("clicked", self._on_install_plugin)
        btn_repo = Gtk.Button(label="Open Releases")
        btn_repo.add_css_class("ap-btn-secondary")
        btn_repo.connect("clicked", lambda _: Gio.AppInfo.launch_default_for_uri(f"https://github.com/{GITHUB_REPO}/releases", None))
        btn_row2.append(btn_inst)
        btn_row2.append(btn_repo)
        c2.append(btn_row2)
        box.append(c2)

        # Card 3: GitHub Auto-Updates
        c3 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        c3.add_css_class("ap-card")
        t3 = Gtk.Label(label="GitHub & APT Auto-Updates", xalign=0, margin_bottom=4)
        t3.add_css_class("ap-card-title")
        c3.append(t3)

        self.lbl_update_status = Gtk.Label(label=f"Version {APP_VERSION}  •  Updates from github.com/{GITHUB_REPO}", xalign=0, wrap=True, margin_bottom=12)
        self.lbl_update_status.add_css_class("ap-dim")
        c3.append(self.lbl_update_status)

        self.sw_daily = self._make_custom_switch(
            c3,
            "Check GitHub Releases Daily",
            "Checks for newer Debian .deb releases or APT updates",
            self.controller.settings.check_daily,
            self._on_daily_switch,
            bottom_margin=12,
        )

        btn_rel = Gtk.Button(label="Check for Updates", halign=Gtk.Align.START)
        btn_rel.add_css_class("ap-btn-accent")
        btn_rel.connect("clicked", self._on_check_updates)
        c3.append(btn_rel)
        box.append(c3)

        return scroll

    def _make_custom_switch(
        self,
        parent: Gtk.Box,
        title: str,
        subtitle: str,
        initial: bool,
        callback: Callable[[Gtk.Switch, Any], None],
        bottom_margin: int = 12,
    ) -> Gtk.Switch:
        row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=12, margin_bottom=bottom_margin)
        txt = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, hexpand=True, valign=Gtk.Align.CENTER)
        t_lbl = Gtk.Label(label=title, xalign=0)
        s_lbl = Gtk.Label(label=subtitle, xalign=0)
        s_lbl.add_css_class("ap-dim")
        txt.append(t_lbl)
        txt.append(s_lbl)
        sw = Gtk.Switch(active=initial, valign=Gtk.Align.CENTER)
        sw.connect("notify::active", callback)
        row.append(txt)
        row.append(sw)
        parent.append(row)
        return sw

    def _on_dark_switch(self, sw: Gtk.Switch, _pspec: Any) -> None:
        if self._suppress_ui_events:
            return
        self.controller.settings.dark_mode = sw.get_active()
        save_settings(self.controller.settings)
        self._apply_theme_class()

    def _on_autostart_switch(self, sw: Gtk.Switch, _pspec: Any) -> None:
        if self._suppress_ui_events:
            return
        set_autostart(sw.get_active())

    def _on_daily_switch(self, sw: Gtk.Switch, _pspec: Any) -> None:
        if self._suppress_ui_events:
            return
        self.controller.settings.check_daily = sw.get_active()
        save_settings(self.controller.settings)

    def _on_check_updates(self, _btn: Gtk.Button) -> None:
        self.lbl_update_status.set_label("Checking GitHub for updates...")

        def worker() -> None:
            try:
                req = urllib.request.Request(
                    f"https://api.github.com/repos/{GITHUB_REPO}/releases/latest",
                    headers={"User-Agent": f"AntiPilot/{APP_VERSION}"},
                )
                with urllib.request.urlopen(req, timeout=10) as resp:
                    data = json.loads(resp.read().decode("utf-8"))
                tag = data.get("tag_name", "").lstrip("v")
                msg = f"Latest GitHub release: v{tag} (current v{APP_VERSION})"
                GLib.idle_add(self.lbl_update_status.set_label, msg)
                GLib.idle_add(self._show_toast, msg)
            except Exception as exc:
                GLib.idle_add(self.lbl_update_status.set_label, f"Update check failed: {exc}")
                GLib.idle_add(self._show_toast, f"Update check failed: {exc}")

        threading.Thread(target=worker, daemon=True).start()

    # ── REFRESHERS ───────────────────────────────────────────────────────────
    def _refresh_install_info(self) -> None:
        exe_str = "/usr/bin/antipilot" if Path("/usr/bin/antipilot").exists() else os.path.abspath(__file__)
        env = detect_antigravity_environment()
        self.lbl_install_path.set_label(f"Executable: {exe_str}")
        if env.plugin_installed and env.plugin_linked:
            self.lbl_mcp_link_path.set_label(f"Antigravity plugin installed & linked: {env.plugin_dir}")
        elif env.plugin_linked:
            self.lbl_mcp_link_path.set_label(f"MCP linked at {env.config_path} (click Install Plugin for full /pc-control skill)")
        else:
            self.lbl_mcp_link_path.set_label("Antigravity plugin: Not installed yet")

    def _refresh_guide(self) -> None:
        env = detect_antigravity_environment()
        self.lbl_agy_badge.remove_css_class("ap-badge-ok")
        self.lbl_agy_badge.remove_css_class("ap-badge-warn")
        if env.antigravity_installed:
            self.lbl_agy_badge.set_label("Installed")
            self.lbl_agy_badge.add_css_class("ap-badge-ok")
            self.lbl_agy_detail.set_label(f"Google Antigravity detected at: {env.antigravity_path}")
            self.btn_dl_agy.set_label("Open Antigravity Download Page")
        else:
            self.lbl_agy_badge.set_label("Not Installed")
            self.lbl_agy_badge.add_css_class("ap-badge-warn")
            self.lbl_agy_detail.set_label("Google Antigravity was not found on this machine yet. Download and install Antigravity, then click Check Again.")
            self.btn_dl_agy.set_label("Download Google Antigravity")

        self.lbl_plugin_badge.remove_css_class("ap-badge-ok")
        self.lbl_plugin_badge.remove_css_class("ap-badge-warn")
        if env.plugin_installed and env.plugin_linked:
            self.lbl_plugin_badge.set_label("Plugin Installed")
            self.lbl_plugin_badge.add_css_class("ap-badge-ok")
            self.lbl_plugin_detail.set_label(f"AntiPilot-Plugin and MCP antipilot-pc are installed in {env.plugin_dir} ({env.plugin_command}).")
        elif env.plugin_linked:
            self.lbl_plugin_badge.set_label("MCP Only")
            self.lbl_plugin_badge.add_css_class("ap-badge-warn")
            self.lbl_plugin_detail.set_label(f"MCP is linked in {env.config_path}, but the full /pc-control plugin isn't installed yet. Click Install Plugin to Antigravity.")
        else:
            self.lbl_plugin_badge.set_label("Not Installed")
            self.lbl_plugin_badge.add_css_class("ap-badge-warn")
            self.lbl_plugin_detail.set_label("Click Install Plugin to Antigravity for instant one-click setup (/pc-control skill, global rule, and antipilot-pc MCP).")

    def _refresh_system(self) -> None:
        mons = get_monitors_metadata()
        self.lbl_displays.set_label(
            "\n".join(f"[{m.index}] {m.name} • {m.width}x{m.height} @ ({m.x}, {m.y}) • {int(round(m.scale * 100))}% DPI" for m in mons)
        )
        wins = self.controller.backend.list_windows()[:25]
        if wins:
            self.lbl_windows.set_label("\n".join(f"{w['hwnd']}  |  {w['width']}x{w['height']}  |  {w['title']}" for w in wins))
        else:
            self.lbl_windows.set_label("(Native Wayland session active — XWayland windows will appear here if present)")

    def _refresh_ui(self) -> bool:
        st = self.controller.settings.state
        for cls in ("ap-hero-armed", "ap-hero-paused", "ap-hero-stopped"):
            self.hero_box.remove_css_class(cls)
        for cls in ("ap-dot-ok", "ap-dot-warn", "ap-dot-crit"):
            self.status_dot.remove_css_class(cls)
        for cls in ("ap-fg-ok", "ap-fg-warn", "ap-fg-crit"):
            self.lbl_hero_state.remove_css_class(cls)
            self.lbl_hero_sub.remove_css_class(cls)

        if st == "Armed":
            self.hero_box.add_css_class("ap-hero-armed")
            self.status_dot.add_css_class("ap-dot-ok")
            self.lbl_hero_state.add_css_class("ap-fg-ok")
            self.lbl_hero_sub.add_css_class("ap-fg-ok")
            self.lbl_hero_state.set_label("ARMED")
            self.lbl_hero_sub.set_label("AI mouse, keyboard & screen control is active")
            self.btn_pause.set_label("Pause AI Control")
        elif st == "Paused":
            self.hero_box.add_css_class("ap-hero-paused")
            self.status_dot.add_css_class("ap-dot-warn")
            self.lbl_hero_state.add_css_class("ap-fg-warn")
            self.lbl_hero_sub.add_css_class("ap-fg-warn")
            self.lbl_hero_state.set_label("PAUSED")
            self.lbl_hero_sub.set_label("AI actions temporarily paused by you")
            self.btn_pause.set_label("Resume AI Control")
        else:
            self.hero_box.add_css_class("ap-hero-stopped")
            self.status_dot.add_css_class("ap-dot-crit")
            self.lbl_hero_state.add_css_class("ap-fg-crit")
            self.lbl_hero_sub.add_css_class("ap-fg-crit")
            self.lbl_hero_state.set_label("STOPPED")
            self.lbl_hero_sub.set_label("Emergency stop active — input blocked until resumed")
            self.btn_pause.set_label("Resume AI Control")

        if self.controller.backend.portal is None:
            self.lbl_live_session.set_label("X11 Desktop")
            self.lbl_portal.set_label("xdotool / wmctrl ready")
            self.session_chip.add_css_class("ap-chip-success")
        elif self.controller.backend.portal.ready:
            self.lbl_live_session.set_label("Wayland Portal")
            self.lbl_portal.set_label("Authorized & streaming")
            self.btn_portal.set_label("Wayland Authorized")
            self.session_chip.add_css_class("ap-chip-success")
        else:
            self.lbl_live_session.set_label("Wayland Desktop")
            self.lbl_portal.set_label("Click Authorize Wayland Access")

        filtered = self.controller.logs
        if self._log_filter == "allowed":
            filtered = [e for e in filtered if e.allowed]
        elif self._log_filter == "blocked":
            filtered = [e for e in filtered if not e.allowed]
        lines = [f"[{e.timestamp}] {'OK  ' if e.allowed else 'DENY'} | {e.action:<14} | {e.detail}" for e in filtered[-120:]]
        self.log_buffer.set_text("\n".join(lines))
        return False

    def _tick_telemetry(self) -> bool:
        x, y = self.controller.backend.get_cursor_pos()
        self.lbl_cursor.set_label(f"{x}, {y}")
        self.lbl_ai_cursor.set_label(f"{self.controller.ai_cursor_x}, {self.controller.ai_cursor_y}")
        mons = get_monitors_metadata()
        primary = mons[0] if mons else None
        if primary:
            self.lbl_live_display.set_label(f"{primary.width} × {primary.height} @ {int(round(primary.scale * 100))}%")
        return True

    def _show_toast(self, msg: str) -> bool:
        self.toast_overlay.add_toast(Adw.Toast(title=msg))
        return False


class AntiPilotApp(Adw.Application):
    def __init__(self, start_tray: bool = False) -> None:
        super().__init__(application_id="dev.realm.AntiPilot", flags=Gio.ApplicationFlags.FLAGS_NONE)
        self.start_tray = start_tray
        self.backend = LinuxDesktopBackend()
        self.controller = AntiPilotController(self.backend)
        self.socket_server = SocketServer(self.controller.handle_ipc)
        self.win: AntiPilotWindow | None = None

    def do_startup(self) -> None:
        Adw.Application.do_startup(self)
        prov = Gtk.CssProvider()
        prov.load_from_string(APP_CSS)
        display = Gdk.Display.get_default()
        if display is not None:
            Gtk.StyleContext.add_provider_for_display(
                display,
                prov,
                Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION,
            )
        self.socket_server.start()
        self.controller.sync_overlay()
        if self.start_tray:
            self.hold()

    def do_activate(self) -> None:
        if self.win is None:
            self.win = AntiPilotWindow(self, self.controller)
        if not self.start_tray:
            self.win.present()
        else:
            self.start_tray = False

    def do_shutdown(self) -> None:
        self.controller.overlay.close()
        self.socket_server.stop()
        Adw.Application.do_shutdown(self)


def run_gui(start_tray: bool = False) -> int:
    app = AntiPilotApp(start_tray=start_tray)
    return app.run(None)
