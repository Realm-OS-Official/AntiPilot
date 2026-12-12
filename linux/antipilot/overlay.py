from __future__ import annotations

import ctypes
import math
import queue
import threading
import time
from typing import Any

from .backend import get_virtual_bounds


class _XVisualInfo(ctypes.Structure):
    _fields_ = [
        ("visual", ctypes.c_void_p),
        ("visualid", ctypes.c_ulong),
        ("screen", ctypes.c_int),
        ("depth", ctypes.c_int),
        ("c_class", ctypes.c_int),
        ("red_mask", ctypes.c_ulong),
        ("green_mask", ctypes.c_ulong),
        ("blue_mask", ctypes.c_ulong),
        ("colormap_size", ctypes.c_int),
        ("bits_per_rgb", ctypes.c_int),
    ]


class _XSetWindowAttributes(ctypes.Structure):
    _fields_ = [
        ("background_pixmap", ctypes.c_ulong),
        ("background_pixel", ctypes.c_ulong),
        ("border_pixmap", ctypes.c_ulong),
        ("border_pixel", ctypes.c_ulong),
        ("bit_gravity", ctypes.c_int),
        ("win_gravity", ctypes.c_int),
        ("backing_store", ctypes.c_int),
        ("backing_planes", ctypes.c_ulong),
        ("backing_pixel", ctypes.c_ulong),
        ("save_under", ctypes.c_int),
        ("event_mask", ctypes.c_long),
        ("do_not_propagate_mask", ctypes.c_long),
        ("override_redirect", ctypes.c_int),
        ("colormap", ctypes.c_ulong),
        ("cursor", ctypes.c_ulong),
    ]


def _load_libs() -> tuple[Any, Any, Any] | None:
    try:
        x11 = ctypes.CDLL("libX11.so.6")
        xfixes = ctypes.CDLL("libXfixes.so.3")
        cairo = ctypes.CDLL("libcairo.so.2")

        x11.XOpenDisplay.argtypes = [ctypes.c_char_p]
        x11.XOpenDisplay.restype = ctypes.c_void_p
        x11.XCloseDisplay.argtypes = [ctypes.c_void_p]
        x11.XDefaultScreen.argtypes = [ctypes.c_void_p]
        x11.XRootWindow.argtypes = [ctypes.c_void_p, ctypes.c_int]
        x11.XRootWindow.restype = ctypes.c_ulong
        x11.XDisplayWidth.argtypes = [ctypes.c_void_p, ctypes.c_int]
        x11.XDisplayHeight.argtypes = [ctypes.c_void_p, ctypes.c_int]
        x11.XMatchVisualInfo.argtypes = [
            ctypes.c_void_p,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.POINTER(_XVisualInfo),
        ]
        x11.XMatchVisualInfo.restype = ctypes.c_int
        x11.XCreateColormap.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_void_p, ctypes.c_int]
        x11.XCreateColormap.restype = ctypes.c_ulong
        x11.XCreateWindow.argtypes = [
            ctypes.c_void_p,
            ctypes.c_ulong,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.c_uint,
            ctypes.c_uint,
            ctypes.c_uint,
            ctypes.c_int,
            ctypes.c_uint,
            ctypes.c_void_p,
            ctypes.c_ulong,
            ctypes.POINTER(_XSetWindowAttributes),
        ]
        x11.XCreateWindow.restype = ctypes.c_ulong
        x11.XMapRaised.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        x11.XUnmapWindow.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        x11.XMoveWindow.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_int]
        x11.XRaiseWindow.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        x11.XDestroyWindow.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        x11.XFreeColormap.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        x11.XFlush.argtypes = [ctypes.c_void_p]

        xfixes.XFixesCreateRegion.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_int]
        xfixes.XFixesCreateRegion.restype = ctypes.c_ulong
        xfixes.XFixesSetWindowShapeRegion.argtypes = [
            ctypes.c_void_p,
            ctypes.c_ulong,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.c_int,
            ctypes.c_ulong,
        ]
        xfixes.XFixesDestroyRegion.argtypes = [ctypes.c_void_p, ctypes.c_ulong]

        cairo.cairo_xlib_surface_create.argtypes = [
            ctypes.c_void_p,
            ctypes.c_ulong,
            ctypes.c_void_p,
            ctypes.c_int,
            ctypes.c_int,
        ]
        cairo.cairo_xlib_surface_create.restype = ctypes.c_void_p
        cairo.cairo_create.argtypes = [ctypes.c_void_p]
        cairo.cairo_create.restype = ctypes.c_void_p
        cairo.cairo_destroy.argtypes = [ctypes.c_void_p]
        cairo.cairo_surface_destroy.argtypes = [ctypes.c_void_p]
        cairo.cairo_set_operator.argtypes = [ctypes.c_void_p, ctypes.c_int]
        cairo.cairo_paint.argtypes = [ctypes.c_void_p]
        cairo.cairo_set_source_rgba.argtypes = [
            ctypes.c_void_p,
            ctypes.c_double,
            ctypes.c_double,
            ctypes.c_double,
            ctypes.c_double,
        ]
        cairo.cairo_set_line_width.argtypes = [ctypes.c_void_p, ctypes.c_double]
        cairo.cairo_set_line_join.argtypes = [ctypes.c_void_p, ctypes.c_int]
        cairo.cairo_new_path.argtypes = [ctypes.c_void_p]
        cairo.cairo_move_to.argtypes = [ctypes.c_void_p, ctypes.c_double, ctypes.c_double]
        cairo.cairo_line_to.argtypes = [ctypes.c_void_p, ctypes.c_double, ctypes.c_double]
        cairo.cairo_close_path.argtypes = [ctypes.c_void_p]
        cairo.cairo_fill.argtypes = [ctypes.c_void_p]
        cairo.cairo_fill_preserve.argtypes = [ctypes.c_void_p]
        cairo.cairo_stroke.argtypes = [ctypes.c_void_p]
        cairo.cairo_arc.argtypes = [
            ctypes.c_void_p,
            ctypes.c_double,
            ctypes.c_double,
            ctypes.c_double,
            ctypes.c_double,
            ctypes.c_double,
        ]
        cairo.cairo_select_font_face.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int, ctypes.c_int]
        cairo.cairo_set_font_size.argtypes = [ctypes.c_void_p, ctypes.c_double]
        cairo.cairo_show_text.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
        return x11, xfixes, cairo
    except Exception:
        return None


