from __future__ import annotations

import base64
import os
import re
import shutil
import subprocess
import tempfile
import threading
import time
import uuid
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import gi

gi.require_version("Gdk", "4.0")
gi.require_version("GdkPixbuf", "2.0")
gi.require_version("Gio", "2.0")
gi.require_version("GLib", "2.0")
gi.require_version("Gst", "1.0")
from gi.repository import Gdk, GdkPixbuf, Gio, GLib, Gst  # noqa: E402

Gst.init(None)

from .protocol import get_config_dir

KEYSYM_MAP: dict[str, int] = {
    "ctrl": 0xFFE3,
    "control": 0xFFE3,
    "lctrl": 0xFFE3,
    "rctrl": 0xFFE4,
    "shift": 0xFFE1,
    "lshift": 0xFFE1,
    "rshift": 0xFFE2,
    "alt": 0xFFE9,
    "lalt": 0xFFE9,
    "ralt": 0xFFEA,
    "win": 0xFFEB,
    "super": 0xFFEB,
    "meta": 0xFFEB,
    "enter": 0xFF0D,
    "return": 0xFF0D,
    "tab": 0xFF09,
    "esc": 0xFF1B,
    "escape": 0xFF1B,
    "space": 0x0020,
    "spacebar": 0x0020,
    "backspace": 0xFF08,
    "bs": 0xFF08,
    "delete": 0xFFFF,
    "del": 0xFFFF,
    "insert": 0xFF63,
    "ins": 0xFF63,
    "home": 0xFF50,
    "end": 0xFF57,
    "pageup": 0xFF55,
    "pgup": 0xFF55,
    "pagedown": 0xFF56,
    "pgdn": 0xFF56,
    "left": 0xFF51,
    "up": 0xFF52,
    "right": 0xFF53,
    "down": 0xFF54,
}
for i in range(1, 13):
    KEYSYM_MAP[f"f{i}"] = 0xFFBD + i

XDOTOOL_KEY_MAP: dict[str, str] = {
    "ctrl": "ctrl",
    "control": "ctrl",
    "lctrl": "Control_L",
    "rctrl": "Control_R",
    "shift": "shift",
    "alt": "alt",
    "win": "super",
    "super": "super",
    "meta": "super",
    "enter": "Return",
    "return": "Return",
    "tab": "Tab",
    "esc": "Escape",
    "escape": "Escape",
    "space": "space",
    "spacebar": "space",
    "backspace": "BackSpace",
    "bs": "BackSpace",
    "delete": "Delete",
    "del": "Delete",
    "insert": "Insert",
    "home": "Home",
    "end": "End",
    "pageup": "Prior",
    "pgup": "Prior",
    "pagedown": "Next",
    "pgdn": "Next",
    "left": "Left",
    "up": "Up",
    "right": "Right",
    "down": "Down",
}
for i in range(1, 13):
    XDOTOOL_KEY_MAP[f"f{i}"] = f"F{i}"

BTN_CODES = {"left": 272, "right": 273, "middle": 274}
X11_BTN_NUM = {"left": "1", "middle": "2", "right": "3"}


@dataclass
class MonitorMeta:
    index: int
    x: int
    y: int
    width: int
    height: int
    scale: float
    name: str


def get_session_type() -> str:
    return (os.environ.get("XDG_SESSION_TYPE") or "").strip().lower() or ("wayland" if os.environ.get("WAYLAND_DISPLAY") else "x11")


def get_monitors_metadata() -> list[MonitorMeta]:
    monitors: list[MonitorMeta] = []
    display = Gdk.Display.get_default()
    if display is not None:
        mon_list = display.get_monitors()
        for idx in range(mon_list.get_n_items()):
            mon = mon_list.get_item(idx)
            if mon is None:
                continue
            geo = mon.get_geometry()
            scale = float(mon.get_scale_factor() or 1)
            monitors.append(
                MonitorMeta(
                    index=idx,
                    x=geo.x,
                    y=geo.y,
                    width=int(geo.width * scale),
                    height=int(geo.height * scale),
                    scale=scale,
                    name=mon.get_connector() or f"Display-{idx}",
                )
            )
    if not monitors:
        monitors.append(MonitorMeta(0, 0, 0, 1920, 1080, 1.0, "Primary"))
    return monitors


