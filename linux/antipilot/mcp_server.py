from __future__ import annotations

import json
import sys
from typing import Any

from . import APP_VERSION
from .protocol import send_or_autolaunch

TOOL_TO_ACTION = {
    "pc_screenshot": "screenshot",
    "pc_get_state": "get_state",
    "pc_mouse_move": "mouse_move",
    "pc_mouse_click": "mouse_click",
    "pc_mouse_down": "mouse_down",
    "pc_mouse_up": "mouse_up",
    "pc_mouse_drag": "mouse_drag",
    "pc_mouse_scroll": "mouse_scroll",
    "pc_type_text": "type_text",
    "pc_key_press": "key_press",
    "pc_hotkey": "hotkey",
    "pc_list_windows": "list_windows",
    "pc_focus_window": "focus_window",
    "pc_wait": "wait",
}


def build_tool_definitions() -> list[dict[str, Any]]:
    return [
        {
            "name": "pc_screenshot",
            "description": "Capture the desktop (or active display) and return a PNG image plus cursor and monitor geometry.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "include_cursor": {"type": "boolean", "description": "Draw a visual cursor crosshair on the screenshot (default true)."},
                    "draw_grid": {"type": "boolean", "description": "Overlay a 200px coordinate grid (default false)."},
                    "max_width": {"type": "integer", "description": "Optional max pixel width to resize the image."},
                },
            },
        },
        {
            "name": "pc_get_state",
            "description": "Get AntiPilot safety state, permission flags, cursor position, foreground window, and monitors.",
            "inputSchema": {"type": "object", "properties": {}},
        },
        {
            "name": "pc_mouse_move",
            "description": "Move the pointer to absolute screen pixel coordinates (x, y).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "x": {"type": "integer"},
                    "y": {"type": "integer"},
                    "smooth": {"type": "boolean"},
                },
                "required": ["x", "y"],
            },
        },
        {
            "name": "pc_mouse_click",
            "description": "Click mouse button at (x, y) or at the current AI cursor position.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "x": {"type": "integer"},
                    "y": {"type": "integer"},
                    "button": {"type": "string", "enum": ["left", "right", "middle"]},
                    "clicks": {"type": "integer", "minimum": 1, "maximum": 3},
                    "modifiers": {"type": "array", "items": {"type": "string"}},
                    "smooth": {"type": "boolean"},
                },
            },
        },
        {
            "name": "pc_mouse_down",
            "description": "Press and hold a mouse button.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "x": {"type": "integer"},
                    "y": {"type": "integer"},
                    "button": {"type": "string", "enum": ["left", "right", "middle"]},
                },
            },
        },
        {
            "name": "pc_mouse_up",
            "description": "Release a mouse button.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "x": {"type": "integer"},
                    "y": {"type": "integer"},
                    "button": {"type": "string", "enum": ["left", "right", "middle"]},
                },
            },
        },
        {
            "name": "pc_mouse_drag",
            "description": "Drag from (start_x, start_y) to (end_x, end_y).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "start_x": {"type": "integer"},
                    "start_y": {"type": "integer"},
                    "end_x": {"type": "integer"},
                    "end_y": {"type": "integer"},
                    "button": {"type": "string", "enum": ["left", "right", "middle"]},
                    "duration_ms": {"type": "integer"},
                },
                "required": ["start_x", "start_y", "end_x", "end_y"],
            },
        },
        {
            "name": "pc_mouse_scroll",
            "description": "Scroll wheel vertically or horizontally.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "delta_y": {"type": "integer", "description": "Positive scrolls up, negative scrolls down."},
                    "delta_x": {"type": "integer", "description": "Horizontal scroll delta."},
                    "x": {"type": "integer"},
                    "y": {"type": "integer"},
                },
            },
        },
        {
            "name": "pc_type_text",
            "description": "Type Unicode text into the currently focused window.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "text": {"type": "string"},
                    "interval_ms": {"type": "integer"},
                    "press_enter": {"type": "boolean", "description": "Press Enter after typing."},
                },
                "required": ["text"],
            },
        },
        {
            "name": "pc_key_press",
            "description": "Press a named key (enter, tab, esc, backspace, up, down, f1..f12, a..z, etc.).",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "key": {"type": "string"},
                    "presses": {"type": "integer", "minimum": 1, "maximum": 20},
                },
                "required": ["key"],
            },
        },
        {
            "name": "pc_hotkey",
            "description": "Press a simultaneous hotkey combination, e.g. ['ctrl', 'c'] or ['alt', 'tab'].",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "keys": {"type": "array", "items": {"type": "string"}, "minItems": 1},
                },
                "required": ["keys"],
            },
        },
        {
            "name": "pc_list_windows",
            "description": "List visible desktop windows with titles and bounds.",
            "inputSchema": {
                "type": "object",
                "properties": {"include_minimized": {"type": "boolean"}},
            },
        },
        {
            "name": "pc_focus_window",
            "description": "Focus a window by handle/id or title/process substring.",
            "inputSchema": {
                "type": "object",
                "properties": {
                    "hwnd": {"type": ["integer", "string"]},
                    "title": {"type": "string"},
                    "process": {"type": "string"},
                },
            },
        },
        {
            "name": "pc_wait",
            "description": "Wait for a duration in milliseconds.",
            "inputSchema": {
                "type": "object",
                "properties": {"ms": {"type": "integer", "minimum": 1, "maximum": 30000}},
                "required": ["ms"],
            },
        },
    ]


