using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AntiPilot.Models;
using AntiPilot.Native;

namespace AntiPilot.Services;

public sealed class ScreenService
{
    private readonly string _screenshotDir;

    public ScreenService()
    {
        _screenshotDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AntiPilot",
            "screenshots");
        Directory.CreateDirectory(_screenshotDir);
    }

    public List<MonitorInfoDto> GetMonitors()
    {
        var result = new List<MonitorInfoDto>();
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var pt = new Win32.POINT
            {
                X = s.Bounds.Left + Math.Max(1, s.Bounds.Width / 2),
                Y = s.Bounds.Top + Math.Max(1, s.Bounds.Height / 2)
            };
            double scale = 1.0;
            try
            {
                IntPtr hMon = Win32.MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (hMon != IntPtr.Zero &&
                    Win32.GetDpiForMonitor(hMon, Win32.MonitorDpiType.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 &&
                    dpiX > 0)
                {
                    scale = Math.Round(dpiX / 96.0, 2);
                }
            }
            catch
            {
                // Fallback to 1.0 if shcore is unavailable.
            }

            result.Add(new MonitorInfoDto(
                Index: i,
                DeviceName: s.DeviceName,
                IsPrimary: s.Primary,
                X: s.Bounds.X,
                Y: s.Bounds.Y,
                Width: s.Bounds.Width,
                Height: s.Bounds.Height,
                ScaleFactor: scale));
        }

        return result;
    }

    public (int X, int Y) GetCursorPosition()
    {
        if (Win32.GetCursorPos(out var pt))
        {
            return (pt.X, pt.Y);
        }
        var p = Cursor.Position;
        return (p.X, p.Y);
    }

    public (int X, int Y, int Width, int Height) GetVirtualScreenBounds()
    {
        int x = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int y = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int w = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
        int h = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
        {
            var bounds = SystemInformation.VirtualScreen;
            return (bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }
        return (x, y, w, h);
    }

    public List<WindowInfoDto> ListWindows(bool includeMinimized = true)
    {
        var list = new List<WindowInfoDto>();
        IntPtr fg = Win32.GetForegroundWindow();

        Win32.EnumWindows((hWnd, _) =>
        {
            if (!Win32.IsWindowVisible(hWnd))
                return true;

            if (Win32.DwmGetWindowAttribute(hWnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            int len = Win32.GetWindowTextLengthW(hWnd);
            if (len <= 0)
                return true;

            var sb = new StringBuilder(len + 1);
            Win32.GetWindowTextW(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title) || title == "Program Manager")
                return true;

            bool isMinimized = Win32.IsIconic(hWnd);
            if (!includeMinimized && isMinimized)
                return true;

            var rect = GetWindowBounds(hWnd);
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (!isMinimized && (width <= 1 || height <= 1))
                return true;

            Win32.GetWindowThreadProcessId(hWnd, out uint pid);
            string procName = "";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                procName = "unknown";
            }

            var priv = ElevationService.GetProcessPrivilegeInfo((int)pid);
            list.Add(new WindowInfoDto(
                Hwnd: hWnd.ToInt64(),
                Title: title,
                ProcessName: procName,
                ProcessId: (int)pid,
                X: rect.Left,
                Y: rect.Top,
                Width: width,
                Height: height,
                IsMinimized: isMinimized,
                IsMaximized: Win32.IsZoomed(hWnd),
                IsForeground: hWnd == fg,
                IsElevated: priv.IsElevated));

            return true;
        }, IntPtr.Zero);

        return list;
    }

    public WindowInfoDto? GetForegroundWindowInfo()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;

        int len = Win32.GetWindowTextLengthW(fg);
        var sb = new StringBuilder(Math.Max(1, len + 1));
        if (len > 0)
        {
            Win32.GetWindowTextW(fg, sb, sb.Capacity);
        }

        var rect = GetWindowBounds(fg);
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        string procName = "unknown";
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch
        {
            // Ignore access errors on elevated/system processes.
        }

        var priv = ElevationService.GetProcessPrivilegeInfo((int)pid);
        return new WindowInfoDto(
            Hwnd: fg.ToInt64(),
            Title: sb.ToString(),
            ProcessName: procName,
            ProcessId: (int)pid,
            X: rect.Left,
            Y: rect.Top,
            Width: rect.Right - rect.Left,
            Height: rect.Bottom - rect.Top,
            IsMinimized: Win32.IsIconic(fg),
            IsMaximized: Win32.IsZoomed(fg),
            IsForeground: true,
            IsElevated: priv.IsElevated);
    }

    public FocusWindowResult FocusWindow(long? hwnd, string? titleContains, string? processName)
    {
        var windows = ListWindows(includeMinimized: true);
        WindowInfoDto? match = null;

        if (hwnd.HasValue && hwnd.Value != 0)
        {
            match = windows.FirstOrDefault(w => w.Hwnd == hwnd.Value);
        }
        else if (!string.IsNullOrWhiteSpace(titleContains))
        {
            match = windows.FirstOrDefault(w =>
                w.Title.Contains(titleContains, StringComparison.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrWhiteSpace(processName))
        {
            match = windows.FirstOrDefault(w =>
                w.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains(processName, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            throw new ArgumentException("Provide at least one of: hwnd, titleContains, or processName.");
        }

        if (match is null)
        {
            throw new InvalidOperationException("No matching visible window found.");
        }

        var targetHwnd = new IntPtr(match.Hwnd);
        bool blockedByUipi = ElevationService.IsTargetBlockedByUipi(match.ProcessId, out _);

        if (Win32.IsIconic(targetHwnd))
        {
            Win32.ShowWindow(targetHwnd, Win32.SW_RESTORE);
            Thread.Sleep(80);
        }
        else
        {
            Win32.ShowWindow(targetHwnd, Win32.SW_SHOW);
        }

        IntPtr currentFg = Win32.GetForegroundWindow();
        uint currentThread = Win32.GetCurrentThreadId();
        uint fgThread = currentFg != IntPtr.Zero
            ? Win32.GetWindowThreadProcessId(currentFg, out _)
            : 0;
        uint targetThread = Win32.GetWindowThreadProcessId(targetHwnd, out _);

        bool attachedFg = false;
        bool attachedTarget = false;
        try
        {
            if (fgThread != 0 && fgThread != currentThread)
            {
                attachedFg = Win32.AttachThreadInput(currentThread, fgThread, true);
            }
            if (targetThread != 0 && targetThread != currentThread && targetThread != fgThread)
            {
                attachedTarget = Win32.AttachThreadInput(currentThread, targetThread, true);
            }

            Win32.SetWindowPos(targetHwnd, IntPtr.Zero, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_SHOWWINDOW);
            Win32.BringWindowToTop(targetHwnd);
            Win32.SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attachedTarget)
            {
                Win32.AttachThreadInput(currentThread, targetThread, false);
            }
            if (attachedFg)
            {
                Win32.AttachThreadInput(currentThread, fgThread, false);
            }
        }

        Thread.Sleep(70);

        if (Win32.GetForegroundWindow() != targetHwnd && !blockedByUipi)
        {
            Win32.SwitchToThisWindow(targetHwnd, true);
            Win32.SetForegroundWindow(targetHwnd);
            Thread.Sleep(90);
        }

        IntPtr finalFgHwnd = Win32.GetForegroundWindow();
        bool succeeded = finalFgHwnd == targetHwnd;
        var refreshedTarget = ListWindows(includeMinimized: true).FirstOrDefault(w => w.Hwnd == match.Hwnd) ?? match;
        var actualFg = GetForegroundWindowInfo();
        bool selfElevated = ElevationService.IsCurrentProcessElevated();

        string? warning = null;
        if (!succeeded)
        {
            if (blockedByUipi)
            {
                warning = $"Failed to focus '{refreshedTarget.Title}' ({refreshedTarget.ProcessName}.exe, PID {refreshedTarget.ProcessId}): target window is running elevated (Administrator) while AntiPilot is non-elevated, so Windows UIPI blocked foreground activation. Actual foreground window is '{actualFg?.Title ?? "none"}' ({actualFg?.ProcessName ?? "unknown"}). Click 'Restart as Admin' in AntiPilot to control elevated apps.";
            }
            else
            {
                warning = $"Failed to bring '{refreshedTarget.Title}' ({refreshedTarget.ProcessName}.exe) to foreground (actual foreground: '{actualFg?.Title ?? "none"}' / {actualFg?.ProcessName ?? "unknown"}). Windows foreground lock or window activation restrictions prevented focus.";
            }
        }

        return new FocusWindowResult(
            Succeeded: succeeded,
            Window: refreshedTarget,
            ActualForegroundWindow: actualFg,
            TargetBlockedByUipi: blockedByUipi,
            AntiPilotIsElevated: selfElevated,
            Warning: warning);
    }

    public ScreenshotResult CaptureScreenshot(
        string target = "primary",
        int monitorIndex = 0,
        int? regionX = null,
        int? regionY = null,
        int? regionWidth = null,
        int? regionHeight = null,
        bool drawCursor = true,
        bool drawGrid = false,
        int? overrideCursorX = null,
        int? overrideCursorY = null)
    {
        Rectangle bounds = ResolveCaptureBounds(target, monitorIndex, regionX, regionY, regionWidth, regionHeight);
        if (bounds.Width <= 0 || bounds.Height <= 0 || bounds.Width > 8192 || bounds.Height > 8192)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), $"Invalid capture dimensions: {bounds.Width}x{bounds.Height}");
        }

        using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            try
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }
            catch (Win32Exception ex)
            {
                throw new InvalidOperationException(
                    $"Screen capture failed ({ex.Message}). Ensure AntiPilot.exe is running in your normal unlocked Windows desktop session (not a UAC prompt or sandboxed shell).",
                    ex);
            }

            if (drawGrid)
            {
                DrawCoordinateGrid(g, bounds);
            }

            var (sysX, sysY) = GetCursorPosition();
            int cx = overrideCursorX ?? sysX;
            int cy = overrideCursorY ?? sysY;
            if (drawCursor && bounds.Contains(cx, cy))
            {
                DrawCursorCrosshair(g, cx - bounds.Left, cy - bounds.Top);
            }
        }

        string latestPath = Path.Combine(_screenshotDir, "latest.png");
        bmp.Save(latestPath, ImageFormat.Png);

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        string base64 = Convert.ToBase64String(ms.ToArray());

        var (userX, userY) = GetCursorPosition();
        int reportX = overrideCursorX ?? userX;
        int reportY = overrideCursorY ?? userY;
        return new ScreenshotResult(
            Base64Png: base64,
            SavedPath: latestPath,
            OriginX: bounds.Left,
            OriginY: bounds.Top,
            Width: bounds.Width,
            Height: bounds.Height,
            CursorX: reportX,
            CursorY: reportY,
            Target: target);
    }

    private Rectangle ResolveCaptureBounds(
        string target,
        int monitorIndex,
        int? regionX,
        int? regionY,
        int? regionWidth,
        int? regionHeight)
    {
        switch (target.ToLowerInvariant())
        {
            case "primary":
            {
                var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
                return primary.Bounds;
            }
            case "virtual":
            {
                var v = GetVirtualScreenBounds();
                return new Rectangle(v.X, v.Y, v.Width, v.Height);
            }
            case "monitor":
            {
                var screens = Screen.AllScreens;
                if (monitorIndex < 0 || monitorIndex >= screens.Length)
                    throw new ArgumentOutOfRangeException(nameof(monitorIndex), $"Monitor index {monitorIndex} out of range (0..{screens.Length - 1}).");
                return screens[monitorIndex].Bounds;
            }
            case "region":
            {
                if (!regionX.HasValue || !regionY.HasValue || !regionWidth.HasValue || !regionHeight.HasValue)
                    throw new ArgumentException("Region capture requires x, y, width, and height.");
                return new Rectangle(regionX.Value, regionY.Value, regionWidth.Value, regionHeight.Value);
            }
            case "active_window":
            {
                IntPtr fg = Win32.GetForegroundWindow();
                if (fg == IntPtr.Zero)
                    throw new InvalidOperationException("No active foreground window.");
                var r = GetWindowBounds(fg);
                return new Rectangle(r.Left, r.Top, Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top));
            }
            default:
                throw new ArgumentException($"Unknown screenshot target '{target}'. Use primary, virtual, monitor, region, or active_window.");
        }
    }

    private static Win32.RECT GetWindowBounds(IntPtr hWnd)
    {
        if (Win32.DwmGetWindowAttribute(hWnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out Win32.RECT dwmRect, Marshal.SizeOf<Win32.RECT>()) == 0)
        {
            if (dwmRect.Right > dwmRect.Left && dwmRect.Bottom > dwmRect.Top)
                return dwmRect;
        }
        Win32.GetWindowRect(hWnd, out Win32.RECT rect);
        return rect;
    }

    private static void DrawCursorCrosshair(Graphics g, int localX, int localY)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var outerPen = new Pen(Color.FromArgb(220, 255, 255, 255), 4f);
        using var innerPen = new Pen(Color.FromArgb(240, 239, 68, 68), 2f);

        g.DrawEllipse(outerPen, localX - 11, localY - 11, 22, 22);
        g.DrawEllipse(innerPen, localX - 11, localY - 11, 22, 22);

        g.DrawLine(outerPen, localX - 18, localY, localX - 5, localY);
        g.DrawLine(outerPen, localX + 5, localY, localX + 18, localY);
        g.DrawLine(outerPen, localX, localY - 18, localX, localY - 5);
        g.DrawLine(outerPen, localX, localY + 5, localX, localY + 18);

        g.DrawLine(innerPen, localX - 18, localY, localX - 5, localY);
        g.DrawLine(innerPen, localX + 5, localY, localX + 18, localY);
        g.DrawLine(innerPen, localX, localY - 18, localX, localY - 5);
        g.DrawLine(innerPen, localX, localY + 5, localX, localY + 18);
    }

    private static void DrawCoordinateGrid(Graphics g, Rectangle bounds)
    {
        const int step = 200;
        using var linePen = new Pen(Color.FromArgb(90, 0, 200, 255), 1f);
        using var font = new Font("Consolas", 9f, FontStyle.Bold);
        using var bgBrush = new SolidBrush(Color.FromArgb(165, 15, 23, 42));
        using var textBrush = new SolidBrush(Color.FromArgb(245, 56, 189, 248));

        for (int x = 0; x < bounds.Width; x += step)
        {
            g.DrawLine(linePen, x, 0, x, bounds.Height);
            string label = (bounds.Left + x).ToString();
            g.FillRectangle(bgBrush, x + 2, 2, 42, 16);
            g.DrawString(label, font, textBrush, x + 4, 3);
        }

        for (int y = 0; y < bounds.Height; y += step)
        {
            g.DrawLine(linePen, 0, y, bounds.Width, y);
            if (y > 0)
            {
                string label = (bounds.Top + y).ToString();
                g.FillRectangle(bgBrush, 2, y + 2, 42, 16);
                g.DrawString(label, font, textBrush, 4, y + 3);
            }
        }
    }
}

public sealed record ScreenshotResult(
    string Base64Png,
    string SavedPath,
    int OriginX,
    int OriginY,
    int Width,
    int Height,
    int CursorX,
    int CursorY,
    string Target);
