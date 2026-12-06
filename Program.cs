using System.Diagnostics;
using System.IO;
using System.Windows;
using AntiPilot.Mcp;
using AntiPilot.Native;
using AntiPilot.Services;
using AntiPilot.UI;
using WinForms = System.Windows.Forms;
using WpfApplication = System.Windows.Application;

namespace AntiPilot;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            return RunMain(args);
        }
        catch (Exception ex)
        {
            try
            {
                string logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AntiPilot");
                Directory.CreateDirectory(logDir);
                File.WriteAllText(Path.Combine(logDir, "crash.log"), $"[{DateTime.Now:O}] {ex}\n");
            }
            catch { }
            throw;
        }
    }

    private static int RunMain(string[] args)
    {
        try
        {
            Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch { }

        if (args.Any(a => string.Equals(a, "--mcp", StringComparison.OrdinalIgnoreCase)))
        {
            return McpServer.Run();
        }

        if (args.Any(a => string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            bool silent = args.Any(a => string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase));
            InstallManager.PerformUninstall(silent);
            return 0;
        }

        bool startInTray = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        int? waitPid = ParseWaitPid(args);
        if (waitPid.HasValue)
        {
            WaitForPreviousInstance(waitPid.Value);
        }

        using var singleInstanceMutex = new Mutex(initiallyOwned: false, PipeIdentity.GetMutexName());
        bool acquired = false;
        try
        {
            try
            {
                acquired = singleInstanceMutex.WaitOne(waitPid.HasValue ? 4000 : 0, exitContext: false);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                if (!startInTray)
                {
                    PipeClient.TrySendIfRunning("show_ui");
                }
                return 0;
            }

            WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);
            WinForms.Application.EnableVisualStyles();
            WinForms.Application.SetCompatibleTextRenderingDefault(false);

            var app = new WpfApplication
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/UI/Theme/Win11FluentTheme.xaml", UriKind.Absolute)
            });

            var controller = new DesktopController();
            using var pipeServer = new PipeServer(controller.HandlePipeRequest);
            var mainWindow = new MainWindow(controller, pipeServer);
            app.MainWindow = mainWindow;

            if (!startInTray)
            {
                mainWindow.ShowAndActivate();
            }

            app.Run();
            return 0;
        }
        finally
        {
            if (acquired)
            {
                try { singleInstanceMutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static int? ParseWaitPid(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg.StartsWith("--wait-pid:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg.AsSpan("--wait-pid:".Length), out int pid) &&
                pid > 0)
            {
                return pid;
            }
        }
        return null;
    }

    private static void WaitForPreviousInstance(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.WaitForExit(5000);
        }
        catch { }
    }
}