def _make_result(req_id: Any, result: dict[str, Any]) -> dict[str, Any]:
    return {"jsonrpc": "2.0", "id": req_id, "result": result}


def _make_error(req_id: Any, code: int, message: str) -> dict[str, Any]:
    return {"jsonrpc": "2.0", "id": req_id, "error": {"code": code, "message": message}}


def handle_request(req_id: Any, method: str, params: dict[str, Any] | None) -> dict[str, Any]:
    try:
        if method == "initialize":
            req_ver = (params or {}).get("protocolVersion") or "2024-11-05"
            negotiated = req_ver if req_ver in ("2024-11-05", "2025-03-26", "2025-06-18") else "2024-11-05"
            return _make_result(
                req_id,
                {
                    "protocolVersion": negotiated,
                    "capabilities": {"tools": {"listChanged": False}},
                    "serverInfo": {"name": "antipilot", "version": APP_VERSION},
                },
            )
        if method == "ping":
            return _make_result(req_id, {})
        if method == "tools/list":
            return _make_result(req_id, {"tools": build_tool_definitions()})
        if method == "tools/call":
            tool_name = (params or {}).get("name", "")
            action = TOOL_TO_ACTION.get(tool_name)
            if not action:
                return _make_error(req_id, -32602, f"Unknown tool '{tool_name}'.")
            args = (params or {}).get("arguments") or {}
            resp = send_or_autolaunch(action, args)
            if not resp.get("ok"):
                content = [{"type": "text", "text": resp.get("error") or "Unknown error from AntiPilot."}]
                if resp.get("data") is not None:
                    content.append({"type": "text", "text": json.dumps(resp["data"])})
                return _make_result(req_id, {"isError": True, "content": content})

            content = []
            if resp.get("imageBase64"):
                content.append({"type": "image", "data": resp["imageBase64"], "mimeType": "image/png"})
            if resp.get("data") is not None:
                content.append({"type": "text", "text": json.dumps(resp["data"])})
            elif not content:
                content.append({"type": "text", "text": json.dumps({"ok": True})})
            return _make_result(req_id, {"content": content})

        return _make_error(req_id, -32601, f"Method not found: {method}")
    except Exception as exc:
        return _make_error(req_id, -32603, str(exc))


def run_mcp_stdio() -> int:
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            obj = json.loads(line)
        except Exception as exc:
            sys.stdout.write(json.dumps(_make_error(None, -32700, f"Parse error: {exc}")) + "\n")
            sys.stdout.flush()
            continue

        if not isinstance(obj, dict):
            continue
        req_id = obj.get("id")
        method = obj.get("method")
        if not method or req_id is None:
            continue

        response = handle_request(req_id, str(method), obj.get("params"))
        sys.stdout.write(json.dumps(response) + "\n")
        sys.stdout.flush()
    return 0
