from __future__ import annotations

import json
import os
import threading
import time
import urllib.request
from pathlib import Path
from typing import Any

import gi

gi.require_version("Adw", "1")
gi.require_version("Gdk", "4.0")
gi.require_version("Gio", "2.0")
gi.require_version("GLib", "2.0")
gi.require_version("Gtk", "4.0")
from gi.repository import Adw, Gdk, Gio, GLib, Gtk  # noqa: E402

from . import ANTIGRAVITY_DOWNLOAD_URL, APP_NAME, APP_VERSION, GITHUB_REPO, PLUGIN_REPO
from .backend import LinuxDesktopBackend, get_monitors_metadata, get_virtual_bounds
from .protocol import (
    ActionLogEntry,
    HostSettings,
    SocketServer,
    detect_antigravity_environment,
    link_antigravity_mcp,
    load_settings,
    now_hhmmss,
    save_settings,
)

APP_CSS = """
window.antipilot-window {
  font-family: "Inter", "Plus Jakarta Sans", "Cantarell", sans-serif;
}
.ap-dark-canvas {
  background-color: #0b0d12;
  color: #f8fafc;
}
.ap-card {
  background-color: #141720;
  border: 1px solid #242a38;
  border-radius: 14px;
  padding: 16px;
}
.ap-light .ap-card {
  background-color: #f8f9fa;
  border: 1px solid #e5e7eb;
}
.ap-subcard {
  background-color: #1a1e29;
  border: 1px solid #242a38;
  border-radius: 10px;
  padding: 12px;
}
.ap-light .ap-subcard {
  background-color: #f1f3f5;
  border: 1px solid #e5e7eb;
}
.ap-rainbow-bar {
  min-height: 3px;
  border-radius: 2px;
  background-image: linear-gradient(90deg, #2563eb, #7c3aed, #ef4444);
}
.ap-hero-armed {
  background-color: #0e221b;
  border: 1px solid #1d4233;
  border-radius: 14px;
  padding: 18px;
}
.ap-hero-paused {
  background-color: #261e0e;
  border: 1px solid #4a3a18;
  border-radius: 14px;
  padding: 18px;
}
.ap-hero-stopped {
  background-color: #291216;
  border: 1px solid #522029;
  border-radius: 14px;
  padding: 18px;
}
.ap-light .ap-hero-armed { background-color: #ecfdf5; border-color: #a7f3d0; }
.ap-light .ap-hero-paused { background-color: #fffbeb; border-color: #fde68a; }
.ap-light .ap-hero-stopped { background-color: #fef2f2; border-color: #fecaca; }
.ap-pill-btn {
  border-radius: 999px;
  padding: 8px 18px;
  font-weight: 600;
}
.ap-badge-ok {
  background-color: #0e221b;
  color: #a7f3d0;
  border-radius: 999px;
  padding: 3px 10px;
  font-size: 11px;
  font-weight: 700;
}
.ap-badge-warn {
  background-color: #261e0e;
  color: #fde68a;
  border-radius: 999px;
  padding: 3px 10px;
  font-size: 11px;
  font-weight: 700;
}
.ap-light .ap-badge-ok { background-color: #ecfdf5; color: #065f46; }
.ap-light .ap-badge-warn { background-color: #fffbeb; color: #92400e; }
.ap-mono {
  font-family: "JetBrains Mono", monospace;
  font-size: 12px;
}
"""


