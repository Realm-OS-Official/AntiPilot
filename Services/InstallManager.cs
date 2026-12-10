using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace AntiPilot.Services;

public sealed record AntigravityEnvironmentStatus(
    bool AntigravityInstalled,
    string? AntigravityPath,
    bool PluginLinked,
    bool PluginInstalled,
    string? PluginCommand,
    string? ConfigPath,
    string? PluginDir);

public static class InstallManager
{
    public const string AppId = "AntiPilot";
    public const string DisplayName = "AntiPilot PC Control";
    public const string Publisher = "Realm";
    public const string AppVersion = "1.1.5";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AntiPilot";

    public static string GetPerUserInstallDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AntiPilot");

    public static string GetAllUsersInstallDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AntiPilot");

    public static bool IsInstalledCopy()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        string dir = Path.GetFullPath(Path.GetDirectoryName(exe) ?? "").TrimEnd('\\');
        return dir.Equals(Path.GetFullPath(GetPerUserInstallDir()).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            || dir.Equals(Path.GetFullPath(GetAllUsersInstallDir()).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            return key?.GetValue(AppId) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutoStart(bool enabled, string? exePath = null)
    {
        string targetExe = exePath ?? Environment.ProcessPath ?? "";
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enabled && !string.IsNullOrWhiteSpace(targetExe))
        {
            key.SetValue(AppId, $"\"{targetExe}\" --tray");
        }
        else
        {
            key.DeleteValue(AppId, throwOnMissingValue: false);
        }
    }

    public static void RegisterInstalledApp(
        string installDir,
        string installedExePath,
        bool allUsers,
        bool startMenuShortcut,
        bool desktopShortcut,
        bool autoStart,
        bool linkAntigravityPlugin)
    {
        if (startMenuShortcut)
        {
            string startMenuDir = allUsers
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms))
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
            Directory.CreateDirectory(startMenuDir);
            CreateShortcut(
                Path.Combine(startMenuDir, "AntiPilot.lnk"),
                installedExePath,
                "",
                installDir,
                "AntiPilot — Windows PC Control for Antigravity");
        }

        if (desktopShortcut)
        {
            string desktopDir = allUsers
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateShortcut(
                Path.Combine(desktopDir, "AntiPilot.lnk"),
                installedExePath,
                "",
                installDir,
                "AntiPilot — Windows PC Control for Antigravity");
        }

        SetAutoStart(autoStart, installedExePath);

