using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AntiPilot.Models;
using AntiPilot.Native;
using AntiPilot.Services;
using AntiPilot.UI.Theme;
using WinForms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;

namespace AntiPilot.UI;

public partial class MainWindow : Window
{
    private const int HotkeyIdPrimary = 0xA101;
    private const int HotkeyIdSecondary = 0xA102;

    private readonly DesktopController _controller;
    private readonly PipeServer _pipeServer;
    private readonly ScreenService _screenService = new();
    private readonly List<ActionLogEntry> _allLogs = new();
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _dailyUpdateTimer;
    private bool _updateCheckInFlight;

    private readonly WinForms.NotifyIcon _trayIcon;
    private readonly WinForms.ToolStripMenuItem _trayToggleItem;
    private readonly AiCursorOverlayForm _aiCursorOverlay = new();
    private Icon? _currentTrayIcon;

    private HwndSource? _hwndSource;
    private bool _exiting;
    private bool _shownTrayHint;
    private bool _suppressUiEvents;

    public MainWindow(DesktopController controller, PipeServer pipeServer)
    {
        _controller = controller;
        _pipeServer = pipeServer;
        _suppressUiEvents = true;

        InitializeComponent();

        // Setup System Tray
        var trayMenu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Open AntiPilot");
        openItem.Click += (_, _) => ShowAndActivate();

        _trayToggleItem = new WinForms.ToolStripMenuItem("Pause AI Control");
        _trayToggleItem.Click += (_, _) => _controller.TogglePause();

        var stopItem = new WinForms.ToolStripMenuItem("EMERGENCY STOP");
        stopItem.Click += (_, _) => _controller.TriggerEmergencyStop();

        bool isAdmin = ElevationService.IsCurrentProcessElevated();
        var adminItem = new WinForms.ToolStripMenuItem(isAdmin ? "Running as Administrator" : "Restart as Administrator (UAC)")
        {
            Enabled = !isAdmin
        };
        adminItem.Click += (_, _) => RestartAsAdministrator();

        var exitItem = new WinForms.ToolStripMenuItem("Exit AntiPilot");
        exitItem.Click += (_, _) => ExitApplication();

        trayMenu.Items.AddRange(new WinForms.ToolStripItem[]
        {
            openItem,
            new WinForms.ToolStripSeparator(),
            _trayToggleItem,
            stopItem,
            adminItem,
            new WinForms.ToolStripSeparator(),
            exitItem
        });

        _trayIcon = new WinForms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = trayMenu,
            Text = "AntiPilot — Armed"
        };
        _trayIcon.DoubleClick += (_, _) => ShowAndActivate();

        // Privilege & Install info
        PrivilegeChipText.Text = isAdmin ? "Administrator" : "Standard";
        if (isAdmin)
        {
            PrivilegeChip.SetResourceReference(Border.BackgroundProperty, "WinSuccessBg");
            PrivilegeChipText.SetResourceReference(TextBlock.ForegroundProperty, "WinSuccessFg");
            BtnRestartAdmin.Content = "Running as Admin";
            BtnRestartAdmin.IsEnabled = false;
        }

        var ui = UiSettingsService.Load();
        if (!ui.IsDark)
        {
            ThemeManager.ApplyTheme(WpfApplication.Current.Resources, false);
        }

        _suppressUiEvents = true;
        ChkAutoStart.IsChecked = InstallManager.IsAutoStartEnabled();
        ChkDarkMode.IsChecked = ThemeManager.IsDark;
        ThemeIcon.Text = ThemeManager.IsDark ? "\uE706" : "\uE708";
        var upd = UpdateService.LoadSettings();
        ChkDailyUpdates.IsChecked = upd.CheckDaily;
        TxtUpdateStatus.Text = $"Version {InstallManager.AppVersion}  •  Updates from github.com/{UpdateService.DefaultGitHubRepo}";
        _suppressUiEvents = false;

