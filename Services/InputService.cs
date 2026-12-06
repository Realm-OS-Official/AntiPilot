using System.Runtime.InteropServices;
using AntiPilot.Native;

namespace AntiPilot.Services;

public sealed class InputService
{
    private readonly ScreenService _screen;
    private readonly Func<bool>? _shouldAbort;
    private readonly Func<bool>? _isSeparateCursor;
    private readonly Action<int, int, string>? _onVisualClick;
    private readonly Action<int, int>? _onAiCursorMoved;

    private int _aiCursorX;
    private int _aiCursorY;

    private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Modifiers
        ["ctrl"] = 0x11, ["control"] = 0x11, ["lctrl"] = 0xA2, ["rctrl"] = 0xA3,
        ["shift"] = 0x10, ["lshift"] = 0xA0, ["rshift"] = 0xA1,
        ["alt"] = 0x12, ["menu"] = 0x12, ["lalt"] = 0xA4, ["ralt"] = 0xA5,
        ["win"] = 0x5B, ["lwin"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B, ["rwin"] = 0x5C,

        // Navigation / Editing
        ["enter"] = 0x0D, ["return"] = 0x0D,
        ["tab"] = 0x09,
        ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["space"] = 0x20, ["spacebar"] = 0x20,
        ["backspace"] = 0x08, ["bs"] = 0x08,
        ["delete"] = 0x2E, ["del"] = 0x2E,
        ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24,
        ["end"] = 0x23,
        ["pageup"] = 0x21, ["pgup"] = 0x21, ["prior"] = 0x21,
        ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["next"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91,
        ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["snapshot"] = 0x2C,
        ["pause"] = 0x13, ["apps"] = 0x5D, ["contextmenu"] = 0x5D,

        // Function keys
        ["f1"] = 0x70, ["f2"] = 0x71, ["f3"] = 0x72, ["f4"] = 0x73,
        ["f5"] = 0x74, ["f6"] = 0x75, ["f7"] = 0x76, ["f8"] = 0x77,
        ["f9"] = 0x78, ["f10"] = 0x79, ["f11"] = 0x7A, ["f12"] = 0x7B,
        ["f13"] = 0x7C, ["f14"] = 0x7D, ["f15"] = 0x7E, ["f16"] = 0x7F,
        ["f17"] = 0x80, ["f18"] = 0x81, ["f19"] = 0x82, ["f20"] = 0x83,
        ["f21"] = 0x84, ["f22"] = 0x85, ["f23"] = 0x86, ["f24"] = 0x87,

        // Punctuation / OEM
        ["minus"] = 0xBD, ["-"] = 0xBD, ["_"] = 0xBD,
        ["equal"] = 0xBB, ["="] = 0xBB, ["plus"] = 0xBB, ["+"] = 0xBB,
        ["["] = 0xDB, ["lbracket"] = 0xDB,
        ["]"] = 0xDD, ["rbracket"] = 0xDD,
        ["\\"] = 0xDC, ["backslash"] = 0xDC,
        [";"] = 0xBA, ["semicolon"] = 0xBA,
        ["'"] = 0xDE, ["quote"] = 0xDE,
        [","] = 0xBC, ["comma"] = 0xBC,
        ["."] = 0xBE, ["period"] = 0xBE,
        ["/"] = 0xBF, ["slash"] = 0xBF,
        ["`"] = 0xC0, ["grave"] = 0xC0, ["tilde"] = 0xC0,

        // Media
        ["volumemute"] = 0xAD, ["mute"] = 0xAD,
        ["volumedown"] = 0xAE,
        ["volumeup"] = 0xAF,
        ["medianext"] = 0xB0,
        ["mediaprev"] = 0xB1,
        ["mediastop"] = 0xB2,
        ["mediaplaypause"] = 0xB3, ["playpause"] = 0xB3,

        // Numpad
        ["num0"] = 0x60, ["num1"] = 0x61, ["num2"] = 0x62, ["num3"] = 0x63,
        ["num4"] = 0x64, ["num5"] = 0x65, ["num6"] = 0x66, ["num7"] = 0x67,
        ["num8"] = 0x68, ["num9"] = 0x69,
        ["nummul"] = 0x6A, ["numadd"] = 0x6B, ["numsub"] = 0x6D, ["numdec"] = 0x6E, ["numdiv"] = 0x6F
    };

    private static readonly HashSet<ushort> ExtendedKeys = new()
    {
        0xA3, // VK_RCONTROL
        0xA5, // VK_RMENU
        0x5B, // VK_LWIN
        0x5C, // VK_RWIN
        0x5D, // VK_APPS
        0x2D, // VK_INSERT
        0x2E, // VK_DELETE
        0x24, // VK_HOME
        0x23, // VK_END
        0x21, // VK_PRIOR
        0x22, // VK_NEXT
        0x25, // VK_LEFT
        0x26, // VK_UP
        0x27, // VK_RIGHT
        0x28, // VK_DOWN
        0x2C, // VK_SNAPSHOT
        0x90, // VK_NUMLOCK
        0x6F  // VK_DIVIDE
    };

    public InputService(
        ScreenService screen,
        Func<bool>? shouldAbort = null,
        Func<bool>? isSeparateCursor = null,
        Action<int, int, string>? onVisualClick = null,
        Action<int, int>? onAiCursorMoved = null)
    {
        _screen = screen;
        _shouldAbort = shouldAbort;
        _isSeparateCursor = isSeparateCursor;
        _onVisualClick = onVisualClick;
        _onAiCursorMoved = onAiCursorMoved;

        var (_, _, vw, vh) = _screen.GetVirtualScreenBounds();
        _aiCursorX = Math.Max(0, vw / 2);
        _aiCursorY = Math.Max(0, vh / 2);
    }

    public (int X, int Y) GetAiCursorPosition() => (_aiCursorX, _aiCursorY);

    public (int X, int Y) MoveMouse(int targetX, int targetY, bool smooth = true, int durationMs = 120)
    {
        EnsureForegroundNotBlockedByUipi();

        var (vx, vy, vw, vh) = _screen.GetVirtualScreenBounds();
        int clampedX = Math.Clamp(targetX, vx, vx + vw - 1);
        int clampedY = Math.Clamp(targetY, vy, vy + vh - 1);

        if (_isSeparateCursor?.Invoke() == true)
        {
            AnimateAiCursorOverlay(clampedX, clampedY, smooth, durationMs);
            return (_aiCursorX, _aiCursorY);
        }

        return MoveSystemCursorInternal(clampedX, clampedY, vx, vy, vw, vh, smooth, durationMs, updateAiOverlay: false);
    }

    public (int X, int Y) MouseClick(
        int? x = null,
        int? y = null,
        string button = "left",
        int clicks = 1,
        string[]? modifiers = null,
        bool smooth = true)
    {
        if (clicks < 1 || clicks > 3)
            throw new ArgumentOutOfRangeException(nameof(clicks), "clicks must be between 1 and 3.");

        EnsureForegroundNotBlockedByUipi();

        bool separate = _isSeparateCursor?.Invoke() == true;
        var (vx, vy, vw, vh) = _screen.GetVirtualScreenBounds();
        int targetX = Math.Clamp(x ?? (separate ? _aiCursorX : _screen.GetCursorPosition().X), vx, vx + vw - 1);
        int targetY = Math.Clamp(y ?? (separate ? _aiCursorY : _screen.GetCursorPosition().Y), vy, vy + vh - 1);

        if (separate)
        {
            if (x.HasValue && y.HasValue)
            {
                AnimateAiCursorOverlay(targetX, targetY, smooth, smooth ? 110 : 0);
            }
            WaitIfUserHoldingMouseButton();
        }
        else if (x.HasValue && y.HasValue)
        {
            MoveSystemCursorInternal(targetX, targetY, vx, vy, vw, vh, smooth, smooth ? 110 : 0, updateAiOverlay: false);
            Thread.Sleep(20);
        }

        var userPos = _screen.GetCursorPosition();
        var (downFlag, upFlag, mouseData) = ResolveButtonFlags(button);
        var modVks = (modifiers ?? Array.Empty<string>()).Select(ResolveVirtualKey).ToArray();

        try
        {
            if (separate)
            {
                SetCursorExact(targetX, targetY, vx, vy, vw, vh);
                VerifyCursorReachedTarget(targetX, targetY);
                Thread.Sleep(12);
            }

            foreach (var vk in modVks)
            {
                SendVirtualKey(vk, keyUp: false);
                Thread.Sleep(10);
            }

            for (int i = 0; i < clicks; i++)
            {
                ThrowIfAborted();
                SendMouseButton(downFlag, mouseData);
                Thread.Sleep(28);
                SendMouseButton(upFlag, mouseData);
                if (i < clicks - 1)
                {
                    Thread.Sleep(65);
                }
            }

            _onVisualClick?.Invoke(targetX, targetY, button);
        }
        finally
        {
            for (int i = modVks.Length - 1; i >= 0; i--)
            {
                SendVirtualKey(modVks[i], keyUp: true);
            }

            if (separate)
            {
                SetCursorExact(userPos.X, userPos.Y, vx, vy, vw, vh);
            }
        }

        return separate ? (_aiCursorX, _aiCursorY) : _screen.GetCursorPosition();
    }

    public void MouseButtonAction(string button, bool down, int? x = null, int? y = null)
    {
        EnsureForegroundNotBlockedByUipi();
        bool separate = _isSeparateCursor?.Invoke() == true;
        var (vx, vy, vw, vh) = _screen.GetVirtualScreenBounds();

        if (x.HasValue && y.HasValue)
        {
            int tx = Math.Clamp(x.Value, vx, vx + vw - 1);
            int ty = Math.Clamp(y.Value, vy, vy + vh - 1);
            if (separate)
            {
                AnimateAiCursorOverlay(tx, ty, smooth: true, durationMs: 90);
                SetCursorExact(tx, ty, vx, vy, vw, vh);
                VerifyCursorReachedTarget(tx, ty);
            }
            else
            {
                MoveSystemCursorInternal(tx, ty, vx, vy, vw, vh, smooth: true, durationMs: 90, updateAiOverlay: false);
            }
        }
        else if (separate)
        {
            SetCursorExact(_aiCursorX, _aiCursorY, vx, vy, vw, vh);
        }

        var (downFlag, upFlag, mouseData) = ResolveButtonFlags(button);
        SendMouseButton(down ? downFlag : upFlag, mouseData);
    }

    public (int X, int Y) MouseDrag(
        int fromX,
        int fromY,
        int toX,
        int toY,
        string button = "left",
        int durationMs = 260)
    {
        EnsureForegroundNotBlockedByUipi();
        bool separate = _isSeparateCursor?.Invoke() == true;
        var (vx, vy, vw, vh) = _screen.GetVirtualScreenBounds();

        int cFromX = Math.Clamp(fromX, vx, vx + vw - 1);
        int cFromY = Math.Clamp(fromY, vy, vy + vh - 1);
        int cToX = Math.Clamp(toX, vx, vx + vw - 1);
        int cToY = Math.Clamp(toY, vy, vy + vh - 1);

        if (separate)
        {
            AnimateAiCursorOverlay(cFromX, cFromY, smooth: true, durationMs: 90);
            WaitIfUserHoldingMouseButton();
        }

        var userPos = _screen.GetCursorPosition();
        var (downFlag, upFlag, mouseData) = ResolveButtonFlags(button);

        try
        {
            if (separate)
            {
                SetCursorExact(cFromX, cFromY, vx, vy, vw, vh);
                VerifyCursorReachedTarget(cFromX, cFromY);
            }
            else
            {
                MoveSystemCursorInternal(cFromX, cFromY, vx, vy, vw, vh, smooth: true, durationMs: 100, updateAiOverlay: false);
            }

            Thread.Sleep(35);
            SendMouseButton(downFlag, mouseData);
            try
            {
                Thread.Sleep(45);
                MoveSystemCursorInternal(cToX, cToY, vx, vy, vw, vh, smooth: true, durationMs: Math.Clamp(durationMs, 60, 2500), updateAiOverlay: separate);
                Thread.Sleep(45);
            }
            finally
            {
                SendMouseButton(upFlag, mouseData);
            }

            _onVisualClick?.Invoke(cToX, cToY, button);
        }
        finally
        {
            if (separate)
            {
                SetCursorExact(userPos.X, userPos.Y, vx, vy, vw, vh);
            }
        }

        return separate ? (_aiCursorX, _aiCursorY) : _screen.GetCursorPosition();
    }

    public (int X, int Y) MouseScroll(int deltaY = 0, int deltaX = 0, int? x = null, int? y = null)
    {
        EnsureForegroundNotBlockedByUipi();
        bool separate = _isSeparateCursor?.Invoke() == true;
        var (vx, vy, vw, vh) = _screen.GetVirtualScreenBounds();
        int targetX = Math.Clamp(x ?? (separate ? _aiCursorX : _screen.GetCursorPosition().X), vx, vx + vw - 1);
        int targetY = Math.Clamp(y ?? (separate ? _aiCursorY : _screen.GetCursorPosition().Y), vy, vy + vh - 1);

        if (separate)
        {
            if (x.HasValue && y.HasValue)
            {
                AnimateAiCursorOverlay(targetX, targetY, smooth: true, durationMs: 90);
            }
            WaitIfUserHoldingMouseButton();
        }
        else if (x.HasValue && y.HasValue)
        {
            MoveSystemCursorInternal(targetX, targetY, vx, vy, vw, vh, smooth: true, durationMs: 90, updateAiOverlay: false);
            Thread.Sleep(20);
        }

        var userPos = _screen.GetCursorPosition();
        try
        {
            if (separate)
            {
                SetCursorExact(targetX, targetY, vx, vy, vw, vh);
                VerifyCursorReachedTarget(targetX, targetY);
                Thread.Sleep(12);
            }

            if (deltaY != 0)
            {
                var input = new Win32.INPUT
                {
                    type = Win32.INPUT_MOUSE,
                    U = new Win32.InputUnion
                    {
                        mi = new Win32.MOUSEINPUT
                        {
                            dwFlags = Win32.MOUSEEVENTF_WHEEL,
                            mouseData = unchecked((uint)(deltaY * 120))
                        }
                    }
                };
                SendSingleInput(input);
            }

            if (deltaX != 0)
            {
                var input = new Win32.INPUT
                {
                    type = Win32.INPUT_MOUSE,
                    U = new Win32.InputUnion
                    {
                        mi = new Win32.MOUSEINPUT
                        {
                            dwFlags = Win32.MOUSEEVENTF_HWHEEL,
                            mouseData = unchecked((uint)(deltaX * 120))
                        }
                    }
                };
                SendSingleInput(input);
            }
        }
        finally
        {
            if (separate)
            {
                SetCursorExact(userPos.X, userPos.Y, vx, vy, vw, vh);
            }
        }

        return separate ? (_aiCursorX, _aiCursorY) : _screen.GetCursorPosition();
    }

    private void AnimateAiCursorOverlay(int targetX, int targetY, bool smooth, int durationMs)
    {
        if (!smooth || durationMs <= 0 || (Math.Abs(_aiCursorX - targetX) <= 2 && Math.Abs(_aiCursorY - targetY) <= 2))
        {
            _aiCursorX = targetX;
            _aiCursorY = targetY;
            _onAiCursorMoved?.Invoke(_aiCursorX, _aiCursorY);
            return;
        }

        int startX = _aiCursorX;
        int startY = _aiCursorY;
        int steps = Math.Clamp(durationMs / 14, 3, 30);
        int stepDelay = Math.Max(4, durationMs / steps);

        for (int i = 1; i <= steps; i++)
        {
            ThrowIfAborted();
            double t = (double)i / steps;
            double eased = t * t * (3 - 2 * t);
            _aiCursorX = (int)Math.Round(startX + (targetX - startX) * eased);
            _aiCursorY = (int)Math.Round(startY + (targetY - startY) * eased);
            _onAiCursorMoved?.Invoke(_aiCursorX, _aiCursorY);
            if (i < steps) Thread.Sleep(stepDelay);
        }
    }

    private (int X, int Y) MoveSystemCursorInternal(
        int clampedX, int clampedY, int vx, int vy, int vw, int vh,
        bool smooth, int durationMs, bool updateAiOverlay)
    {
        if (!smooth || durationMs <= 0)
        {
            SetCursorExact(clampedX, clampedY, vx, vy, vw, vh);
            if (updateAiOverlay)
            {
                _aiCursorX = clampedX;
                _aiCursorY = clampedY;
                _onAiCursorMoved?.Invoke(_aiCursorX, _aiCursorY);
            }
            return VerifyCursorReachedTarget(clampedX, clampedY);
        }

        var (startX, startY) = _screen.GetCursorPosition();
        int steps = Math.Clamp(durationMs / 12, 3, 40);
        int stepDelay = Math.Max(4, durationMs / steps);

        for (int i = 1; i <= steps; i++)
        {
            ThrowIfAborted();
            double t = (double)i / steps;
            double eased = t * t * (3 - 2 * t);
            int nx = (int)Math.Round(startX + (clampedX - startX) * eased);
            int ny = (int)Math.Round(startY + (clampedY - startY) * eased);
            SetCursorExact(nx, ny, vx, vy, vw, vh);
            if (updateAiOverlay)
            {
                _aiCursorX = nx;
                _aiCursorY = ny;
                _onAiCursorMoved?.Invoke(_aiCursorX, _aiCursorY);
            }
            if (i < steps)
            {
                Thread.Sleep(stepDelay);
            }
        }

        return VerifyCursorReachedTarget(clampedX, clampedY);
    }

    private void WaitIfUserHoldingMouseButton()
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(400);
        while (IsUserMouseButtonHeld())
        {
            ThrowIfAborted();
            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException(
                    "User is actively holding a mouse button; skipped AI click so your drag or selection is not interrupted.");
            }
            Thread.Sleep(25);
        }
    }

    private static bool IsUserMouseButtonHeld()
    {
        return (Win32.GetAsyncKeyState(Win32.VK_LBUTTON) & 0x8000) != 0
            || (Win32.GetAsyncKeyState(Win32.VK_RBUTTON) & 0x8000) != 0;
    }

    public int TypeText(string text, int delayMs = 0, bool pressEnter = false)
    {
        EnsureForegroundNotBlockedByUipi();
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            ThrowIfAborted();
            char ch = text[i];

            if (ch == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                TapVirtualKey(0x0D);
                count++;
            }
            else if (ch == '\n')
            {
                TapVirtualKey(0x0D);
                count++;
            }
            else if (ch == '\t')
            {
                TapVirtualKey(0x09);
                count++;
            }
            else
            {
                SendUnicodeChar(ch);
                count++;
            }

            if (delayMs > 0)
            {
                Thread.Sleep(Math.Clamp(delayMs, 0, 200));
            }
        }

        if (pressEnter)
        {
            Thread.Sleep(15);
            TapVirtualKey(0x0D);
            count++;
        }

        return count;
    }

    public void KeyPress(string key, string action = "tap", int repeat = 1)
    {
        EnsureForegroundNotBlockedByUipi();
        ushort vk = ResolveVirtualKey(key);
        int clampedRepeat = Math.Clamp(repeat, 1, 50);

        switch (action.ToLowerInvariant())
        {
            case "tap":
                for (int i = 0; i < clampedRepeat; i++)
                {
                    ThrowIfAborted();
                    TapVirtualKey(vk);
                    if (i < clampedRepeat - 1) Thread.Sleep(35);
                }
                break;
            case "down":
                SendVirtualKey(vk, keyUp: false);
                break;
            case "up":
                SendVirtualKey(vk, keyUp: true);
                break;
            default:
                throw new ArgumentException($"Unknown key action '{action}'. Use tap, down, or up.");
        }
    }

    public void Hotkey(string[] keys)
    {
        if (keys is null || keys.Length == 0)
            throw new ArgumentException("At least one key must be provided.");

        EnsureForegroundNotBlockedByUipi();
        var vks = keys.Select(ResolveVirtualKey).ToArray();
        if (vks.Length == 1)
        {
            TapVirtualKey(vks[0]);
            return;
        }

        int holdCount = vks.Length - 1;
        try
        {
            for (int i = 0; i < holdCount; i++)
            {
                ThrowIfAborted();
                SendVirtualKey(vks[i], keyUp: false);
                Thread.Sleep(15);
            }

            Thread.Sleep(15);
            TapVirtualKey(vks[^1]);
            Thread.Sleep(15);
        }
        finally
        {
            for (int i = holdCount - 1; i >= 0; i--)
            {
                SendVirtualKey(vks[i], keyUp: true);
                Thread.Sleep(10);
            }
        }
    }

    public void ReleaseCommonModifiersAndButtons()
    {
        ushort[] modifiers = { 0x10, 0xA0, 0xA1, 0x11, 0xA2, 0xA3, 0x12, 0xA4, 0xA5, 0x5B, 0x5C };
        foreach (var vk in modifiers)
        {
            SendVirtualKey(vk, keyUp: true);
        }
        SendMouseButton(Win32.MOUSEEVENTF_LEFTUP, 0);
        SendMouseButton(Win32.MOUSEEVENTF_RIGHTUP, 0);
        SendMouseButton(Win32.MOUSEEVENTF_MIDDLEUP, 0);
    }

    private void EnsureForegroundNotBlockedByUipi()
    {
        var fg = _screen.GetForegroundWindowInfo();
        if (fg is not null && ElevationService.IsTargetBlockedByUipi(fg.ProcessId, out _))
        {
            throw new InvalidOperationException(
                $"Blocked by Windows UIPI: foreground window '{fg.Title}' ({fg.ProcessName}.exe, PID {fg.ProcessId}) is elevated (Administrator), while AntiPilot is running non-elevated. Click 'Restart as Admin' in AntiPilot (or focus a non-elevated window first).");
        }
    }

    private (int X, int Y) VerifyCursorReachedTarget(int expectedX, int expectedY)
    {
        var actual = _screen.GetCursorPosition();
        if (Math.Abs(actual.X - expectedX) > 2 || Math.Abs(actual.Y - expectedY) > 2)
        {
            EnsureForegroundNotBlockedByUipi();
            var fg = _screen.GetForegroundWindowInfo();
            string fgDesc = fg is not null
                ? $"'{fg.Title}' ({fg.ProcessName}.exe, elevated={fg.IsElevated?.ToString() ?? "unknown"})"
                : "unknown";
            throw new InvalidOperationException(
                $"Cursor did not move to requested ({expectedX}, {expectedY}); actual cursor remained at ({actual.X}, {actual.Y}). Windows UIPI, a cursor clip, or foreground window {fgDesc} blocked cursor movement.");
        }
        return actual;
    }

    private void ThrowIfAborted()
    {
        if (_shouldAbort?.Invoke() == true)
        {
            throw new OperationCanceledException("AntiPilot paused or emergency stopped by user.");
        }
    }

    private static void SetCursorExact(int x, int y, int vx, int vy, int vw, int vh)
    {
        Win32.SetCursorPos(x, y);

        int normX = (int)Math.Clamp(((x - vx + 0.5) * 65536.0) / Math.Max(1, vw), 0, 65535);
        int normY = (int)Math.Clamp(((y - vy + 0.5) * 65536.0) / Math.Max(1, vh), 0, 65535);

        var input = new Win32.INPUT
        {
            type = Win32.INPUT_MOUSE,
            U = new Win32.InputUnion
            {
                mi = new Win32.MOUSEINPUT
                {
                    dx = normX,
                    dy = normY,
                    dwFlags = Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK
                }
            }
        };
        SendSingleInput(input);
    }

    private static (uint Down, uint Up, uint MouseData) ResolveButtonFlags(string button)
    {
        return button.ToLowerInvariant() switch
        {
            "left" => (Win32.MOUSEEVENTF_LEFTDOWN, Win32.MOUSEEVENTF_LEFTUP, 0),
            "right" => (Win32.MOUSEEVENTF_RIGHTDOWN, Win32.MOUSEEVENTF_RIGHTUP, 0),
            "middle" => (Win32.MOUSEEVENTF_MIDDLEDOWN, Win32.MOUSEEVENTF_MIDDLEUP, 0),
            "x1" or "back" => (Win32.MOUSEEVENTF_XDOWN, Win32.MOUSEEVENTF_XUP, 1),
            "x2" or "forward" => (Win32.MOUSEEVENTF_XDOWN, Win32.MOUSEEVENTF_XUP, 2),
            _ => throw new ArgumentException($"Unknown mouse button '{button}'. Use left, right, middle, x1, or x2.")
        };
    }

    private static void SendMouseButton(uint flag, uint mouseData)
    {
        var input = new Win32.INPUT
        {
            type = Win32.INPUT_MOUSE,
            U = new Win32.InputUnion
            {
                mi = new Win32.MOUSEINPUT
                {
                    dwFlags = flag,
                    mouseData = mouseData
                }
            }
        };
        SendSingleInput(input);
    }

    private static void SendUnicodeChar(char ch)
    {
        var inputs = new Win32.INPUT[2];
        inputs[0] = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = Win32.KEYEVENTF_UNICODE
                }
            }
        };
        inputs[1] = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = ch,
                    dwFlags = Win32.KEYEVENTF_UNICODE | Win32.KEYEVENTF_KEYUP
                }
            }
        };

        uint sent = Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32.INPUT>());
        if (sent == 0)
        {
            throw new InvalidOperationException($"SendInput failed with Win32 error {Marshal.GetLastWin32Error()}.");
        }
    }

    private static void TapVirtualKey(ushort vk)
    {
        SendVirtualKey(vk, keyUp: false);
        Thread.Sleep(15);
        SendVirtualKey(vk, keyUp: true);
    }

    private static void SendVirtualKey(ushort vk, bool keyUp)
    {
        uint flags = keyUp ? Win32.KEYEVENTF_KEYUP : 0;
        if (ExtendedKeys.Contains(vk))
        {
            flags |= Win32.KEYEVENTF_EXTENDEDKEY;
        }

        ushort scan = (ushort)Win32.MapVirtualKey(vk, Win32.MAPVK_VK_TO_VSC);
        var input = new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            U = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags
                }
            }
        };
        SendSingleInput(input);
    }

    private static void SendSingleInput(Win32.INPUT input)
    {
        var arr = new[] { input };
        uint sent = Win32.SendInput(1, arr, Marshal.SizeOf<Win32.INPUT>());
        if (sent == 0)
        {
            throw new InvalidOperationException($"SendInput failed with Win32 error {Marshal.GetLastWin32Error()}.");
        }
    }

    public static ushort ResolveVirtualKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Key name cannot be empty.");

        string trimmed = key.Trim();
        if (KeyMap.TryGetValue(trimmed, out ushort mapped))
            return mapped;

        if (trimmed.Length == 1)
        {
            char c = char.ToUpperInvariant(trimmed[0]);
            if (c is >= 'A' and <= 'Z')
                return c;
            if (c is >= '0' and <= '9')
                return c;

            short vkScan = Win32.VkKeyScanW(trimmed[0]);
            if (vkScan != -1)
                return (ushort)(vkScan & 0xFF);
        }

        throw new ArgumentException($"Unknown key '{key}'.");
    }
}