        RegistryHive hive = allUsers ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var uninstallKey = baseKey.CreateSubKey(UninstallKeyPath);
        uninstallKey.SetValue("DisplayName", DisplayName);
        uninstallKey.SetValue("DisplayVersion", AppVersion);
        uninstallKey.SetValue("Publisher", Publisher);
        uninstallKey.SetValue("InstallLocation", installDir);
        uninstallKey.SetValue("DisplayIcon", $"{installedExePath},0");
        uninstallKey.SetValue("UninstallString", $"\"{installedExePath}\" --uninstall");
        uninstallKey.SetValue("QuietUninstallString", $"\"{installedExePath}\" --uninstall --silent");
        uninstallKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
        uninstallKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);

        try
        {
            long bytes = new FileInfo(installedExePath).Length;
            uninstallKey.SetValue("EstimatedSize", (int)Math.Max(1, bytes / 1024), RegistryValueKind.DWord);
        }
        catch { }

        if (linkAntigravityPlugin)
        {
            InstallAntigravityPlugin(installedExePath, out _);
        }
    }

    public static AntigravityEnvironmentStatus DetectAntigravityEnvironment()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string[] candidatePaths =
        {
            Path.Combine(localAppData, "Programs", "Antigravity", "Antigravity.exe"),
            Path.Combine(localAppData, "Programs", "Antigravity", "bin", "antigravity.cmd"),
            Path.Combine(programFiles, "Antigravity", "Antigravity.exe"),
            Path.Combine(userProfile, ".local", "bin", "antigravity"),
            Path.Combine(userProfile, ".gemini", "antigravity")
        };

        string? foundPath = candidatePaths.FirstOrDefault(p => File.Exists(p) || Directory.Exists(p));
        foundPath ??= FindInPath("antigravity") ?? FindInPath("agy");

        string pluginDir = Path.Combine(userProfile, ".gemini", "config", "plugins", "antipilot");
        string pluginManifestPath = Path.Combine(pluginDir, "plugin.json");
        string pluginSkillPath = Path.Combine(pluginDir, "skills", "pc-control", "SKILL.md");
        bool pluginInstalled = File.Exists(pluginManifestPath) && File.Exists(pluginSkillPath);
        string pluginMcpPath = Path.Combine(pluginDir, "mcp_config.json");
        string globalMcpPath = Path.Combine(userProfile, ".gemini", "config", "mcp_config.json");

        string? linkedCmd = ReadMcpCommand(pluginMcpPath);
        string? configPath = linkedCmd is not null ? pluginMcpPath : null;
        if (linkedCmd is null)
        {
            linkedCmd = ReadMcpCommand(globalMcpPath);
            if (linkedCmd is not null) configPath = globalMcpPath;
        }

        return new AntigravityEnvironmentStatus(
            AntigravityInstalled: foundPath is not null,
            AntigravityPath: foundPath,
            PluginLinked: !string.IsNullOrWhiteSpace(linkedCmd),
            PluginInstalled: pluginInstalled,
            PluginCommand: linkedCmd,
            ConfigPath: configPath,
            PluginDir: pluginInstalled ? pluginDir : null);
    }

    private static string? ReadMcpCommand(string configPath)
    {
        try
        {
            if (!File.Exists(configPath)) return null;
            var root = JsonNode.Parse(File.ReadAllText(configPath));
            return root?["mcpServers"]?["antipilot-pc"]?["command"]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    private static string? FindInPath(string binaryName)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "where.exe",
                Arguments = binaryName,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                UseShellExecute = false
            });
            if (proc is null) return null;
            string line = proc.StandardOutput.ReadLine() ?? "";
            proc.WaitForExit(1500);
            return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(line) ? line.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    public static bool InstallAntigravityPlugin(string exePath, out string targetPath)
    {
        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pluginDir = Path.Combine(userProfile, ".gemini", "config", "plugins", "antipilot");
            Directory.CreateDirectory(pluginDir);
            Directory.CreateDirectory(Path.Combine(pluginDir, "skills", "pc-control"));
            Directory.CreateDirectory(Path.Combine(pluginDir, "rules"));
            Directory.CreateDirectory(Path.Combine(pluginDir, "assets"));

            var manifest = new JsonObject
            {
                ["name"] = "antipilot",
                ["displayName"] = "AntiPilot PC Control",
                ["version"] = AppVersion,
                ["author"] = new JsonObject { ["name"] = "Realm" },
                ["homepage"] = "https://github.com/Realm-OS-Official/AntiPilot",
                ["repository"] = "https://github.com/Realm-OS-Official/AntiPilot-Plugin",
                ["description"] = "Desktop mouse, keyboard, window, and screenshot control for Google Antigravity, by Realm.",
                ["logo"] = "assets/logo.svg",
                ["suggestedPrompts"] = new JsonArray
                {
                    "Take a screenshot of my desktop and tell me what windows are open",
                    "Open Notepad, type a quick checklist, and save it",
                    "Help me navigate and click through an app on my screen"
                }
            };
            File.WriteAllText(Path.Combine(pluginDir, "plugin.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            var mcpDoc = new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    ["antipilot-pc"] = new JsonObject
                    {
                        ["command"] = exePath,
                        ["args"] = new JsonArray { "--mcp" }
                    }
                }
            };
            string mcpPath = Path.Combine(pluginDir, "mcp_config.json");
            File.WriteAllText(mcpPath, mcpDoc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

            File.WriteAllText(Path.Combine(pluginDir, "assets", "logo.svg"),
                "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 128 128\" width=\"128\" height=\"128\">\n" +
                "  <rect x=\"10\" y=\"10\" width=\"108\" height=\"108\" rx=\"26\" fill=\"#0F172A\" stroke=\"#38BDF8\" stroke-width=\"4\"/>\n" +
                "  <path d=\"M40 30 L40 90 L55 75 L69 99 L79 93 L65 69 L86 66 Z\" fill=\"#F8FAFC\" stroke=\"#0F172A\" stroke-width=\"2\" stroke-linejoin=\"round\"/>\n" +
                "  <circle cx=\"92\" cy=\"36\" r=\"11\" fill=\"#22C55E\"/>\n" +
                "</svg>\n");

            File.WriteAllText(Path.Combine(pluginDir, "rules", "AGENTS.md"),
                "# AntiPilot PC Control (Global Plugin)\n\n" +
                "You have desktop mouse, keyboard, window, and screenshot control via the `antipilot-pc` MCP server (`pc_screenshot`, `pc_get_state`, `pc_mouse_*`, `pc_type_text`, `pc_key_press`, `pc_hotkey`, `pc_list_windows`, `pc_focus_window`, `pc_wait`).\n\n" +
                "- When the user asks you to control their PC, click on-screen UI, type into desktop apps, switch windows, or take a desktop screenshot, read and follow the `pc-control` skill.\n" +
                "- Always observe first with `pc_screenshot` (or `pc_get_state`) before clicking, and verify with a follow-up `pc_screenshot` after UI actions.\n" +
                "- If AntiPilot reports `Paused` or `EmergencyStopped`, stop immediately and ask the user to resume in AntiPilot.\n");

            File.WriteAllText(Path.Combine(pluginDir, "skills", "pc-control", "SKILL.md"),
                "---\n" +
                "name: pc-control\n" +
                "description: >-\n" +
                "  Control the user's desktop mouse, keyboard, and windows visually using the AntiPilot MCP tools.\n" +
                "  Use when the user asks you to click, type, drag, scroll, switch windows, or operate desktop applications.\n" +
                "---\n\n" +
                "# AntiPilot PC Control\n\n" +
                "Use the `antipilot-pc` MCP tools (`pc_screenshot`, `pc_get_state`, `pc_mouse_*`, `pc_type_text`, `pc_key_press`, `pc_hotkey`, `pc_list_windows`, `pc_focus_window`, `pc_wait`) to operate the desktop like a human with a mouse and keyboard.\n\n" +
                "## Workflow\n\n" +
                "1. **Observe first**: Call `pc_screenshot` (default `target: \"primary\"`, `drawCursor: true`) or `pc_get_state` before clicking.\n" +
                "2. **Focus & Act**: Prefer `pc_focus_window` or `pc_hotkey` when faster; use `pc_mouse_click` and `pc_type_text` cleanly.\n" +
                "3. **Verify**: Call `pc_wait` if needed and take a follow-up `pc_screenshot` after UI state changes.\n");

            targetPath = pluginDir;
            return true;
        }
        catch (Exception ex)
        {
            targetPath = ex.Message;
            return false;
        }
    }

    public static bool UpdateAntigravityPluginMcpPath(string exePath, bool allowGlobalFallback = false)
    {
        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pluginMcpPath = Path.Combine(userProfile, ".gemini", "config", "plugins", "antipilot", "mcp_config.json");

            if (File.Exists(pluginMcpPath))
            {
                var root = JsonNode.Parse(File.ReadAllText(pluginMcpPath)) as JsonObject;
                var servers = root?["mcpServers"] as JsonObject;
                var server = servers?["antipilot-pc"] as JsonObject;
                if (server is not null)
                {
                    server["command"] = exePath;
                    File.WriteAllText(pluginMcpPath, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    return true;
                }
            }

            if (!allowGlobalFallback)
                return false;

            string globalMcpPath = Path.Combine(userProfile, ".gemini", "config", "mcp_config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(globalMcpPath)!);
            JsonObject gRoot = File.Exists(globalMcpPath)
                ? (JsonNode.Parse(File.ReadAllText(globalMcpPath)) as JsonObject ?? new JsonObject())
                : new JsonObject();
            if (gRoot["mcpServers"] is not JsonObject gServers)
            {
                gServers = new JsonObject();
                gRoot["mcpServers"] = gServers;
            }
            gServers["antipilot-pc"] = new JsonObject
            {
                ["command"] = exePath,
                ["args"] = new JsonArray("--mcp")
            };
            File.WriteAllText(globalMcpPath, gRoot.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? GetAntigravityConfiguredExePath() => DetectAntigravityEnvironment().PluginCommand;

    public static void PerformUninstall(bool silent)
    {
        if (!silent)
        {
            var res = System.Windows.MessageBox.Show(
                "Uninstall AntiPilot PC Control from this PC?\n\nThis removes the AntiPilot application, shortcuts, and Windows startup entry.",
                "Uninstall AntiPilot",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (res != System.Windows.MessageBoxResult.Yes)
                return;
        }

        // Stop any other running AntiPilot processes
        int currentPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcessesByName("AntiPilot"))
        {
            try
            {
                if (proc.Id != currentPid)
                {
                    proc.Kill(entireProcessTree: false);
                    proc.WaitForExit(2000);
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        // Remove shortcuts (user & common)
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "AntiPilot.lnk"));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "AntiPilot.lnk"));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AntiPilot.lnk"));
        TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "AntiPilot.lnk"));

        // Remove startup and uninstall registry keys
        try { SetAutoStart(false); } catch { }
        TryDeleteUninstallKey(RegistryHive.CurrentUser);
        TryDeleteUninstallKey(RegistryHive.LocalMachine);

        // Schedule self-deletion of installed directory if inside Programs/ProgramFiles
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe) && IsInstalledCopy())
        {
            string installDir = Path.GetDirectoryName(exe)!;
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{installDir}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            Process.Start(psi);
        }

        if (!silent)
        {
            System.Windows.MessageBox.Show(
                "AntiPilot has been uninstalled.",
                "Uninstall Complete",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
    }

    private static void TryDeleteUninstallKey(RegistryHive hive)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            baseKey.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false);
        }
        catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public static void CreateShortcut(string shortcutPath, string targetPath, string arguments, string workingDir, string description)
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
            return;

        object shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic lnk = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                shell,
                new object[] { shortcutPath })!;
            lnk.TargetPath = targetPath;
            lnk.Arguments = arguments;
            lnk.WorkingDirectory = workingDir;
            lnk.Description = description;
            lnk.IconLocation = $"{targetPath},0";
            lnk.Save();
            Marshal.FinalReleaseComObject(lnk);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
