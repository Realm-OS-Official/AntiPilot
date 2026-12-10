using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using AntiPilot.Models;
using AntiPilot.Native;
using Timer = System.Windows.Forms.Timer;

namespace AntiPilot.UI;

public sealed class AiCursorOverlayForm : Form
{
    private const int TipOffsetX = 4;
    private const int TipOffsetY = 4;

    private readonly Timer _topmostWatchdog;
    private ControlState _state = ControlState.Armed;

    public AiCursorOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        Size = new Size(76, 42);
        DoubleBuffered = true;

        // Periodically re-assert HWND_TOPMOST so clicking the taskbar or opening shell UI doesn't bury the pointer
        _topmostWatchdog = new Timer { Interval = 200 };
        _topmostWatchdog.Tick += (_, _) =>
        {
            if (Visible && IsHandleCreated && _state == ControlState.Armed)
            {
                ReassertTopmost();
            }
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOPMOST | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    public void UpdatePositionAndVisibility(int screenX, int screenY, bool visible, ControlState state)
    {
        if (_state != state)
        {
            _state = state;
            Invalidate();
        }

        // Never display the AI pointer when paused or emergency-stopped
        bool shouldShow = visible && state == ControlState.Armed;
        if (!shouldShow)
        {
            _topmostWatchdog.Stop();
            if (Visible) Hide();
            return;
        }

        if (!IsHandleCreated)
        {
            CreateHandle();
        }

        int left = screenX - TipOffsetX;
        int top = screenY - TipOffsetY;
        Win32.SetWindowPos(
            Handle,
            Win32.HWND_TOPMOST,
            left,
            top,
            0,
            0,
            Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);

        if (!Visible)
        {
            Show();
        }
        ReassertTopmost();
        if (!_topmostWatchdog.Enabled)
        {
            _topmostWatchdog.Start();
        }
    }

    private void ReassertTopmost()
    {
        if (!IsHandleCreated) return;
        Win32.SetWindowPos(
            Handle,
            Win32.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        Color accent = _state switch
        {
            ControlState.Armed => Color.FromArgb(110, 231, 183),
            ControlState.Paused => Color.FromArgb(252, 211, 77),
            _ => Color.FromArgb(244, 63, 94)
        };

        // Pointer tip sits precisely at (TipOffsetX, TipOffsetY) = (4, 4)
        PointF[] arrow =
        {
            new(4, 4),
            new(4, 28),
            new(10.5f, 22.5f),
            new(15, 32),
            new(19, 30.2f),
            new(14.5f, 20.5f),
            new(22.5f, 20)
        };

        using var outlinePen = new Pen(Color.FromArgb(15, 23, 42), 2.8f) { LineJoin = LineJoin.Round };
        using var fillBrush = new SolidBrush(accent);
        e.Graphics.DrawPolygon(outlinePen, arrow);
        e.Graphics.FillPolygon(fillBrush, arrow);

        // Sleek "AI" pill badge beside pointer
        var pillRect = new RectangleF(24, 16, 30, 17);
        using var pillPath = RoundedRect(pillRect, 8);
        using var pillBg = new SolidBrush(Color.FromArgb(15, 23, 42));
        using var pillBorder = new Pen(accent, 1.6f);
        e.Graphics.FillPath(pillBg, pillPath);
        e.Graphics.DrawPath(pillBorder, pillPath);

        using var font = new Font("Segoe UI", 8f, FontStyle.Bold);
        using var textBrush = new SolidBrush(accent);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        e.Graphics.DrawString("AI", font, textBrush, pillRect, sf);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _topmostWatchdog.Stop();
            _topmostWatchdog.Dispose();
        }
        base.Dispose(disposing);
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
