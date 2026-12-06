using System.Windows;

namespace AntiPilotSetup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)))
        {
            bool silentAllUsers = args.Any(a => a.Equals("--all-users", StringComparison.OrdinalIgnoreCase));
            bool relaunch = args.Any(a => a.Equals("--relaunch", StringComparison.OrdinalIgnoreCase));
            SetupWindow.RunSilentInstall(silentAllUsers, relaunch);
            return 0;
        }

        bool autoInstall = args.Any(a => a.Equals("--auto-install", StringComparison.OrdinalIgnoreCase));
        bool allUsers = GetFlag(args, "--all-users:", false);
        bool startMenu = GetFlag(args, "--start-menu:", true);
        bool desktop = GetFlag(args, "--desktop:", true);
        bool autoStart = GetFlag(args, "--auto-start:", false);
        bool linkPlugin = GetFlag(args, "--link-plugin:", true);

        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Win11FluentTheme.xaml", UriKind.Absolute)
        });

        var window = new SetupWindow(autoInstall, allUsers, startMenu, desktop, autoStart, linkPlugin);
        return app.Run(window);
    }

    private static bool GetFlag(string[] args, string prefix, bool defaultVal)
    {
        foreach (string arg in args)
        {
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                bool.TryParse(arg.AsSpan(prefix.Length), out bool val))
            {
                return val;
            }
        }
        return defaultVal;
    }
}