class AntiPilotController:
    def __init__(self, backend: LinuxDesktopBackend) -> None:
        self.backend = backend
        self.settings: HostSettings = load_settings()
        self.logs: list[ActionLogEntry] = []
        self._lock = threading.Lock()
        self.on_changed: list[Any] = []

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
                        "window_control": snap.allow_window_control,
                    },
                    "ai_cursor": {"x": self.backend.ai_x, "y": self.backend.ai_y},
                    "cursor": {"x": cx, "y": cy},
                    "monitors": mons,
                },
            }

        if action == "wait":
            ms = max(1, min(30000, int(params.get("ms", 250))))
            time.sleep(ms / 1000.0)
            self.add_log("wait", f"{ms}ms", True)
            return {"ok": True, "data": {"waited_ms": ms}}

        if snap.state != "Armed":
            self.add_log(action, f"Blocked while {snap.state}", False)
            return {"ok": False, "error": f"AntiPilot is currently {snap.state}. Resume in AntiPilot UI first."}

        try:
            if action == "screenshot":
                if not snap.allow_screenshots:
                    self.add_log(action, "Screen Capture disabled", False)
                    return {"ok": False, "error": "Screen Capture is disabled in AntiPilot."}
                b64 = self.backend.screenshot_base64()
                self.add_log("screenshot", "Captured display frame", True)
                vx, vy, vw, vh = get_virtual_bounds()
                return {
                    "ok": True,
                    "imageBase64": b64,
                    "data": {"width": vw, "height": vh, "cursor": {"x": self.backend.ai_x, "y": self.backend.ai_y}},
                }

            if action in ("mouse_move", "mouse_click", "mouse_down", "mouse_up", "mouse_drag", "mouse_scroll"):
                if not snap.allow_mouse:
                    self.add_log(action, "Mouse Control disabled", False)
                    return {"ok": False, "error": "Mouse Control is disabled in AntiPilot."}

                if action == "mouse_move":
                    x, y = self.backend.move_mouse(int(params["x"]), int(params["y"]))
                    self.add_log(action, f"({x}, {y})", True)
                    return {"ok": True, "data": {"x": x, "y": y}}
                if action == "mouse_click":
                    btn = str(params.get("button", "left"))
                    clicks = int(params.get("clicks", 1))
                    x, y = self.backend.mouse_click(params.get("x"), params.get("y"), btn, clicks)
                    self.add_log(action, f"{btn} x{clicks} at ({x}, {y})", True)
                    return {"ok": True, "data": {"x": x, "y": y, "button": btn}}
                if action == "mouse_down":
                    x, y = self.backend.mouse_button(params.get("x"), params.get("y"), str(params.get("button", "left")), True)
                    self.add_log(action, f"down at ({x}, {y})", True)
                    return {"ok": True, "data": {"x": x, "y": y}}
                if action == "mouse_up":
                    x, y = self.backend.mouse_button(params.get("x"), params.get("y"), str(params.get("button", "left")), False)
                    self.add_log(action, f"up at ({x}, {y})", True)
                    return {"ok": True, "data": {"x": x, "y": y}}
                if action == "mouse_drag":
                    x, y = self.backend.mouse_drag(
                        int(params["start_x"]),
                        int(params["start_y"]),
                        int(params["end_x"]),
                        int(params["end_y"]),
                        str(params.get("button", "left")),
                        int(params.get("duration_ms", 250)),
                    )
                    self.add_log(action, f"to ({x}, {y})", True)
                    return {"ok": True, "data": {"x": x, "y": y}}
                if action == "mouse_scroll":
                    self.backend.mouse_scroll(int(params.get("delta_x", 0)), int(params.get("delta_y", 0)), params.get("x"), params.get("y"))
                    self.add_log(action, f"dx={params.get('delta_x', 0)} dy={params.get('delta_y', 0)}", True)
                    return {"ok": True, "data": {"scrolled": True}}

            if action in ("type_text", "key_press", "hotkey"):
                if not snap.allow_keyboard:
                    self.add_log(action, "Keyboard Input disabled", False)
                    return {"ok": False, "error": "Keyboard Input is disabled in AntiPilot."}
                if action == "type_text":
                    txt = str(params.get("text", ""))
                    self.backend.type_text(txt, int(params.get("interval_ms", 0)))
                    self.add_log(action, f"{len(txt)} chars", True)
                    return {"ok": True, "data": {"typed_chars": len(txt)}}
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
        super().__init__(application=app, title=f"{APP_NAME} — Debian Linux")
        self.set_default_size(900, 640)
        self.controller = controller
        self.add_css_class("antipilot-window")
        self._apply_theme_class()

        self.toast_overlay = Adw.ToastOverlay()
        self.set_content(self.toast_overlay)

        outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        self.toast_overlay.set_child(outer)

        # Header Bar
        header = Adw.HeaderBar()
        title_box = Gtk.Box(spacing=8)
        lbl_title = Gtk.Label(label=f"{APP_NAME}")
        lbl_title.add_css_class("heading")
        lbl_sub = Gtk.Label(label=f"Debian Linux • v{APP_VERSION}")
        lbl_sub.add_css_class("dim-label")
        title_box.append(lbl_title)
        title_box.append(lbl_sub)
        header.set_title_widget(title_box)

        btn_theme = Gtk.Button(label="Theme")
        btn_theme.connect("clicked", self._toggle_theme)
        header.pack_end(btn_theme)
        outer.append(header)

        split = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, vexpand=True)
        outer.append(split)

        # Sidebar
        sidebar_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, width_request=210, margin_top=12, margin_bottom=12, margin_start=10, margin_end=10, spacing=6)
        self.stack = Gtk.Stack(transition_type=Gtk.StackTransitionType.CROSSFADE, hexpand=True, vexpand=True)

        self.nav_buttons: dict[str, Gtk.ToggleButton] = {}
        pages = [
            ("control", "Control"),
            ("guide", "Quick Start"),
            ("activity", "Activity Log"),
            ("system", "System & Displays"),
            ("settings", "Settings"),
        ]
        for key, label in pages:
            btn = Gtk.ToggleButton(label=label)
            btn.set_halign(Gtk.Align.FILL)
            btn.connect("toggled", self._on_nav_toggled, key)
            sidebar_box.append(btn)
            self.nav_buttons[key] = btn

        spacer = Gtk.Box(vexpand=True)
        sidebar_box.append(spacer)
        credit = Gtk.Label(label=f"AntiPilot v{APP_VERSION} • by Realm", xalign=0)
        credit.add_css_class("dim-label")
        sidebar_box.append(credit)

        split.append(sidebar_box)
        split.append(Gtk.Separator(orientation=Gtk.Orientation.VERTICAL))
        split.append(self.stack)

        self.stack.add_named(self._build_control_page(), "control")
        self.stack.add_named(self._build_guide_page(), "guide")
        self.stack.add_named(self._build_activity_page(), "activity")
        self.stack.add_named(self._build_system_page(), "system")
        self.stack.add_named(self._build_settings_page(), "settings")

        self.controller.on_changed.append(self._refresh_ui)
        self._refresh_guide()
        self._refresh_ui()

        env = detect_antigravity_environment()
        start_tab = "guide" if (not self.controller.settings.onboarding_seen or not env.antigravity_installed or not env.plugin_linked) else "control"
        if not self.controller.settings.onboarding_seen:
            self.controller.settings.onboarding_seen = True
            save_settings(self.controller.settings)
        self.nav_buttons[start_tab].set_active(True)

        GLib.timeout_add(500, self._tick_telemetry)

    def _apply_theme_class(self) -> None:
        style_mgr = Adw.StyleManager.get_default()
        if self.controller.settings.dark_mode:
            style_mgr.set_color_scheme(Adw.ColorScheme.FORCE_DARK)
            self.remove_css_class("ap-light")
        else:
            style_mgr.set_color_scheme(Adw.ColorScheme.FORCE_LIGHT)
            self.add_css_class("ap-light")

    def _toggle_theme(self, _btn: Gtk.Button) -> None:
        self.controller.settings.dark_mode = not self.controller.settings.dark_mode
        save_settings(self.controller.settings)
        self._apply_theme_class()

    def _on_nav_toggled(self, btn: Gtk.ToggleButton, key: str) -> None:
        if not btn.get_active():
            return
        for k, other in self.nav_buttons.items():
            if k != key and other.get_active():
                other.set_active(False)
        self.stack.set_visible_child_name(key)
        if key == "guide":
            self._refresh_guide()
        elif key == "system":
            self._refresh_system()

    def _build_control_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=14, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        hdr = Gtk.Label(label="Desktop Control (Debian / Ubuntu Linux)", xalign=0)
        hdr.add_css_class("title-2")
        box.append(hdr)

        self.hero_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10)
        self.hero_box.add_css_class("ap-hero-armed")
        rainbow = Gtk.Box()
        rainbow.add_css_class("ap-rainbow-bar")
        self.hero_box.append(rainbow)

        self.lbl_hero_state = Gtk.Label(label="ARMED", xalign=0)
        self.lbl_hero_state.add_css_class("title-3")
        self.lbl_hero_sub = Gtk.Label(label="Desktop mouse, keyboard & screen capture active", xalign=0)
        self.hero_box.append(self.lbl_hero_state)
        self.hero_box.append(self.lbl_hero_sub)

        btn_row = Gtk.Box(spacing=10)
        self.btn_pause = Gtk.Button(label="Pause AI Control")
        self.btn_pause.add_css_class("suggested-action")
        self.btn_pause.add_css_class("ap-pill-btn")
        self.btn_pause.connect("clicked", self._on_pause_clicked)

        btn_stop = Gtk.Button(label="Emergency Stop")
        btn_stop.add_css_class("destructive-action")
        btn_stop.add_css_class("ap-pill-btn")
        btn_stop.connect("clicked", lambda _: self.controller.set_state("EmergencyStopped", "Stop button"))

        btn_portal = Gtk.Button(label="Authorize Wayland Access")
        btn_portal.add_css_class("ap-pill-btn")
        btn_portal.connect("clicked", self._on_authorize_wayland)
        if self.controller.backend.session_type != "wayland":
            btn_portal.set_visible(False)

        btn_row.append(self.btn_pause)
        btn_row.append(btn_stop)
        btn_row.append(btn_portal)
        self.hero_box.append(btn_row)
        box.append(self.hero_box)

        # Permissions & Telemetry
        cols = Gtk.Box(spacing=12, homogeneous=False)
        box.append(cols)

        perm_card = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, hexpand=True)
        perm_card.add_css_class("ap-card")
        perm_title = Gtk.Label(label="Permissions", xalign=0)
        perm_title.add_css_class("heading")
        perm_card.append(perm_title)

        self.sw_mouse = self._make_switch_row(perm_card, "Mouse Control", self.controller.settings.allow_mouse, "allow_mouse")
        self.sw_kbd = self._make_switch_row(perm_card, "Keyboard Input", self.controller.settings.allow_keyboard, "allow_keyboard")
        self.sw_screen = self._make_switch_row(perm_card, "Screen Capture", self.controller.settings.allow_screenshots, "allow_screenshots")
        self.sw_win = self._make_switch_row(perm_card, "Window Control", self.controller.settings.allow_window_control, "allow_window_control")
        cols.append(perm_card)

        tele_card = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, width_request=260)
        tele_card.add_css_class("ap-card")
        tele_title = Gtk.Label(label="Live Telemetry", xalign=0)
        tele_title.add_css_class("heading")
        tele_card.append(tele_title)

        self.lbl_session = Gtk.Label(label=f"Session: {self.controller.backend.session_type.upper()}", xalign=0)
        self.lbl_session.add_css_class("ap-subcard")
        self.lbl_cursor = Gtk.Label(label="Cursor: 0, 0", xalign=0)
        self.lbl_cursor.add_css_class("ap-subcard")
        self.lbl_portal = Gtk.Label(label="Portal: Waiting", xalign=0)
        self.lbl_portal.add_css_class("ap-subcard")
        tele_card.append(self.lbl_session)
        tele_card.append(self.lbl_cursor)
        tele_card.append(self.lbl_portal)
        cols.append(tele_card)

        return scroll

    def _make_switch_row(self, parent: Gtk.Box, label_text: str, initial: bool, attr: str) -> Gtk.Switch:
        row = Gtk.Box(spacing=10)
        lbl = Gtk.Label(label=label_text, xalign=0, hexpand=True)
        sw = Gtk.Switch(active=initial, valign=Gtk.Align.CENTER)
        sw.connect("notify::active", self._on_perm_switch, attr)
        row.append(lbl)
        row.append(sw)
        parent.append(row)
        return sw

    def _on_perm_switch(self, sw: Gtk.Switch, _pspec: Any, attr: str) -> None:
        setattr(self.controller.settings, attr, sw.get_active())
        save_settings(self.controller.settings)

    def _on_pause_clicked(self, _btn: Gtk.Button) -> None:
        next_state = "Paused" if self.controller.settings.state == "Armed" else "Armed"
        self.controller.set_state(next_state, "Toggle button")

    def _on_authorize_wayland(self, _btn: Gtk.Button) -> None:
        def worker():
            ok, msg = self.controller.backend.authorize_wayland()
            GLib.idle_add(self._show_toast, msg)
            GLib.idle_add(self._refresh_ui)

        threading.Thread(target=worker, daemon=True).start()

    def _build_guide_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        hdr = Gtk.Label(label="Quick Start & Antigravity Guide", xalign=0)
        hdr.add_css_class("title-2")
        box.append(hdr)

        # Card 1: Antigravity detection
        c1 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        c1.add_css_class("ap-card")
        row1 = Gtk.Box(spacing=8)
        t1 = Gtk.Label(label="1. Google Antigravity Installation", xalign=0, hexpand=True)
        t1.add_css_class("heading")
        self.lbl_agy_badge = Gtk.Label(label="Checking...")
        self.lbl_agy_badge.add_css_class("ap-badge-warn")
        row1.append(t1)
        row1.append(self.lbl_agy_badge)
        c1.append(row1)

        self.lbl_agy_detail = Gtk.Label(label="", xalign=0, wrap=True)
        c1.append(self.lbl_agy_detail)

        act1 = Gtk.Box(spacing=8)
        btn_dl = Gtk.Button(label="Download Google Antigravity (Linux)")
        btn_dl.add_css_class("suggested-action")
        btn_dl.add_css_class("ap-pill-btn")
        btn_dl.connect("clicked", lambda _: Gio.AppInfo.launch_default_for_uri(ANTIGRAVITY_DOWNLOAD_URL, None))
        btn_chk = Gtk.Button(label="Check Again")
        btn_chk.add_css_class("ap-pill-btn")
        btn_chk.connect("clicked", lambda _: self._refresh_guide())
        act1.append(btn_dl)
        act1.append(btn_chk)
        c1.append(act1)
        box.append(c1)

        # Card 2: Plugin & MCP Linking
        c2 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        c2.add_css_class("ap-card")
        row2 = Gtk.Box(spacing=8)
        t2 = Gtk.Label(label="2. Connect AntiPilot MCP / Plugin", xalign=0, hexpand=True)
        t2.add_css_class("heading")
        self.lbl_plugin_badge = Gtk.Label(label="Checking...")
        self.lbl_plugin_badge.add_css_class("ap-badge-warn")
        row2.append(t2)
        row2.append(self.lbl_plugin_badge)
        c2.append(row2)

        self.lbl_plugin_detail = Gtk.Label(label="", xalign=0, wrap=True)
        c2.append(self.lbl_plugin_detail)

        act2 = Gtk.Box(spacing=8)
        btn_link = Gtk.Button(label="Link MCP to Antigravity")
        btn_link.add_css_class("suggested-action")
        btn_link.add_css_class("ap-pill-btn")
        btn_link.connect("clicked", self._on_link_mcp)
        btn_plugin = Gtk.Button(label="Open Plugin Repo")
        btn_plugin.add_css_class("ap-pill-btn")
        btn_plugin.connect("clicked", lambda _: Gio.AppInfo.launch_default_for_uri(PLUGIN_REPO, None))
        act2.append(btn_link)
        act2.append(btn_plugin)
        c2.append(act2)
        box.append(c2)

        # Card 3: How to use
        c3 = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        c3.add_css_class("ap-card")
        t3 = Gtk.Label(label="3. How to Use AntiPilot on Debian / Ubuntu / Zorin OS", xalign=0)
        t3.add_css_class("heading")
        c3.append(t3)
        for tip in [
            "• Keep AntiPilot open (or running headless) in the ARMED state.",
            "• On Wayland (Zorin OS / Ubuntu / Debian GNOME), click 'Authorize Wayland Access' once on the Control page.",
            "• Open Google Antigravity and type /pc-control followed by any desktop task.",
            "• Click Emergency Stop anytime to pause or halt AI input immediately.",
        ]:
            c3.append(Gtk.Label(label=tip, xalign=0, wrap=True))
        btn_go = Gtk.Button(label="Go to Control Dashboard", halign=Gtk.Align.START, margin_top=6)
        btn_go.add_css_class("suggested-action")
        btn_go.add_css_class("ap-pill-btn")
        btn_go.connect("clicked", lambda _: self.nav_buttons["control"].set_active(True))
        c3.append(btn_go)
        box.append(c3)

        return scroll

    def _on_link_mcp(self, _btn: Gtk.Button) -> None:
        ok, target = link_antigravity_mcp(allow_global_fallback=True)
        self._refresh_guide()
        self._show_toast(f"Linked antipilot-pc in {target}" if ok else f"Link failed: {target}")

    def _build_activity_page(self) -> Gtk.Widget:
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        top = Gtk.Box(spacing=10)
        hdr = Gtk.Label(label="Activity Log", xalign=0, hexpand=True)
        hdr.add_css_class("title-2")
        btn_clr = Gtk.Button(label="Clear")
        btn_clr.add_css_class("ap-pill-btn")
        btn_clr.connect("clicked", self._on_clear_log)
        top.append(hdr)
        top.append(btn_clr)
        box.append(top)

        self.log_buffer = Gtk.TextBuffer()
        tv = Gtk.TextView(buffer=self.log_buffer, editable=False, monospace=True)
        sc = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        sc.set_child(tv)
        sc.add_css_class("ap-card")
        box.append(sc)
        return box

    def _on_clear_log(self, _btn: Gtk.Button) -> None:
        self.controller.logs.clear()
        self._refresh_ui()

    def _build_system_page(self) -> Gtk.Widget:
        scroll = Gtk.ScrolledWindow(vexpand=True, hexpand=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        scroll.set_child(box)

        hdr = Gtk.Label(label="System & Displays", xalign=0)
        hdr.add_css_class("title-2")
        box.append(hdr)

        self.lbl_displays = Gtk.Label(label="", xalign=0, wrap=True)
        self.lbl_displays.add_css_class("ap-card")
        self.lbl_displays.add_css_class("ap-mono")
        box.append(self.lbl_displays)

        self.lbl_windows = Gtk.Label(label="", xalign=0, wrap=True)
        self.lbl_windows.add_css_class("ap-card")
        self.lbl_windows.add_css_class("ap-mono")
        box.append(self.lbl_windows)
        self._refresh_system()
        return scroll

    def _build_settings_page(self) -> Gtk.Widget:
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12, margin_top=20, margin_bottom=20, margin_start=24, margin_end=24)
        hdr = Gtk.Label(label="Settings", xalign=0)
        hdr.add_css_class("title-2")
        box.append(hdr)

        card = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10)
        card.add_css_class("ap-card")
        card.append(Gtk.Label(label=f"AntiPilot v{APP_VERSION} • Debian / Ubuntu Linux", xalign=0))
        btn_rel = Gtk.Button(label="Check GitHub Releases", halign=Gtk.Align.START)
        btn_rel.add_css_class("ap-pill-btn")
        btn_rel.connect("clicked", self._on_check_updates)
        card.append(btn_rel)
        box.append(card)
        return box

    def _on_check_updates(self, _btn: Gtk.Button) -> None:
        def worker():
            try:
                req = urllib.request.Request(
                    f"https://api.github.com/repos/{GITHUB_REPO}/releases/latest",
                    headers={"User-Agent": f"AntiPilot/{APP_VERSION}"},
                )
                with urllib.request.urlopen(req, timeout=10) as resp:
                    data = json.loads(resp.read().decode("utf-8"))
                tag = data.get("tag_name", "")
                GLib.idle_add(self._show_toast, f"Latest GitHub release: {tag} (current v{APP_VERSION})")
            except Exception as exc:
                GLib.idle_add(self._show_toast, f"Update check failed: {exc}")

        threading.Thread(target=worker, daemon=True).start()

    def _refresh_guide(self) -> None:
        env = detect_antigravity_environment()
        self.lbl_agy_badge.remove_css_class("ap-badge-ok")
        self.lbl_agy_badge.remove_css_class("ap-badge-warn")
        if env.antigravity_installed:
            self.lbl_agy_badge.set_label("Installed")
            self.lbl_agy_badge.add_css_class("ap-badge-ok")
            self.lbl_agy_detail.set_label(f"Google Antigravity detected at: {env.antigravity_path}")
        else:
            self.lbl_agy_badge.set_label("Not Installed")
            self.lbl_agy_badge.add_css_class("ap-badge-warn")
            self.lbl_agy_detail.set_label("Google Antigravity was not detected on this Debian system yet.")

        self.lbl_plugin_badge.remove_css_class("ap-badge-ok")
        self.lbl_plugin_badge.remove_css_class("ap-badge-warn")
        if env.plugin_linked:
            self.lbl_plugin_badge.set_label("Linked")
            self.lbl_plugin_badge.add_css_class("ap-badge-ok")
            self.lbl_plugin_detail.set_label(f"MCP antipilot-pc configured in {env.config_path} ({env.plugin_command})")
        else:
            self.lbl_plugin_badge.set_label("Not Linked")
            self.lbl_plugin_badge.add_css_class("ap-badge-warn")
            self.lbl_plugin_detail.set_label("Click 'Link MCP to Antigravity' or install AntiPilot-Plugin.")

    def _refresh_system(self) -> None:
        mons = get_monitors_metadata()
        self.lbl_displays.set_label(
            "Displays:\n" + "\n".join(f"[{m.index}] {m.name}: {m.width}x{m.height} @ ({m.x},{m.y}) scale={m.scale}x" for m in mons)
        )
        wins = self.controller.backend.list_windows()[:25]
        if wins:
            self.lbl_windows.set_label("Windows:\n" + "\n".join(f"{w['hwnd']} | {w['width']}x{w['height']} | {w['title']}" for w in wins))
        else:
            self.lbl_windows.set_label("Windows: (No XWayland windows listed; native Wayland isolates per-window metadata)")

    def _refresh_ui(self) -> bool:
        st = self.controller.settings.state
        for cls in ("ap-hero-armed", "ap-hero-paused", "ap-hero-stopped"):
            self.hero_box.remove_css_class(cls)
        if st == "Armed":
            self.hero_box.add_css_class("ap-hero-armed")
            self.lbl_hero_state.set_label("ARMED")
            self.lbl_hero_sub.set_label("AI mouse, keyboard & screen control active")
            self.btn_pause.set_label("Pause AI Control")
        elif st == "Paused":
            self.hero_box.add_css_class("ap-hero-paused")
            self.lbl_hero_state.set_label("PAUSED")
            self.lbl_hero_sub.set_label("AI control paused — click Resume to re-enable")
            self.btn_pause.set_label("Resume AI Control")
        else:
            self.hero_box.add_css_class("ap-hero-stopped")
            self.lbl_hero_state.set_label("STOPPED")
            self.lbl_hero_sub.set_label("Emergency stop active — input blocked until resumed")
            self.btn_pause.set_label("Resume AI Control")

        if self.controller.backend.portal is None:
            self.lbl_portal.set_label("Backend: X11 Ready")
        elif self.controller.backend.portal.ready:
            self.lbl_portal.set_label("Portal: Wayland Authorized")
        else:
            self.lbl_portal.set_label("Portal: Needs Authorization")

        lines = [f"[{e.timestamp}] {'OK  ' if e.allowed else 'DENY'} | {e.action:<14} | {e.detail}" for e in self.controller.logs[-100:]]
        self.log_buffer.set_text("\n".join(lines))
        return False

    def _tick_telemetry(self) -> bool:
        x, y = self.controller.backend.get_cursor_pos()
        self.lbl_cursor.set_label(f"Cursor: {x}, {y}")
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
        Gtk.StyleContext.add_provider_for_display(
            Gdk.Display.get_default(),
            prov,
            Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION,
        )
        self.socket_server.start()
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
        self.socket_server.stop()
        Adw.Application.do_shutdown(self)


def run_gui(start_tray: bool = False) -> int:
    app = AntiPilotApp(start_tray=start_tray)
    return app.run(None)
