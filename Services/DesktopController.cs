using System.Text.Json;
using AntiPilot.Models;

namespace AntiPilot.Services;

public sealed class DesktopController
{
    private readonly object _lock = new();
    private readonly ScreenService _screen;
    private readonly InputService _input;
    private readonly SafetySettings _settings = new();

    public event Action<ActionLogEntry>? ActionLogged;
    public event Action<SafetySettings>? SettingsChanged;
    public event Action? ShowUiRequested;
    public event Action<int, int, string>? VisualClickRequested;
    public event Action<int, int, bool, ControlState>? AiCursorUpdated;

    public DesktopController()
    {
        _screen = new ScreenService();
        _input = new InputService(
            _screen,
            shouldAbort: () =>
            {
                lock (_lock)
                {
                    return _settings.State != ControlState.Armed;
                }
            },
            isSeparateCursor: () =>
            {
                lock (_lock)
                {
                    return _settings.SeparateAiCursor;
                }
            },
            onVisualClick: (x, y, btn) =>
            {
                bool show;
                lock (_lock) { show = _settings.ShowClickIndicator; }
                if (show) VisualClickRequested?.Invoke(x, y, btn);
            },
            onAiCursorMoved: (x, y) =>
            {
                SafetySettings snap = GetSettingsSnapshot();
                AiCursorUpdated?.Invoke(x, y, snap.SeparateAiCursor && snap.State == ControlState.Armed, snap.State);
            });
    }

    public (int X, int Y) GetAiCursorPosition() => _input.GetAiCursorPosition();

    public SafetySettings GetSettingsSnapshot()
    {
        lock (_lock)
        {
            return new SafetySettings
            {
                State = _settings.State,
                AllowMouse = _settings.AllowMouse,
                AllowKeyboard = _settings.AllowKeyboard,
                AllowScreenshots = _settings.AllowScreenshots,
                AllowWindowControl = _settings.AllowWindowControl,
                ShowClickIndicator = _settings.ShowClickIndicator,
                SeparateAiCursor = _settings.SeparateAiCursor
            };
        }
    }

    public void UpdateSettings(Action<SafetySettings> mutator)
    {
        SafetySettings snapshot;
        lock (_lock)
        {
            mutator(_settings);
            snapshot = new SafetySettings
            {
                State = _settings.State,
                AllowMouse = _settings.AllowMouse,
                AllowKeyboard = _settings.AllowKeyboard,
                AllowScreenshots = _settings.AllowScreenshots,
                AllowWindowControl = _settings.AllowWindowControl,
                ShowClickIndicator = _settings.ShowClickIndicator,
                SeparateAiCursor = _settings.SeparateAiCursor
            };
        }
        SettingsChanged?.Invoke(snapshot);
        var (ax, ay) = _input.GetAiCursorPosition();
        AiCursorUpdated?.Invoke(ax, ay, snapshot.SeparateAiCursor && snapshot.State == ControlState.Armed, snapshot.State);
    }

    public void TriggerEmergencyStop()
    {
        UpdateSettings(s => s.State = ControlState.EmergencyStopped);
        try { _input.ReleaseCommonModifiersAndButtons(); } catch { }
        Log("EMERGENCY_STOP", "Stopped via hotkey or button", allowed: true);
    }

    public void TogglePause()
    {
        ControlState next = ControlState.Paused;
        UpdateSettings(s =>
        {
            s.State = s.State == ControlState.Armed ? ControlState.Paused : ControlState.Armed;
            next = s.State;
        });
        if (next != ControlState.Armed)
        {
            try { _input.ReleaseCommonModifiersAndButtons(); } catch { }
        }
        Log("STATE_CHANGE", $"Control state set to {next}", allowed: true);
    }

    public void Resume()
    {
        UpdateSettings(s => s.State = ControlState.Armed);
        Log("STATE_CHANGE", "Resumed (Armed)", allowed: true);
    }