        _controller.UpdateSettings(s =>
        {
            s.SeparateAiCursor = ui.SeparateAiCursor;
            s.AllowMouse = ui.AllowMouse;
            s.AllowKeyboard = ui.AllowKeyboard;
            s.AllowScreenshots = ui.AllowScreenshots;
            s.AllowWindowControl = ui.AllowWindowControl;
            s.ShowClickIndicator = ui.ShowClickIndicator;
        });

        RefreshInstallInfo();
        RefreshSystemPage();
        RefreshGuidePage();

        var envStatus = InstallManager.DetectAntigravityEnvironment();
        if (!ui.OnboardingSeen || !envStatus.AntigravityInstalled || !envStatus.PluginLinked)
        {
            NavGuide.IsChecked = true;
            ui.OnboardingSeen = true;
            UiSettingsService.Save(ui);
        }

        // Hook Controller Events
        _controller.ActionLogged += OnActionLogged;
        _controller.SettingsChanged += OnSettingsChanged;
        _controller.ShowUiRequested += () => Dispatcher.BeginInvoke(ShowAndActivate);
        _controller.VisualClickRequested += (x, y, btn) => Dispatcher.BeginInvoke(() => ShowClickRipple(x, y, btn));
        _controller.AiCursorUpdated += (x, y, visible, state) =>
            Dispatcher.BeginInvoke(() => _aiCursorOverlay.UpdatePositionAndVisibility(x, y, visible, state));

        var initSnap = _controller.GetSettingsSnapshot();
        var (ax, ay) = _controller.GetAiCursorPosition();
        _aiCursorOverlay.UpdatePositionAndVisibility(ax, ay, initSnap.SeparateAiCursor && initSnap.State == ControlState.Armed, initSnap.State);
        ApplySettingsToUi(initSnap);

        // Live telemetry ticker (updates cursor & foreground window when window is visible)
        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _telemetryTimer.Tick += (_, _) => UpdateLiveTelemetry();
        _telemetryTimer.Start();

        // Daily GitHub release checker (checks once every 24h when GitHubRepo is configured)
        _dailyUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _dailyUpdateTimer.Tick += async (_, _) => await RunDailyUpdateCheckIfDueAsync();
        _dailyUpdateTimer.Start();
        _ = Task.Run(async () =>
        {
            await Task.Delay(8000);
            await Dispatcher.InvokeAsync(async () => await RunDailyUpdateCheckIfDueAsync());
        });