def get_virtual_bounds() -> tuple[int, int, int, int]:
    mons = get_monitors_metadata()
    min_x = min(m.x for m in mons)
    min_y = min(m.y for m in mons)
    max_x = max(m.x + m.width for m in mons)
    max_y = max(m.y + m.height for m in mons)
    return min_x, min_y, max(1, max_x - min_x), max(1, max_y - min_y)


class WaylandPortalSession:
    """Manages an xdg-desktop-portal RemoteDesktop + ScreenCast session on Wayland (GNOME/Zorin/Ubuntu/Debian)."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        try:
            self._bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
        except Exception as ex:
            self._bus = None
            self.last_error: str | None = f"Session D-Bus unavailable: {ex}"
        else:
            self.last_error = None
        self._session_handle: str | None = None
        self._stream_id: int | None = None
        self._pw_fd: int | None = None
        self._token_file = get_config_dir() / "portal_token"
        self.ready = False

    def ensure_ready(self) -> bool:
        with self._lock:
            if self.ready and self._session_handle and self._stream_id is not None:
                return True
            return self._start_locked()

    def _portal_request(self, iface: str, method: str, args: GLib.Variant, token: str) -> tuple[int, dict[str, Any]]:
        sender = self._bus.get_unique_name().lstrip(":").replace(".", "_")
        expected_path = f"/org/freedesktop/portal/desktop/request/{sender}/{token}"
        loop = GLib.MainLoop()
        result: dict[str, Any] = {"code": -1, "results": {}}

        def on_signal(_conn, _sender, _path, _iface, _sig, params):
            code, res_dict = params.unpack()
            result["code"] = int(code)
            result["results"] = res_dict or {}
            loop.quit()

        sub_id = self._bus.signal_subscribe(
            "org.freedesktop.portal.Desktop",
            "org.freedesktop.portal.Request",
            "Response",
            expected_path,
            None,
            Gio.DBusSignalFlags.NONE,
            on_signal,
        )
        timeout_id = GLib.timeout_add_seconds(60, lambda: loop.quit() or False)
        try:
            self._bus.call_sync(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                iface,
                method,
                args,
                None,
                Gio.DBusCallFlags.NONE,
                15000,
                None,
            )
            loop.run()
        finally:
            GLib.source_remove(timeout_id)
            self._bus.signal_unsubscribe(sub_id)
        return result["code"], result["results"]

    def _start_locked(self) -> bool:
        try:
            if self._bus is None:
                self._bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
            self._close_locked()
            t1 = f"ap_{uuid.uuid4().hex[:12]}"
            sess_tok = f"aps_{uuid.uuid4().hex[:12]}"
            code, res = self._portal_request(
                "org.freedesktop.portal.RemoteDesktop",
                "CreateSession",
                GLib.Variant("(a{sv})", ({"handle_token": GLib.Variant("s", t1), "session_handle_token": GLib.Variant("s", sess_tok)},)),
                t1,
            )
            if code != 0 or "session_handle" not in res:
                self.last_error = f"Portal CreateSession failed (code={code})"
                return False

            session_handle = str(res["session_handle"])

            opts: dict[str, GLib.Variant] = {
                "handle_token": GLib.Variant("s", (t2 := f"ap_{uuid.uuid4().hex[:12]}")),
                "types": GLib.Variant("u", 3),  # KEYBOARD | POINTER
                "persist_mode": GLib.Variant("u", 2),
            }
            if self._token_file.exists():
                tok = self._token_file.read_text(encoding="utf-8").strip()
                if tok:
                    opts["restore_token"] = GLib.Variant("s", tok)

            code, _ = self._portal_request(
                "org.freedesktop.portal.RemoteDesktop",
                "SelectDevices",
                GLib.Variant("(oa{sv})", (session_handle, opts)),
                t2,
            )
            if code != 0:
                self.last_error = f"Portal SelectDevices failed (code={code})"
                return False

            t3 = f"ap_{uuid.uuid4().hex[:12]}"
            sc_opts = {
                "handle_token": GLib.Variant("s", t3),
                "types": GLib.Variant("u", 1),  # MONITOR
                "multiple": GLib.Variant("b", False),
            }
            code, _ = self._portal_request(
                "org.freedesktop.portal.ScreenCast",
                "SelectSources",
                GLib.Variant("(oa{sv})", (session_handle, sc_opts)),
                t3,
            )
            if code != 0:
                self.last_error = f"Portal SelectSources failed (code={code})"
                return False

            t4 = f"ap_{uuid.uuid4().hex[:12]}"
            code, res = self._portal_request(
                "org.freedesktop.portal.RemoteDesktop",
                "Start",
                GLib.Variant("(osa{sv})", (session_handle, "", {"handle_token": GLib.Variant("s", t4)})),
                t4,
            )
            if code != 0:
                self.last_error = "Wayland Remote Desktop permission was denied or cancelled."
                return False

            if "restore_token" in res and res["restore_token"]:
                self._token_file.write_text(str(res["restore_token"]), encoding="utf-8")

            streams = res.get("streams") or []
            if not streams:
                self.last_error = "No monitor stream returned by Wayland ScreenCast portal."
                return False

            node_id = int(streams[0][0])

            out_var, fd_list = self._bus.call_with_unix_fd_list_sync(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.ScreenCast",
                "OpenPipeWireRemote",
                GLib.Variant("(oa{sv})", (session_handle, {})),
                None,
                Gio.DBusCallFlags.NONE,
                10000,
                None,
                None,
            )
            fd_index = out_var.unpack()[0]
            pw_fd = fd_list.get(fd_index)

            self._session_handle = session_handle
            self._stream_id = node_id
            self._pw_fd = pw_fd
            self.ready = True
            self.last_error = None
            return True
        except Exception as exc:
            self.last_error = str(exc)
            self._close_locked()
            return False

    def _close_locked(self) -> None:
        self.ready = False
        if self._pw_fd is not None:
            try:
                os.close(self._pw_fd)
            except OSError:
                pass
            self._pw_fd = None
        if self._session_handle:
            try:
                self._bus.call_sync(
                    "org.freedesktop.portal.Desktop",
                    self._session_handle,
                    "org.freedesktop.portal.Session",
                    "Close",
                    None,
                    None,
                    Gio.DBusCallFlags.NONE,
                    2000,
                    None,
                )
            except Exception:
                pass
            self._session_handle = None
        self._stream_id = None

    def capture_png_bytes(self) -> bytes:
        if not self.ensure_ready():
            raise RuntimeError(self.last_error or "Wayland portal not authorized.")
        assert self._pw_fd is not None and self._stream_id is not None

        with tempfile.NamedTemporaryFile(suffix=".png", delete=False) as tf:
            tmp_path = tf.name
        try:
            pipeline_str = (
                f"pipewiresrc fd={self._pw_fd} path={self._stream_id} num-buffers=1 do-timestamp=true ! "
                f"videoconvert ! pngenc ! filesink location={tmp_path}"
            )
            pipe = Gst.parse_launch(pipeline_str)
            bus = pipe.get_bus()
            pipe.set_state(Gst.State.PLAYING)
            msg = bus.timed_pop_filtered(4 * Gst.SECOND, Gst.MessageType.EOS | Gst.MessageType.ERROR)
            pipe.set_state(Gst.State.NULL)
            if msg and msg.type == Gst.MessageType.ERROR:
                err, _ = msg.parse_error()
                self.ready = False
                raise RuntimeError(f"PipeWire capture failed: {err}")
            data = Path(tmp_path).read_bytes()
            if len(data) < 64:
                self.ready = False
                raise RuntimeError("Empty screenshot frame returned from PipeWire.")
            return data
        finally:
            try:
                os.unlink(tmp_path)
            except OSError:
                pass

    def motion_abs(self, x: int, y: int) -> None:
        if not self.ensure_ready():
            raise RuntimeError(self.last_error or "Wayland portal not authorized.")
        self._bus.call_sync(
            "org.freedesktop.portal.Desktop",
            "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.RemoteDesktop",
            "NotifyPointerMotionAbsolute",
            GLib.Variant("(oa{sv}udd)", (self._session_handle, {}, self._stream_id, float(x), float(y))),
            None,
            Gio.DBusCallFlags.NONE,
            5000,
            None,
        )

    def button(self, button_name: str, pressed: bool) -> None:
        if not self.ensure_ready():
            raise RuntimeError(self.last_error or "Wayland portal not authorized.")
        code = BTN_CODES.get(button_name.lower(), 272)
        self._bus.call_sync(
            "org.freedesktop.portal.Desktop",
            "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.RemoteDesktop",
            "NotifyPointerButton",
            GLib.Variant("(oa{sv}iu)", (self._session_handle, {}, code, 1 if pressed else 0)),
            None,
            Gio.DBusCallFlags.NONE,
            5000,
            None,
        )

    def scroll(self, dx: int, dy: int) -> None:
        if not self.ensure_ready():
            raise RuntimeError(self.last_error or "Wayland portal not authorized.")
        if dy != 0:
            self._bus.call_sync(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.RemoteDesktop",
                "NotifyPointerAxisDiscrete",
                GLib.Variant("(oa{sv}ui)", (self._session_handle, {}, 0, -int(dy))),
                None,
                Gio.DBusCallFlags.NONE,
                5000,
                None,
            )
        if dx != 0:
            self._bus.call_sync(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.RemoteDesktop",
                "NotifyPointerAxisDiscrete",
                GLib.Variant("(oa{sv}ui)", (self._session_handle, {}, 1, int(dx))),
                None,
                Gio.DBusCallFlags.NONE,
                5000,
                None,
            )

    def keysym(self, keysym: int, pressed: bool) -> None:
        if not self.ensure_ready():
            raise RuntimeError(self.last_error or "Wayland portal not authorized.")
        self._bus.call_sync(
            "org.freedesktop.portal.Desktop",
            "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.RemoteDesktop",
            "NotifyKeyboardKeysym",
            GLib.Variant("(oa{sv}iu)", (self._session_handle, {}, int(keysym), 1 if pressed else 0)),
            None,
            Gio.DBusCallFlags.NONE,
            5000,
            None,
        )


def _resolve_keysym(name: str) -> int:
    key = name.strip().lower()
    if key in KEYSYM_MAP:
        return KEYSYM_MAP[key]
    if len(key) == 1:
        kv = Gdk.unicode_to_keyval(ord(name.strip()[0]))
        if kv:
            return int(kv)
    kv = Gdk.keyval_from_name(name.strip())
    if kv:
        return int(kv)
    raise ValueError(f"Unknown key name: {name}")


class LinuxDesktopBackend:
    def __init__(self) -> None:
        self.session_type = get_session_type()
        self.portal = WaylandPortalSession() if self.session_type == "wayland" else None
        self.ai_x, self.ai_y = 960, 540
        _, _, vw, vh = get_virtual_bounds()
        self.ai_x = vw // 2
        self.ai_y = vh // 2

    def authorize_wayland(self) -> tuple[bool, str]:
        if self.portal is None:
            return True, "X11 session active (no Wayland portal prompt needed)."
        ok = self.portal.ensure_ready()
        if ok:
            return True, "Wayland RemoteDesktop & ScreenCast authorized."
        return False, self.portal.last_error or "Wayland permission failed."

    def get_cursor_pos(self) -> tuple[int, int]:
        if self.session_type == "x11" and shutil.which("xdotool"):
            try:
                out = subprocess.check_output(["xdotool", "getmouselocation"], text=True, timeout=2)
                mx = re.search(r"x:(\d+)", out)
                my = re.search(r"y:(\d+)", out)
                if mx and my:
                    return int(mx.group(1)), int(my.group(1))
            except Exception:
                pass
        return self.ai_x, self.ai_y

    def screenshot_base64(self) -> str:
        if self.portal is not None:
            png_bytes = self.portal.capture_png_bytes()
            return base64.b64encode(png_bytes).decode("ascii")

        with tempfile.NamedTemporaryFile(suffix=".png", delete=False) as tf:
            tmp = tf.name
        try:
            if shutil.which("gnome-screenshot"):
                subprocess.run(["gnome-screenshot", "-f", tmp], check=True, timeout=5)
            elif shutil.which("import"):
                subprocess.run(["import", "-window", "root", tmp], check=True, timeout=5)
            elif shutil.which("scrot"):
                subprocess.run(["scrot", tmp], check=True, timeout=5)
            else:
                raise RuntimeError("No X11 screenshot binary found (install gnome-screenshot, scrot, or imagemagick).")
            return base64.b64encode(Path(tmp).read_bytes()).decode("ascii")
        finally:
            try:
                os.unlink(tmp)
            except OSError:
                pass

    def capture_screenshot(
        self,
        draw_cursor: bool = True,
        draw_grid: bool = False,
        max_width: int | None = None,
    ) -> dict[str, Any]:
        """Capture desktop PNG, optionally overlay cursor/grid, and return base64 + geometry."""
        raw_b64 = self.screenshot_base64()
        png_bytes = base64.b64decode(raw_b64)

        loader = GdkPixbuf.PixbufLoader.new_with_type("png")
        loader.write(png_bytes)
        loader.close()
        pb = loader.get_pixbuf()
        if pb is None:
            raise RuntimeError("Failed to decode captured PNG frame.")

        orig_w = pb.get_width()
        orig_h = pb.get_height()

        if draw_cursor or draw_grid:
            try:
                import cairo

                surface = cairo.ImageSurface.create_from_png(self._bytes_io_or_tmp(png_bytes))
                ctx = cairo.Context(surface)
                if draw_grid:
                    ctx.set_source_rgba(0.23, 0.51, 0.96, 0.38)
                    ctx.set_line_width(1.0)
                    for gx in range(200, orig_w, 200):
                        ctx.move_to(gx, 0)
                        ctx.line_to(gx, orig_h)
                    for gy in range(200, orig_h, 200):
                        ctx.move_to(0, gy)
                        ctx.line_to(orig_w, gy)
                    ctx.stroke()
                if draw_cursor:
                    cx, cy = self.get_cursor_pos()
                    if 0 <= cx < orig_w and 0 <= cy < orig_h:
                        ctx.set_source_rgba(0.13, 0.77, 0.37, 0.95)
                        ctx.set_line_width(2.5)
                        ctx.arc(cx, cy, 12, 0, 6.283185)
                        ctx.stroke()
                        ctx.move_to(cx - 18, cy)
                        ctx.line_to(cx + 18, cy)
                        ctx.move_to(cx, cy - 18)
                        ctx.line_to(cx, cy + 18)
                        ctx.stroke()
                import io

                buf = io.BytesIO()
                surface.write_to_png(buf)
                png_bytes = buf.getvalue()
                raw_b64 = base64.b64encode(png_bytes).decode("ascii")
            except Exception:
                pass

        out_w, out_h = orig_w, orig_h
        if max_width and max_width > 0 and orig_w > max_width:
            loader2 = GdkPixbuf.PixbufLoader.new_with_type("png")
            loader2.write(png_bytes)
            loader2.close()
            pb2 = loader2.get_pixbuf()
            if pb2 is not None:
                out_w = int(max_width)
                out_h = max(1, int(round(orig_h * (out_w / orig_w))))
                scaled = pb2.scale_simple(out_w, out_h, GdkPixbuf.InterpType.BILINEAR)
                if scaled is not None:
                    ok, out_bytes = scaled.save_to_bufferv("png", [], [])
                    if ok:
                        raw_b64 = base64.b64encode(out_bytes).decode("ascii")

        mons = get_monitors_metadata()
        primary = mons[0] if mons else None
        return {
            "imageBase64": raw_b64,
            "meta": {
                "Width": out_w,
                "Height": out_h,
                "NativeWidth": orig_w,
                "NativeHeight": orig_h,
                "OriginX": 0,
                "OriginY": 0,
                "Scale": primary.scale if primary else 1.0,
                "Backend": self.session_type,
            },
        }

    @staticmethod
    def _bytes_io_or_tmp(data: bytes) -> Any:
        import io

        return io.BytesIO(data)

    def move_mouse(self, x: int, y: int) -> tuple[int, int]:
        self.ai_x, self.ai_y = int(x), int(y)
        if self.portal is not None:
            self.portal.motion_abs(self.ai_x, self.ai_y)
        elif shutil.which("xdotool"):
            subprocess.run(["xdotool", "mousemove", "--sync", str(self.ai_x), str(self.ai_y)], check=True, timeout=4)
        return self.ai_x, self.ai_y

    def mouse_click(self, x: int | None, y: int | None, button: str = "left", clicks: int = 1) -> tuple[int, int]:
        tx = self.ai_x if x is None else int(x)
        ty = self.ai_y if y is None else int(y)
        self.move_mouse(tx, ty)
        if self.portal is not None:
            for _ in range(clicks):
                self.portal.button(button, True)
                time.sleep(0.03)
                self.portal.button(button, False)
                time.sleep(0.04)
        elif shutil.which("xdotool"):
            btn = X11_BTN_NUM.get(button.lower(), "1")
            subprocess.run(["xdotool", "click", "--repeat", str(clicks), btn], check=True, timeout=4)
        return self.ai_x, self.ai_y

    def mouse_button(self, x: int | None, y: int | None, button: str, down: bool) -> tuple[int, int]:
        if x is not None and y is not None:
            self.move_mouse(int(x), int(y))
        if self.portal is not None:
            self.portal.button(button, down)
        elif shutil.which("xdotool"):
            btn = X11_BTN_NUM.get(button.lower(), "1")
            subprocess.run(["xdotool", "mousedown" if down else "mouseup", btn], check=True, timeout=4)
        return self.ai_x, self.ai_y

    def mouse_drag(self, sx: int, sy: int, ex: int, ey: int, button: str = "left", duration_ms: int = 250) -> tuple[int, int]:
        self.move_mouse(sx, sy)
        self.mouse_button(sx, sy, button, True)
        steps = max(5, min(25, duration_ms // 20))
        for i in range(1, steps + 1):
            nx = int(sx + (ex - sx) * (i / steps))
            ny = int(sy + (ey - sy) * (i / steps))
            self.move_mouse(nx, ny)
            time.sleep(max(0.005, duration_ms / 1000.0 / steps))
        self.mouse_button(ex, ey, button, False)
        return self.ai_x, self.ai_y

    def mouse_scroll(self, dx: int, dy: int, x: int | None = None, y: int | None = None) -> None:
        if x is not None and y is not None:
            self.move_mouse(int(x), int(y))
        if self.portal is not None:
            self.portal.scroll(dx, dy)
        elif shutil.which("xdotool"):
            if dy != 0:
                btn = "4" if dy > 0 else "5"
                subprocess.run(["xdotool", "click", "--repeat", str(abs(dy)), btn], check=True, timeout=4)

    def type_text(self, text: str, interval_ms: int = 0) -> None:
        if self.portal is not None:
            for ch in text:
                kv = Gdk.unicode_to_keyval(ord(ch))
                if kv:
                    self.portal.keysym(int(kv), True)
                    self.portal.keysym(int(kv), False)
                    if interval_ms > 0:
                        time.sleep(interval_ms / 1000.0)
        elif shutil.which("xdotool"):
            subprocess.run(["xdotool", "type", "--delay", str(max(1, interval_ms)), "--", text], check=True, timeout=15)

    def key_press(self, key: str, presses: int = 1) -> None:
        if self.portal is not None:
            ks = _resolve_keysym(key)
            for _ in range(presses):
                self.portal.keysym(ks, True)
                self.portal.keysym(ks, False)
                time.sleep(0.02)
        elif shutil.which("xdotool"):
            xkey = XDOTOOL_KEY_MAP.get(key.strip().lower(), key.strip())
            subprocess.run(["xdotool", "key", "--repeat", str(presses), xkey], check=True, timeout=5)

    def hotkey(self, keys: list[str]) -> None:
        if not keys:
            return
        if self.portal is not None:
            ksyms = [_resolve_keysym(k) for k in keys]
            for ks in ksyms:
                self.portal.keysym(ks, True)
            time.sleep(0.03)
            for ks in reversed(ksyms):
                self.portal.keysym(ks, False)
        elif shutil.which("xdotool"):
            combo = "+".join(XDOTOOL_KEY_MAP.get(k.strip().lower(), k.strip()) for k in keys)
            subprocess.run(["xdotool", "key", combo], check=True, timeout=5)

    def list_windows(self) -> list[dict[str, Any]]:
        windows: list[dict[str, Any]] = []
        if shutil.which("wmctrl"):
            try:
                out = subprocess.check_output(["wmctrl", "-lGp"], text=True, timeout=3, stderr=subprocess.DEVNULL)
                for line in out.splitlines():
                    parts = line.split(None, 8)
                    if len(parts) >= 9:
                        wid, _desk, _pid, x, y, w, h, _host, title = parts
                        windows.append(
                            {
                                "hwnd": wid,
                                "title": title,
                                "x": int(x),
                                "y": int(y),
                                "width": int(w),
                                "height": int(h),
                            }
                        )
            except Exception:
                pass
        return windows

    def focus_window(self, hwnd: Any = None, title: str | None = None) -> dict[str, Any]:
        if shutil.which("wmctrl"):
            try:
                if hwnd is not None:
                    res = subprocess.run(["wmctrl", "-ia", str(hwnd)], timeout=3)
                    if res.returncode == 0:
                        return {"focused": True, "hwnd": str(hwnd)}
                if title:
                    res = subprocess.run(["wmctrl", "-a", title], timeout=3)
                    if res.returncode == 0:
                        return {"focused": True, "title": title}
            except Exception:
                pass
        return {"focused": False, "note": "No matching X11/XWayland window found (native Wayland isolates windows)."}