    public PipeResponse HandlePipeRequest(PipeRequest req)
    {
        string action = req.Action.Trim().ToLowerInvariant();
        try
        {
            switch (action)
            {
                case "ping":
                    return OkData(new { status = "ok" }, "pong");

                case "show_ui":
                    ShowUiRequested?.Invoke();
                    return OkData(new { shown = true });

                case "get_state":
                {
                    var snap = GetSettingsSnapshot();
                    var (cx, cy) = _screen.GetCursorPosition();
                    var (ax, ay) = _input.GetAiCursorPosition();
                    var (vx, vy, vw, vh) = _screen.GetVirtualScreenBounds();
                    var state = new DesktopStateDto(
                        ControlState: snap.State.ToString(),
                        IsElevated: ElevationService.IsCurrentProcessElevated(),
                        SeparateAiCursor: snap.SeparateAiCursor,
                        AllowMouse: snap.AllowMouse,
                        AllowKeyboard: snap.AllowKeyboard,
                        AllowScreenshots: snap.AllowScreenshots,
                        AllowWindowControl: snap.AllowWindowControl,
                        CursorX: cx,
                        CursorY: cy,
                        AiCursorX: ax,
                        AiCursorY: ay,
                        VirtualX: vx,
                        VirtualY: vy,
                        VirtualWidth: vw,
                        VirtualHeight: vh,
                        ForegroundWindow: _screen.GetForegroundWindowInfo(),
                        Monitors: _screen.GetMonitors());
                    return OkData(state);
                }

                case "screenshot":
                {
                    EnsureAllowed("AllowScreenshots", s => s.AllowScreenshots, "SCREENSHOT");
                    string target = GetString(req.Params, "target", "primary");
                    int monitorIndex = GetInt(req.Params, "monitorIndex", 0);
                    int? rx = GetNullableInt(req.Params, "x");
                    int? ry = GetNullableInt(req.Params, "y");
                    int? rw = GetNullableInt(req.Params, "width");
                    int? rh = GetNullableInt(req.Params, "height");
                    bool drawCursor = GetBool(req.Params, "drawCursor", true);
                    bool drawGrid = GetBool(req.Params, "drawGrid", false);

                    var snap = GetSettingsSnapshot();
                    var (ax, ay) = _input.GetAiCursorPosition();
                    var shot = _screen.CaptureScreenshot(
                        target, monitorIndex, rx, ry, rw, rh, drawCursor, drawGrid,
                        overrideCursorX: snap.SeparateAiCursor ? ax : null,
                        overrideCursorY: snap.SeparateAiCursor ? ay : null);
                    Log("SCREENSHOT", $"{target} ({shot.Width}x{shot.Height})", allowed: true);
                    var meta = new
                    {
                        shot.OriginX,
                        shot.OriginY,
                        shot.Width,
                        shot.Height,
                        shot.CursorX,
                        shot.CursorY,
                        shot.Target,
                        shot.SavedPath,
                        ActiveWindow = _screen.GetForegroundWindowInfo()?.Title ?? ""
                    };
                    return new PipeResponse
                    {
                        Ok = true,
                        Data = JsonSerializer.SerializeToElement(meta),
                        ImageBase64 = shot.Base64Png,
                        ImagePath = shot.SavedPath
                    };
                }

                case "mouse_move":
                {
                    EnsureAllowed("AllowMouse", s => s.AllowMouse, "MOUSE_MOVE");
                    int x = GetRequiredInt(req.Params, "x");
                    int y = GetRequiredInt(req.Params, "y");
                    bool smooth = GetBool(req.Params, "smooth", true);
                    int durationMs = GetInt(req.Params, "durationMs", 120);

                    var pos = _input.MoveMouse(x, y, smooth, durationMs);
                    Log("MOUSE_MOVE", $"-> ({pos.X}, {pos.Y})", allowed: true);
                    return OkData(new { x = pos.X, y = pos.Y });
                }

                case "mouse_click":
                {
                    EnsureAllowed("AllowMouse", s => s.AllowMouse, "MOUSE_CLICK");
                    int? x = GetNullableInt(req.Params, "x");
                    int? y = GetNullableInt(req.Params, "y");
                    string button = GetString(req.Params, "button", "left");
                    int clicks = GetInt(req.Params, "clicks", 1);
                    bool smooth = GetBool(req.Params, "smooth", true);
                    string[] modifiers = GetStringArray(req.Params, "modifiers");

                    var pos = _input.MouseClick(x, y, button, clicks, modifiers, smooth);
                    string modText = modifiers.Length > 0 ? $" [{string.Join("+", modifiers)}]" : "";
                    Log("MOUSE_CLICK", $"{button} x{clicks}{modText} at ({pos.X}, {pos.Y})", allowed: true);
                    return OkData(new { x = pos.X, y = pos.Y, button, clicks });
                }

                case "mouse_down":
                case "mouse_up":
                {
                    EnsureAllowed("AllowMouse", s => s.AllowMouse, action.ToUpperInvariant());
                    bool down = action == "mouse_down";
                    string button = GetString(req.Params, "button", "left");
                    int? x = GetNullableInt(req.Params, "x");
                    int? y = GetNullableInt(req.Params, "y");
                    _input.MouseButtonAction(button, down, x, y);
                    var pos = _screen.GetCursorPosition();
                    Log(action.ToUpperInvariant(), $"{button} at ({pos.X}, {pos.Y})", allowed: true);
                    return OkData(new { x = pos.X, y = pos.Y, button, down });
                }

                case "mouse_drag":
                {
                    EnsureAllowed("AllowMouse", s => s.AllowMouse, "MOUSE_DRAG");
                    int fromX = GetRequiredInt(req.Params, "fromX");
                    int fromY = GetRequiredInt(req.Params, "fromY");
                    int toX = GetRequiredInt(req.Params, "toX");
                    int toY = GetRequiredInt(req.Params, "toY");
                    string button = GetString(req.Params, "button", "left");
                    int durationMs = GetInt(req.Params, "durationMs", 260);

                    var pos = _input.MouseDrag(fromX, fromY, toX, toY, button, durationMs);
                    Log("MOUSE_DRAG", $"({fromX},{fromY}) -> ({toX},{toY}) [{button}]", allowed: true);
                    return OkData(new { x = pos.X, y = pos.Y });
                }

                case "mouse_scroll":
                {
                    EnsureAllowed("AllowMouse", s => s.AllowMouse, "MOUSE_SCROLL");
                    int deltaY = GetInt(req.Params, "deltaY", 0);
                    int deltaX = GetInt(req.Params, "deltaX", 0);
                    int? x = GetNullableInt(req.Params, "x");
                    int? y = GetNullableInt(req.Params, "y");

                    var pos = _input.MouseScroll(deltaY, deltaX, x, y);
                    Log("MOUSE_SCROLL", $"dy={deltaY}, dx={deltaX} at ({pos.X}, {pos.Y})", allowed: true);
                    return OkData(new { x = pos.X, y = pos.Y, deltaY, deltaX });
                }

                case "type_text":
                {
                    EnsureAllowed("AllowKeyboard", s => s.AllowKeyboard, "TYPE_TEXT");
                    string text = GetRequiredString(req.Params, "text");
                    int delayMs = GetInt(req.Params, "delayMs", 0);
                    bool pressEnter = GetBool(req.Params, "pressEnter", false);

                    int typed = _input.TypeText(text, delayMs, pressEnter);
                    string preview = text.Length > 28 ? text[..28] + "..." : text;
                    preview = preview.Replace("\r", "\\r").Replace("\n", "\\n");
                    Log("TYPE_TEXT", $"{typed} chars (\"{preview}\")", allowed: true);
                    return OkData(new { typedCount = typed, pressEnter });
                }

                case "key_press":
                {
                    EnsureAllowed("AllowKeyboard", s => s.AllowKeyboard, "KEY_PRESS");
                    string key = GetRequiredString(req.Params, "key");
                    string keyAction = GetString(req.Params, "action", "tap");
                    int repeat = GetInt(req.Params, "repeat", 1);

                    _input.KeyPress(key, keyAction, repeat);
                    Log("KEY_PRESS", $"{key} ({keyAction} x{repeat})", allowed: true);
                    return OkData(new { key, action = keyAction, repeat });
                }

                case "hotkey":
                {
                    EnsureAllowed("AllowKeyboard", s => s.AllowKeyboard, "HOTKEY");
                    string[] keys = GetStringArray(req.Params, "keys");
                    _input.Hotkey(keys);
                    Log("HOTKEY", string.Join(" + ", keys), allowed: true);
                    return OkData(new { keys });
                }

                case "list_windows":
                {
                    EnsureAllowed("AllowWindowControl", s => s.AllowWindowControl, "LIST_WINDOWS");
                    bool includeMinimized = GetBool(req.Params, "includeMinimized", true);
                    var windows = _screen.ListWindows(includeMinimized);
                    Log("LIST_WINDOWS", $"{windows.Count} windows", allowed: true);
                    return OkData(new { windows });
                }

                case "focus_window":
                {
                    EnsureAllowed("AllowWindowControl", s => s.AllowWindowControl, "FOCUS_WINDOW");
                    long? hwnd = GetNullableLong(req.Params, "hwnd");
                    string? titleContains = GetNullableString(req.Params, "titleContains");
                    string? processName = GetNullableString(req.Params, "processName");

                    var result = _screen.FocusWindow(hwnd, titleContains, processName);
                    if (!result.Succeeded)
                    {
                        Log("FOCUS_WINDOW", $"Not foreground ({result.Window.ProcessName}): {result.Warning}", allowed: false);
                        return new PipeResponse
                        {
                            Ok = false,
                            Error = result.Warning ?? "Window did not become foreground.",
                            Data = JsonSerializer.SerializeToElement(result)
                        };
                    }

                    Log("FOCUS_WINDOW", $"{result.Window.ProcessName}: {result.Window.Title}", allowed: true);
                    return OkData(result);
                }

                case "wait":
                {
                    int ms = Math.Clamp(GetInt(req.Params, "ms", 500), 10, 10000);
                    Thread.Sleep(ms);
                    Log("WAIT", $"{ms} ms", allowed: true);
                    return OkData(new { waitedMs = ms });
                }

                default:
                    return new PipeResponse { Ok = false, Error = $"Unknown action '{req.Action}'." };
            }
        }
        catch (Exception ex)
        {
            Log(action.ToUpperInvariant(), ex.Message, allowed: false);
            return new PipeResponse { Ok = false, Error = ex.Message };
        }
    }