        // Ensure Win32 handle exists even when started hidden in --tray mode so hotkeys work immediately
        var helper = new WindowInteropHelper(this);
        helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(helper.Handle);
        _hwndSource?.AddHook(WndProcHook);
        RegisterEmergencyHotkeys(helper.Handle);
        _pipeServer.Start();
    }

    public void ShowAndActivate()
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            Hide();
            if (!_shownTrayHint)
            {
                _shownTrayHint = true;
                _trayIcon.ShowBalloonTip(
                    2200,
                    "AntiPilot is running in the tray",
                    "Press Ctrl + Shift + F12 anytime for Emergency Stop.",
                    WinForms.ToolTipIcon.Info);
            }
            return;
        }
        base.OnClosing(e);
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdPrimary || id == HotkeyIdSecondary)
            {
                _controller.TriggerEmergencyStop();
                _trayIcon.ShowBalloonTip(
                    2500,
                    "AntiPilot Emergency Stop",
                    "AI mouse & keyboard control halted. Open AntiPilot to resume.",
                    WinForms.ToolTipIcon.Warning);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void RegisterEmergencyHotkeys(IntPtr handle)
    {
        var registered = new List<string>();
        if (Win32.RegisterHotKey(handle, HotkeyIdPrimary, Win32.MOD_CONTROL | Win32.MOD_SHIFT | Win32.MOD_NOREPEAT, 0x7B))
            registered.Add("Ctrl + Shift + F12");
        if (Win32.RegisterHotKey(handle, HotkeyIdSecondary, Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, 0x13))
            registered.Add("Ctrl + Alt + Pause");

        TxtHotkeyPill.Text = registered.Count > 0
            ? $"Kill Switch: {string.Join("  •  ", registered)}"
            : "Kill Switch: Use EMERGENCY STOP";
    }

    private void OnSettingsChanged(SafetySettings settings)
    {
        if (!Dispatcher.CheckAccess())
            Dispatcher.BeginInvoke(() => ApplySettingsToUi(settings));
        else
            ApplySettingsToUi(settings);
    }

    private void ApplySettingsToUi(SafetySettings settings)
    {
        _suppressUiEvents = true;
        try
        {
            ChkSeparateCursor.IsChecked = settings.SeparateAiCursor;
            ChkMouse.IsChecked = settings.AllowMouse;
            ChkKeyboard.IsChecked = settings.AllowKeyboard;
            ChkScreenshots.IsChecked = settings.AllowScreenshots;
            ChkWindows.IsChecked = settings.AllowWindowControl;
            ChkClickRipple.IsChecked = settings.ShowClickIndicator;

            var (curAiX, curAiY) = _controller.GetAiCursorPosition();
            _aiCursorOverlay.UpdatePositionAndVisibility(
                curAiX,
                curAiY,
                settings.SeparateAiCursor && settings.State == ControlState.Armed,
                settings.State);

            switch (settings.State)
            {
                case ControlState.Armed:
                    TxtHeroState.Text = "ARMED";
                    TxtHeroSubtitle.Text = "AI mouse, keyboard & screen control is active";
                    BtnPauseResume.Content = "Pause AI Control";
                    _trayToggleItem.Text = "Pause AI Control";
                    _trayIcon.Text = "AntiPilot — Armed";
                    SetHeroResources("WinSuccessBg", "WinSuccessFg", "WinSuccess");
                    SetTrayBadgeColor(System.Drawing.Color.FromArgb(108, 203, 95));
                    break;
                case ControlState.Paused:
                    TxtHeroState.Text = "PAUSED";
                    TxtHeroSubtitle.Text = "AI input is paused — click Resume to re-enable";
                    BtnPauseResume.Content = "Resume AI Control";
                    _trayToggleItem.Text = "Resume AI Control";
                    _trayIcon.Text = "AntiPilot — Paused";
                    SetHeroResources("WinCautionBg", "WinCautionFg", "WinCaution");
                    SetTrayBadgeColor(System.Drawing.Color.FromArgb(252, 225, 0));
                    break;
                case ControlState.EmergencyStopped:
                    TxtHeroState.Text = "STOPPED";
                    TxtHeroSubtitle.Text = "Emergency stop triggered — input blocked until resumed";
                    BtnPauseResume.Content = "Resume AI Control";
                    _trayToggleItem.Text = "Resume AI Control";
                    _trayIcon.Text = "AntiPilot — STOPPED";
                    SetHeroResources("WinCriticalBg", "WinCriticalFg", "WinCritical");
                    SetTrayBadgeColor(System.Drawing.Color.FromArgb(196, 43, 28));
                    break;
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void SetHeroResources(string bgKey, string fgKey, string dotKey)
    {
        HeroCard.SetResourceReference(Border.BackgroundProperty, bgKey);
        TxtHeroState.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        TxtHeroSubtitle.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        StatusPulseDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotKey);
    }

    private void SetTrayBadgeColor(System.Drawing.Color badgeColor)
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);

            using var bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(15, 23, 42));
            g.FillEllipse(bgBrush, 1, 1, 30, 30);

            using var ringPen = new System.Drawing.Pen(badgeColor, 2.5f);
            g.DrawEllipse(ringPen, 2, 2, 28, 28);

            PointF[] cursorPts =
            {
                new(10, 7),
                new(10, 23),
                new(14.5f, 18.5f),
                new(19, 25),
                new(22, 23.5f),
                new(17.5f, 17),
                new(23, 16)
            };
            using var cursorBrush = new SolidBrush(System.Drawing.Color.White);
            g.FillPolygon(cursorBrush, cursorPts);

            using var dotBrush = new SolidBrush(badgeColor);
            g.FillEllipse(dotBrush, 20, 20, 10, 10);
        }

        IntPtr hIcon = bmp.GetHicon();
        var nextIcon = (Icon)System.Drawing.Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);

        var oldIcon = _currentTrayIcon;
        _currentTrayIcon = nextIcon;
        _trayIcon.Icon = nextIcon;
        oldIcon?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private void OnActionLogged(ActionLogEntry entry)
    {
        if (!Dispatcher.CheckAccess())
            Dispatcher.BeginInvoke(() => AddLogEntry(entry));
        else
            AddLogEntry(entry);
    }

    private void AddLogEntry(ActionLogEntry entry)
    {
        _allLogs.Add(entry);
        if (_allLogs.Count > 400)
            _allLogs.RemoveAt(0);

        if (MatchesLogFilter(entry))
        {
            LogListBox.Items.Add(FormatLog(entry));
            while (LogListBox.Items.Count > 400)
                LogListBox.Items.RemoveAt(0);
            if (LogListBox.Items.Count > 0)
                LogListBox.ScrollIntoView(LogListBox.Items[^1]);
        }
    }

    private bool MatchesLogFilter(ActionLogEntry entry)
    {
        if (FilterAllowed.IsChecked == true) return entry.Allowed;
        if (FilterBlocked.IsChecked == true) return !entry.Allowed;
        return true;
    }

    private void RebuildLogList()
    {
        LogListBox.Items.Clear();
        foreach (var e in _allLogs.Where(MatchesLogFilter))
            LogListBox.Items.Add(FormatLog(e));
        if (LogListBox.Items.Count > 0)
            LogListBox.ScrollIntoView(LogListBox.Items[^1]);
    }

    private static string FormatLog(ActionLogEntry entry)
    {
        string tag = entry.Allowed ? "OK  " : "DENY";
        return $"[{entry.Timestamp:HH:mm:ss}] {tag} | {entry.Action,-14} | {entry.Detail}";
    }

    private void UpdateLiveTelemetry()
    {
        if (!IsVisible) return;

        var (cx, cy) = _screenService.GetCursorPosition();
        TxtLiveCursor.Text = $"{cx}, {cy}";
        var (ax, ay) = _controller.GetAiCursorPosition();
        TxtLiveAiCursor.Text = $"{ax}, {ay}";

        var fg = _screenService.GetForegroundWindowInfo();
        if (fg is not null)
        {
            TxtLiveWindow.Text = string.IsNullOrWhiteSpace(fg.Title) ? fg.ProcessName : fg.Title;
            string elev = fg.IsElevated == true ? "Elevated (Admin)" : "Standard";
            TxtLiveWindowMeta.Text = $"{fg.ProcessName}.exe  •  {elev}  •  {fg.Width}×{fg.Height}";
        }
        else
        {
            TxtLiveWindow.Text = "None";
            TxtLiveWindowMeta.Text = "";
        }

        var monitors = _screenService.GetMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
        TxtLiveDisplay.Text = primary is not null
            ? $"{primary.Width}×{primary.Height}  •  {primary.ScaleFactor}× DPI ({monitors.Count} monitor{(monitors.Count == 1 ? "" : "s")})"
            : "Unknown";
    }

    private void RefreshSystemPage()
    {
        var monitors = _screenService.GetMonitors();
        TxtMonitorsDetail.Text = string.Join(Environment.NewLine, monitors.Select(m =>
            $"[{m.Index}] {m.DeviceName} {(m.IsPrimary ? "(Primary)" : "")}  Bounds=({m.X},{m.Y}) {m.Width}x{m.Height}  Scale={m.ScaleFactor}x"));

        WindowsListBox.Items.Clear();
        foreach (var w in _screenService.ListWindows(includeMinimized: true).Take(40))
        {
            string elev = w.IsElevated == true ? "[ADMIN]" : "[STD]  ";
            string fg = w.IsForeground ? "*" : " ";
            WindowsListBox.Items.Add($"{fg} {elev} {w.ProcessName,-18} | {w.Width,4}x{w.Height,-4} | {w.Title}");
        }
    }

    private void RefreshInstallInfo()
    {
        string exe = Environment.ProcessPath ?? "unknown";
        string status = InstallManager.IsInstalledCopy() ? "Installed" : "Portable";
        TxtInstallPath.Text = $"Mode: {status}   •   Path: {exe}";
        string? mcpTarget = InstallManager.GetAntigravityConfiguredExePath();
        TxtMcpLinkPath.Text = $"Antigravity MCP points to: {mcpTarget ?? "(not configured)"}";
        BtnUninstall.IsEnabled = InstallManager.IsInstalledCopy();
    }

    private static void ShowClickRipple(int x, int y, string button)
    {
        try
        {
            var overlay = new ClickOverlayForm(x, y, button);
            overlay.Show();
        }
        catch { }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageControl is null || PageGuide is null) return;
        PageControl.Visibility = NavControl.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageGuide.Visibility = NavGuide.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageActivity.Visibility = NavActivity.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSystem.Visibility = NavSystem.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavGuide.IsChecked == true) RefreshGuidePage();
        if (NavSystem.IsChecked == true) RefreshSystemPage();
        if (NavSettings.IsChecked == true) RefreshInstallInfo();
    }

    private void RefreshGuidePage()
    {
        var env = InstallManager.DetectAntigravityEnvironment();

        if (env.AntigravityInstalled)
        {
            GuideAgyBadge.SetResourceReference(Border.BackgroundProperty, "WinSuccessBg");
            GuideAgyBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WinSuccessFg");
            GuideAgyBadgeText.Text = "Installed";
            TxtGuideAgyDetail.Text = $"Google Antigravity detected at: {env.AntigravityPath}";
            BtnDownloadAntigravity.Content = "Open Antigravity Download Page";
        }
        else
        {
            GuideAgyBadge.SetResourceReference(Border.BackgroundProperty, "WinCautionBg");
            GuideAgyBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WinCautionFg");
            GuideAgyBadgeText.Text = "Not Installed";
            TxtGuideAgyDetail.Text = "Google Antigravity was not found on this PC yet. Download and sign in to Antigravity first, then click Check Again.";
            BtnDownloadAntigravity.Content = "Download Google Antigravity";
        }

        if (env.PluginInstalled && env.PluginLinked)
        {
            GuidePluginBadge.SetResourceReference(Border.BackgroundProperty, "WinSuccessBg");
            GuidePluginBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WinSuccessFg");
            GuidePluginBadgeText.Text = "Plugin Installed";
            TxtGuidePluginDetail.Text = $"AntiPilot-Plugin and MCP antipilot-pc are installed in {env.PluginDir} ({env.PluginCommand}).";
        }
        else if (env.PluginLinked)
        {
            GuidePluginBadge.SetResourceReference(Border.BackgroundProperty, "WinCautionBg");
            GuidePluginBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WinCautionFg");
            GuidePluginBadgeText.Text = "MCP Only";
            TxtGuidePluginDetail.Text = $"MCP is linked ({env.ConfigPath}), but the /pc-control plugin bundle is not installed yet. Click Install Plugin to Antigravity for one-click setup.";
        }
        else
        {
            GuidePluginBadge.SetResourceReference(Border.BackgroundProperty, "WinCautionBg");
            GuidePluginBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "WinCautionFg");
            GuidePluginBadgeText.Text = "Not Installed";
            TxtGuidePluginDetail.Text = "Click Install Plugin to Antigravity for instant one-click setup (/pc-control skill, global rule, and antipilot-pc MCP).";
        }
    }

    private void BtnRecheckGuide_Click(object sender, RoutedEventArgs e) => RefreshGuidePage();

    private void BtnDownloadAntigravity_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = "https://antigravity.google/download", UseShellExecute = true });
    }

    private void BtnGuideLinkMcp_Click(object sender, RoutedEventArgs e)
    {
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe) && InstallManager.InstallAntigravityPlugin(exe, out string target))
        {
            RefreshGuidePage();
            RefreshInstallInfo();
            System.Windows.MessageBox.Show(this, $"Installed AntiPilot plugin & MCP server into Antigravity:\n{target}\n\nExecutable: {exe}",
                "AntiPilot Quick Start", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnCopyPluginCmd_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText("agy plugin install https://github.com/Realm-OS-Official/AntiPilot-Plugin");
            System.Windows.MessageBox.Show(this, "Copied plugin install command to clipboard.",
                "AntiPilot Quick Start", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch { }
    }

    private void BtnOpenPluginRepo_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo { FileName = "https://github.com/Realm-OS-Official/AntiPilot-Plugin", UseShellExecute = true });
    }

    private void BtnGoToControl_Click(object sender, RoutedEventArgs e) => NavControl.IsChecked = true;

    private static void PersistUiPreferences(Action<UiSettings> update)
    {
        var ui = UiSettingsService.Load();
        update(ui);
        UiSettingsService.Save(ui);
    }

    private void Permission_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || ChkSeparateCursor is null || ChkMouse is null || ChkKeyboard is null || ChkScreenshots is null || ChkWindows is null || ChkClickRipple is null)
            return;
        _controller.UpdateSettings(s =>
        {
            s.SeparateAiCursor = ChkSeparateCursor.IsChecked == true;
            s.AllowMouse = ChkMouse.IsChecked == true;
            s.AllowKeyboard = ChkKeyboard.IsChecked == true;
            s.AllowScreenshots = ChkScreenshots.IsChecked == true;
            s.AllowWindowControl = ChkWindows.IsChecked == true;
            s.ShowClickIndicator = ChkClickRipple.IsChecked == true;
        });
        PersistUiPreferences(ui =>
        {
            ui.SeparateAiCursor = ChkSeparateCursor.IsChecked == true;
            ui.AllowMouse = ChkMouse.IsChecked == true;
            ui.AllowKeyboard = ChkKeyboard.IsChecked == true;
            ui.AllowScreenshots = ChkScreenshots.IsChecked == true;
            ui.AllowWindowControl = ChkWindows.IsChecked == true;
            ui.ShowClickIndicator = ChkClickRipple.IsChecked == true;
        });
    }

    private void BtnPauseResume_Click(object sender, RoutedEventArgs e) => _controller.TogglePause();
    private void BtnEmergencyStop_Click(object sender, RoutedEventArgs e) => _controller.TriggerEmergencyStop();
    private void BtnRestartAdmin_Click(object sender, RoutedEventArgs e) => RestartAsAdministrator();
    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        _allLogs.Clear();
        LogListBox.Items.Clear();
    }
    private void LogFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (LogListBox is not null) RebuildLogList();
    }
    private void BtnRefreshSystem_Click(object sender, RoutedEventArgs e) => RefreshSystemPage();

    private void BtnOpenScreenshots_Click(object sender, RoutedEventArgs e)
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AntiPilot", "screenshots");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        bool nextDark = !ThemeManager.IsDark;
        ThemeManager.ApplyTheme(WpfApplication.Current.Resources, nextDark);
        ThemeIcon.Text = nextDark ? "\uE706" : "\uE708";
        _suppressUiEvents = true;
        ChkDarkMode.IsChecked = nextDark;
        _suppressUiEvents = false;
        PersistUiPreferences(ui => ui.IsDark = nextDark);
    }

    private void ChkDarkMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || ThemeIcon is null) return;
        bool nextDark = ChkDarkMode.IsChecked == true;
        ThemeManager.ApplyTheme(WpfApplication.Current.Resources, nextDark);
        ThemeIcon.Text = nextDark ? "\uE706" : "\uE708";
        PersistUiPreferences(ui => ui.IsDark = nextDark);
    }

    private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        InstallManager.SetAutoStart(ChkAutoStart.IsChecked == true);
    }

    private void BtnRelinkMcp_Click(object sender, RoutedEventArgs e)
    {
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe) && InstallManager.InstallAntigravityPlugin(exe, out string target))
        {
            RefreshInstallInfo();
            RefreshGuidePage();
            System.Windows.MessageBox.Show(this, $"Installed AntiPilot plugin & MCP server into:\n{target}",
                "AntiPilot", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            System.Windows.MessageBox.Show(this, "Could not install AntiPilot plugin into ~/.gemini/config/plugins/antipilot.",
                "AntiPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        InstallManager.PerformUninstall(silent: false);
        ExitApplication();
    }

    private void ChkDailyUpdates_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var s = UpdateService.LoadSettings();
        s.CheckDaily = ChkDailyUpdates.IsChecked == true;
        UpdateService.SaveSettings(s);
    }

    private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckAndPromptUpdateAsync(manual: true);
    }

    private async Task RunDailyUpdateCheckIfDueAsync()
    {
        var s = UpdateService.LoadSettings();
        if (!UpdateService.ShouldCheckDaily(s))
            return;
        await CheckAndPromptUpdateAsync(manual: false);
    }

    private async Task CheckAndPromptUpdateAsync(bool manual)
    {
        if (_updateCheckInFlight) return;
        _updateCheckInFlight = true;
        BtnCheckUpdates.IsEnabled = false;

        try
        {
            TxtUpdateStatus.Text = "Checking GitHub for updates...";
            var res = await UpdateService.CheckForUpdateAsync();

            if (!res.UpdateAvailable)
            {
                TxtUpdateStatus.Text = $"Up to date (v{res.CurrentVersion})  •  Last checked {DateTime.Now:HH:mm}";
                if (manual)
                {
                    System.Windows.MessageBox.Show(
                        this,
                        $"You are already on the latest version (v{res.CurrentVersion}).",
                        "AntiPilot Updates",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return;
            }

            TxtUpdateStatus.Text = $"Update available: v{res.LatestVersion} (current v{res.CurrentVersion})";
            if (string.IsNullOrEmpty(res.DownloadUrl))
            {
                if (manual)
                {
                    System.Windows.MessageBox.Show(
                        this,
                        $"AntiPilot v{res.LatestVersion} is available on GitHub, but no installer (.exe) asset was found in the release.",
                        "AntiPilot Updates",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }

            var answer = System.Windows.MessageBox.Show(
                this,
                $"AntiPilot v{res.LatestVersion} is available on GitHub (you have v{res.CurrentVersion}).\n\n" +
                $"Download {res.AssetName} and update AntiPilot now?",
                "AntiPilot Update Available",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes)
                return;

            TxtUpdateStatus.Text = $"Downloading {res.AssetName}...";
            bool isAllUsers = UpdateService.IsInstalledInProgramFiles();
            await UpdateService.DownloadAndRunInstallerAsync(res.DownloadUrl, isAllUsers);
            ExitApplication();
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = $"Update check failed: {ex.Message}";
            if (manual)
            {
                System.Windows.MessageBox.Show(
                    this,
                    $"Could not check for updates:\n{ex.Message}",
                    "AntiPilot Updates",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
            _updateCheckInFlight = false;
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnMaximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnCloseToTray_Click(object sender, RoutedEventArgs e) => Close();
    private void BtnExitHost_Click(object sender, RoutedEventArgs e) => ExitApplication();

    private void RestartAsAdministrator()
    {
        if (ElevationService.IsCurrentProcessElevated()) return;
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;

        string args = IsVisible ? $"--wait-pid:{Environment.ProcessId}" : $"--tray --wait-pid:{Environment.ProcessId}";
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                Verb = "runas",
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory
            });
            ExitApplication();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            AddLogEntry(new ActionLogEntry(DateTime.Now, "ELEVATE", "UAC prompt cancelled by user", Allowed: false));
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Failed to restart as Administrator: {ex.Message}",
                "AntiPilot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExitApplication()
    {
        _exiting = true;
        _telemetryTimer.Stop();
        _dailyUpdateTimer.Stop();
        try
        {
            if (_hwndSource is not null)
            {
                Win32.UnregisterHotKey(_hwndSource.Handle, HotkeyIdPrimary);
                Win32.UnregisterHotKey(_hwndSource.Handle, HotkeyIdSecondary);
                _hwndSource.RemoveHook(WndProcHook);
            }
        }
        catch { }

        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _currentTrayIcon?.Dispose();
        _aiCursorOverlay.Close();
        _aiCursorOverlay.Dispose();
        _pipeServer.Dispose();
        Close();
        WpfApplication.Current?.Shutdown();
    }
}
