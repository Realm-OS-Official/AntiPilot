using System.Drawing;
using System.Drawing.Drawing2D;
using AntiPilot.Native;
using Timer = System.Windows.Forms.Timer;

namespace AntiPilot.UI;

public sealed class ClickOverlayForm : Form
{
    private readonly Color _ringColor;
    private readonly Timer _timer;
    private int _step;
    private const int TotalSteps = 10;

    public ClickOverlayForm(int screenX, int screenY, string button)
    {
        _ringColor = button.ToLowerInvariant() switch
        {
            "right" => Color.FromArgb(56, 189, 248),
            "middle" => Color.FromArgb(251, 191, 36),
            _ => Color.FromArgb(244, 63, 94)
        };

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        Size = new Size(64, 64);
        Location = new Point(screenX - 32, screenY - 32);
        DoubleBuffered = true;

        _timer = new Timer { Interval = 26 };
        _timer.Tick += (_, _) =>
        {
            _step++;
            if (_step >= TotalSteps)
            {
                _timer.Stop();
                Close();
                Dispose();
            }
            else
            {
                Win32.SetWindowPos(
                    Handle,
                    Win32.HWND_TOPMOST,
                    0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                Invalidate();
            }
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOPMOST | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Win32.SetWindowPos(
            Handle,
            Win32.HWND_TOPMOST,
            0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        _timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float progress = _step / (float)TotalSteps;
        float radius = 8f + progress * 20f;
        int penWidth = Math.Max(2, (int)(4 - progress * 2));

        using var pen = new Pen(_ringColor, penWidth);
        e.Graphics.DrawEllipse(pen, 32f - radius, 32f - radius, radius * 2f, radius * 2f);

        if (_step < 4)
        {
            using var dotBrush = new SolidBrush(_ringColor);
            e.Graphics.FillEllipse(dotBrush, 28, 28, 8, 8);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }
}