    private void EnsureAllowed(string permissionName, Func<SafetySettings, bool> check, string actionLabel)
    {
        SafetySettings snap;
        lock (_lock)
        {
            snap = GetSettingsSnapshot();
        }

        if (snap.State != ControlState.Armed)
        {
            Log(actionLabel, $"Blocked ({snap.State})", allowed: false);
            throw new InvalidOperationException(
                $"AntiPilot is currently {snap.State} by the user. Ask the user to click Resume in the AntiPilot window or tray icon.");
        }

        if (!check(snap))
        {
            Log(actionLabel, $"Blocked ({permissionName} disabled)", allowed: false);
            throw new InvalidOperationException(
                $"Action '{actionLabel}' is disabled by the user ({permissionName} is unchecked in AntiPilot).");
        }
    }

    private void Log(string action, string detail, bool allowed)
    {
        ActionLogged?.Invoke(new ActionLogEntry(DateTime.Now, action, detail, allowed));
    }

    private static PipeResponse OkData(object data, string? message = null) => new()
    {
        Ok = true,
        Message = message,
        Data = JsonSerializer.SerializeToElement(data)
    };

    private static string GetString(JsonElement obj, string prop, string defaultValue)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? defaultValue
            : defaultValue;

    private static string? GetNullableString(JsonElement obj, string prop)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static string GetRequiredString(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? "";
        throw new ArgumentException($"Missing required string parameter '{prop}'.");
    }

    private static int GetInt(JsonElement obj, string prop, int defaultValue)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)
            ? v
            : defaultValue;

    private static int GetRequiredInt(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
            return v;
        throw new ArgumentException($"Missing required integer parameter '{prop}'.");
    }

    private static int? GetNullableInt(JsonElement obj, string prop)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)
            ? v
            : null;

    private static long? GetNullableLong(JsonElement obj, string prop)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)
            ? v
            : null;

    private static bool GetBool(JsonElement obj, string prop, bool defaultValue)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el))
        {
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
        }
        return defaultValue;
    }

    private static string[] GetStringArray(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            return el.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString() ?? "")
                .Where(s => !string.IsNullOrEmpty(s))
                .ToArray();
        }
        return Array.Empty<string>();
    }
}