class LinuxOverlayManager:
    """Click-through ARGB32 X11/XWayland floating AI cursor & click ripple mirroring Windows overlays."""

    CURSOR_W = 76
    CURSOR_H = 42
    TIP_X = 4
    TIP_Y = 4
    RIPPLE_SIZE = 68

    def __init__(self) -> None:
        self._q: queue.Queue[tuple[str, Any]] = queue.Queue()
        self._stop_event = threading.Event()
        self._thread = threading.Thread(target=self._run, name="antipilot-overlay", daemon=True)
        self._thread.start()

    def update_cursor(self, x: int, y: int, visible: bool, state: str) -> None:
        self._q.put(("cursor", (int(x), int(y), bool(visible), str(state))))

    def trigger_ripple(self, x: int, y: int, button: str = "left") -> None:
        self._q.put(("ripple", (int(x), int(y), str(button))))

    def close(self) -> None:
        self._stop_event.set()
        self._q.put(("quit", None))
        if self._thread.is_alive():
            self._thread.join(timeout=1.0)

    def _screen_to_x11(self, x11: Any, dpy: Any, scr: int, sx: int, sy: int) -> tuple[int, int]:
        x11_w = max(1, int(x11.XDisplayWidth(dpy, scr)))
        x11_h = max(1, int(x11.XDisplayHeight(dpy, scr)))
        vx, vy, vw, vh = get_virtual_bounds()
        rx = ((sx - vx) * x11_w) / max(1, vw)
        ry = ((sy - vy) * x11_h) / max(1, vh)
        return int(round(rx)), int(round(ry))

    @staticmethod
    def _create_clickthrough_window(x11: Any, xfixes: Any, dpy: Any, root: int, vi: _XVisualInfo, cmap: int, w: int, h: int) -> int:
        attrs = _XSetWindowAttributes()
        attrs.colormap = cmap
        attrs.background_pixel = 0
        attrs.border_pixel = 0
        attrs.override_redirect = 1
        mask = (1 << 1) | (1 << 3) | (1 << 9) | (1 << 13)
        win = x11.XCreateWindow(dpy, root, -200, -200, w, h, 0, 32, 1, vi.visual, mask, ctypes.byref(attrs))
        empty_reg = xfixes.XFixesCreateRegion(dpy, None, 0)
        xfixes.XFixesSetWindowShapeRegion(dpy, win, 2, 0, 0, empty_reg)  # ShapeInput = 2
        xfixes.XFixesDestroyRegion(dpy, empty_reg)
        return int(win)

    def _draw_cursor(self, cairo: Any, dpy: Any, win: int, vi: _XVisualInfo, state: str) -> None:
        surf = cairo.cairo_xlib_surface_create(dpy, win, vi.visual, self.CURSOR_W, self.CURSOR_H)
        cr = cairo.cairo_create(surf)
        # Clear fully transparent (CAIRO_OPERATOR_CLEAR = 0)
        cairo.cairo_set_operator(cr, 0)
        cairo.cairo_paint(cr)
        # Normal blend (CAIRO_OPERATOR_OVER = 2)
        cairo.cairo_set_operator(cr, 2)

        if state == "Armed":
            r, g, b = 110 / 255.0, 231 / 255.0, 183 / 255.0
        elif state == "Paused":
            r, g, b = 252 / 255.0, 211 / 255.0, 77 / 255.0
        else:
            r, g, b = 244 / 255.0, 63 / 255.0, 94 / 255.0

        pts = [(4, 4), (4, 28), (10.5, 22.5), (15, 32), (19, 30.2), (14.5, 20.5), (22.5, 20)]
        cairo.cairo_new_path(cr)
        cairo.cairo_move_to(cr, ctypes.c_double(pts[0][0]), ctypes.c_double(pts[0][1]))
        for px, py in pts[1:]:
            cairo.cairo_line_to(cr, ctypes.c_double(px), ctypes.c_double(py))
        cairo.cairo_close_path(cr)
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(r), ctypes.c_double(g), ctypes.c_double(b), ctypes.c_double(1.0))
        cairo.cairo_fill_preserve(cr)
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(15 / 255.0), ctypes.c_double(23 / 255.0), ctypes.c_double(42 / 255.0), ctypes.c_double(1.0))
        cairo.cairo_set_line_width(cr, ctypes.c_double(2.2))
        cairo.cairo_set_line_join(cr, 1)  # CAIRO_LINE_JOIN_ROUND
        cairo.cairo_stroke(cr)

        # Rounded "AI" pill badge beside cursor (x=24, y=16, w=30, h=17, radius=8)
        px, py, pw, ph, pr = 24.0, 16.0, 30.0, 17.0, 8.0
        cairo.cairo_new_path(cr)
        cairo.cairo_arc(cr, ctypes.c_double(px + pw - pr), ctypes.c_double(py + pr), ctypes.c_double(pr), ctypes.c_double(-math.pi / 2), ctypes.c_double(0))
        cairo.cairo_arc(cr, ctypes.c_double(px + pw - pr), ctypes.c_double(py + ph - pr), ctypes.c_double(pr), ctypes.c_double(0), ctypes.c_double(math.pi / 2))
        cairo.cairo_arc(cr, ctypes.c_double(px + pr), ctypes.c_double(py + ph - pr), ctypes.c_double(pr), ctypes.c_double(math.pi / 2), ctypes.c_double(math.pi))
        cairo.cairo_arc(cr, ctypes.c_double(px + pr), ctypes.c_double(py + pr), ctypes.c_double(pr), ctypes.c_double(math.pi), ctypes.c_double(1.5 * math.pi))
        cairo.cairo_close_path(cr)
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(15 / 255.0), ctypes.c_double(23 / 255.0), ctypes.c_double(42 / 255.0), ctypes.c_double(0.95))
        cairo.cairo_fill_preserve(cr)
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(r), ctypes.c_double(g), ctypes.c_double(b), ctypes.c_double(1.0))
        cairo.cairo_set_line_width(cr, ctypes.c_double(1.6))
        cairo.cairo_stroke(cr)

        cairo.cairo_select_font_face(cr, b"sans-serif", 0, 1)  # CAIRO_FONT_WEIGHT_BOLD
        cairo.cairo_set_font_size(cr, ctypes.c_double(10.5))
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(r), ctypes.c_double(g), ctypes.c_double(b), ctypes.c_double(1.0))
        cairo.cairo_move_to(cr, ctypes.c_double(px + 9.0), ctypes.c_double(py + 12.2))
        cairo.cairo_show_text(cr, b"AI")

        cairo.cairo_destroy(cr)
        cairo.cairo_surface_destroy(surf)

    def _draw_ripple(self, cairo: Any, dpy: Any, win: int, vi: _XVisualInfo, progress: float, button: str) -> None:
        surf = cairo.cairo_xlib_surface_create(dpy, win, vi.visual, self.RIPPLE_SIZE, self.RIPPLE_SIZE)
        cr = cairo.cairo_create(surf)
        cairo.cairo_set_operator(cr, 0)
        cairo.cairo_paint(cr)
        cairo.cairo_set_operator(cr, 2)

        btn = button.lower()
        if btn == "right":
            r, g, b = 251 / 255.0, 191 / 255.0, 36 / 255.0
        elif btn == "middle":
            r, g, b = 52 / 255.0, 211 / 255.0, 153 / 255.0
        else:
            r, g, b = 59 / 255.0, 130 / 255.0, 246 / 255.0

        alpha = max(0.0, 1.0 - progress)
        rad = 6.0 + progress * 23.0
        center = self.RIPPLE_SIZE / 2.0
        cairo.cairo_new_path(cr)
        cairo.cairo_arc(cr, ctypes.c_double(center), ctypes.c_double(center), ctypes.c_double(rad), ctypes.c_double(0), ctypes.c_double(2 * math.pi))
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(r), ctypes.c_double(g), ctypes.c_double(b), ctypes.c_double(alpha * 0.28))
        cairo.cairo_fill_preserve(cr)
        cairo.cairo_set_source_rgba(cr, ctypes.c_double(r), ctypes.c_double(g), ctypes.c_double(b), ctypes.c_double(alpha))
        cairo.cairo_set_line_width(cr, ctypes.c_double(2.6))
        cairo.cairo_stroke(cr)

        cairo.cairo_destroy(cr)
        cairo.cairo_surface_destroy(surf)

    def _run(self) -> None:
        libs = _load_libs()
        if libs is None:
            return
        x11, xfixes, cairo = libs
        dpy = x11.XOpenDisplay(None)
        if not dpy:
            return

        scr = x11.XDefaultScreen(dpy)
        root = x11.XRootWindow(dpy, scr)
        vi = _XVisualInfo()
        if not x11.XMatchVisualInfo(dpy, scr, 32, 4, ctypes.byref(vi)):
            x11.XCloseDisplay(dpy)
            return

        cmap = x11.XCreateColormap(dpy, root, vi.visual, 0)
        cursor_win = self._create_clickthrough_window(x11, xfixes, dpy, root, vi, cmap, self.CURSOR_W, self.CURSOR_H)
        ripple_win = self._create_clickthrough_window(x11, xfixes, dpy, root, vi, cmap, self.RIPPLE_SIZE, self.RIPPLE_SIZE)

        cursor_visible = False
        cursor_state = "Armed"
        cursor_x = 0
        cursor_y = 0
        ripple_active = False
        ripple_start = 0.0
        ripple_btn = "left"
        last_raise = 0.0

        try:
            while not self._stop_event.is_set():
                timeout = 0.025 if ripple_active else 0.18
                try:
                    kind, payload = self._q.get(timeout=timeout)
                    while True:
                        if kind == "quit":
                            return
                        if kind == "cursor":
                            cx, cy, vis, st = payload
                            should_show = vis and st == "Armed"
                            state_changed = st != cursor_state
                            cursor_state = st
                            cursor_x, cursor_y = cx, cy
                            if not should_show:
                                if cursor_visible:
                                    x11.XUnmapWindow(dpy, cursor_win)
                                    x11.XFlush(dpy)
                                    cursor_visible = False
                            else:
                                lx, ly = self._screen_to_x11(x11, dpy, scr, cx, cy)
                                x11.XMoveWindow(dpy, cursor_win, lx - self.TIP_X, ly - self.TIP_Y)
                                if not cursor_visible:
                                    x11.XMapRaised(dpy, cursor_win)
                                    cursor_visible = True
                                if state_changed or True:
                                    self._draw_cursor(cairo, dpy, cursor_win, vi, cursor_state)
                                x11.XRaiseWindow(dpy, cursor_win)
                                x11.XFlush(dpy)
                        elif kind == "ripple":
                            rx, ry, btn = payload
                            lx, ly = self._screen_to_x11(x11, dpy, scr, rx, ry)
                            ripple_start = time.monotonic()
                            ripple_btn = btn
                            ripple_active = True
                            half = self.RIPPLE_SIZE // 2
                            x11.XMoveWindow(dpy, ripple_win, lx - half, ly - half)
                            x11.XMapRaised(dpy, ripple_win)
                            self._draw_ripple(cairo, dpy, ripple_win, vi, 0.0, ripple_btn)
                            x11.XFlush(dpy)
                        try:
                            kind, payload = self._q.get_nowait()
                        except queue.Empty:
                            break
                except queue.Empty:
                    pass

                now = time.monotonic()
                if ripple_active:
                    elapsed = (now - ripple_start) / 0.28
                    if elapsed >= 1.0:
                        ripple_active = False
                        x11.XUnmapWindow(dpy, ripple_win)
                        x11.XFlush(dpy)
                    else:
                        self._draw_ripple(cairo, dpy, ripple_win, vi, elapsed, ripple_btn)
                        x11.XRaiseWindow(dpy, ripple_win)
                        x11.XFlush(dpy)

                if cursor_visible and (now - last_raise) >= 0.20:
                    last_raise = now
                    x11.XRaiseWindow(dpy, cursor_win)
                    self._draw_cursor(cairo, dpy, cursor_win, vi, cursor_state)
                    x11.XFlush(dpy)
        finally:
            try:
                x11.XDestroyWindow(dpy, cursor_win)
                x11.XDestroyWindow(dpy, ripple_win)
                x11.XFreeColormap(dpy, cmap)
                x11.XCloseDisplay(dpy)
            except Exception:
                pass
