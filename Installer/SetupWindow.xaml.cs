using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Windows;
using AntiPilot.Services;

namespace AntiPilotSetup;

public partial class SetupWindow : Window
{
    private string _installedExePath = "";

    public SetupWindow(bool autoRun = false, bool allUsers = false, bool startMenu = true, bool desktop = true, bool autoStart = false, bool linkPlugin = true)
    {
        InitializeComponent();

        if (autoRun)
        {
            OptAllUsers.IsChecked = allUsers;
            OptCurrentUser.IsChecked = !allUsers;
            ChkStartMenu.IsChecked = startMenu;
            ChkDesktop.IsChecked = desktop;
            ChkAutoStart.IsChecked = autoStart;
            ChkLinkPlugin.IsChecked = linkPlugin;
            Loaded += async (_, _) => await RunInstallAsync(allUsers, startMenu, desktop, autoStart, linkPlugin);
        }
        else
        {
            bool existingAllUsers = File.Exists(Path.Combine(InstallManager.GetAllUsersInstallDir(), "AntiPilot.exe"));
            bool existingPerUser = File.Exists(Path.Combine(InstallManager.GetPerUserInstallDir(), "AntiPilot.exe"));
            if (existingAllUsers || existingPerUser)
            {
                bool preferAllUsers = existingAllUsers && !existingPerUser;
                OptAllUsers.IsChecked = preferAllUsers;
                OptCurrentUser.IsChecked = !preferAllUsers;
                ChkAutoStart.IsChecked = InstallManager.IsAutoStartEnabled();
                TxtSetupHeader.Text = "Update AntiPilot";
                TxtSetupSubheader.Text = $"Update existing installation to v{InstallManager.AppVersion}";
                BtnInstallAction.Content = "Update AntiPilot";
            }
        }
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        bool allUsers = OptAllUsers.IsChecked == true;
        bool startMenu = ChkStartMenu.IsChecked == true;
        bool desktop = ChkDesktop.IsChecked == true;
        bool autoStart = ChkAutoStart.IsChecked == true;
        bool linkPlugin = ChkLinkPlugin.IsChecked == true;

        if (allUsers && !IsElevated())
        {
            RelaunchElevated(allUsers, startMenu, desktop, autoStart, linkPlugin);
            return;
        }

        await RunInstallAsync(allUsers, startMenu, desktop, autoStart, linkPlugin);
    }

    public async Task RunInstallAsync(bool allUsers, bool startMenu, bool desktop, bool autoStart, bool linkPlugin)
    {
        StepOptions.Visibility = Visibility.Collapsed;
        StepProgress.Visibility = Visibility.Visible;

        try
        {
            string installDir = allUsers
                ? InstallManager.GetAllUsersInstallDir()
                : InstallManager.GetPerUserInstallDir();
            _installedExePath = Path.Combine(installDir, "AntiPilot.exe");

            TxtProgressStatus.Text = "Stopping any running AntiPilot instances...";
            InstallProgressBar.Value = 20;
            await Task.Run(StopRunningAntiPilot);

            TxtProgressStatus.Text = $"Installing files to {installDir}...";
            InstallProgressBar.Value = 50;
            bool uiAccessEnabled = await Task.Run(() =>
            {
                Directory.CreateDirectory(installDir);
                return InstallTargetExecutable(_installedExePath, allUsers);
            });

            TxtProgressStatus.Text = "Creating shortcuts and registering Windows app...";
            InstallProgressBar.Value = 82;
            await Task.Run(() => InstallManager.RegisterInstalledApp(
                installDir,
                _installedExePath,
                allUsers,
                startMenu,
                desktop,
                autoStart,
                linkPlugin));

            InstallProgressBar.Value = 100;
            TxtInstalledSummary.Text =
                $"Installed to {installDir}\n" +
                (uiAccessEnabled
                    ? "UIAccess enabled (cursor renders above Taskbar & Start Menu).\n"
                    : "") +
                "Registered in Start Menu & Windows Installed Apps (Add/Remove Programs).";

            StepProgress.Visibility = Visibility.Collapsed;
            StepDone.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            StepProgress.Visibility = Visibility.Collapsed;
            StepOptions.Visibility = Visibility.Visible;
            MessageBox.Show(this, $"Installation failed:\n{ex.Message}", "AntiPilot Setup",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public static void RunSilentInstall(bool allUsers, bool relaunch = false)
    {
        string installDir = allUsers
            ? InstallManager.GetAllUsersInstallDir()
            : InstallManager.GetPerUserInstallDir();
        string exePath = Path.Combine(installDir, "AntiPilot.exe");
        bool keepAutoStart = InstallManager.IsAutoStartEnabled();

        StopRunningAntiPilot();
        Directory.CreateDirectory(installDir);
        InstallTargetExecutable(exePath, allUsers);
        InstallManager.RegisterInstalledApp(
            installDir,
            exePath,
            allUsers,
            startMenuShortcut: true,
            desktopShortcut: false,
            autoStart: keepAutoStart,
            linkAntigravityPlugin: true);

        if (relaunch && File.Exists(exePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = installDir
            });
        }
    }

    private static void StopRunningAntiPilot()
    {
        foreach (var proc in Process.GetProcessesByName("AntiPilot"))
        {
            try
            {
                proc.Kill(entireProcessTree: false);
                proc.WaitForExit(3000);
            }
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private static bool InstallTargetExecutable(string destinationPath, bool allUsers)
    {
        var asm = Assembly.GetExecutingAssembly();
        if (allUsers && IsElevated() && asm.GetManifestResourceInfo("AntiPilot.UIAccess.exe") is not null)
        {
            ExtractResourceToFile(asm, "AntiPilot.UIAccess.exe", destinationPath);
            if (TrySignUiAccessExecutable(destinationPath))
            {
                return true;
            }
        }

        ExtractResourceToFile(asm, "AntiPilot.exe", destinationPath);
        return false;
    }

    private static void ExtractResourceToFile(Assembly asm, string logicalName, string destinationPath)
    {
        using Stream? stream = asm.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Embedded {logicalName} payload not found.");
        using var fs = File.Create(destinationPath);
        stream.CopyTo(fs);
    }

    private static bool TrySignUiAccessExecutable(string exePath)
    {
        try
        {
            string escaped = exePath.Replace("'", "''");
            string script = $@"
$ErrorActionPreference = 'Stop'
$subject = 'CN=AntiPilot Local UIAccess'
$cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object {{ $_.Subject -eq $subject -and $_.HasPrivateKey }} | Select-Object -First 1
if (-not $cert) {{
  $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation 'Cert:\LocalMachine\My' -NotAfter (Get-Date).AddYears(5)
}}
$rootStore = New-Object System.Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
$rootStore.Open('ReadWrite')
try {{
  $exists = $rootStore.Certificates.Find('FindByThumbprint', $cert.Thumbprint, $false)
  if ($exists.Count -eq 0) {{
    $pub = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    $rootStore.Add($pub)
  }}
}} finally {{
  $rootStore.Close()
}}
$sig = Set-AuthenticodeSignature -FilePath '{escaped}' -Certificate $cert -HashAlgorithm SHA256
if ($sig.Status -ne 'Valid') {{ exit 2 }}
";
            byte[] bytes = System.Text.Encoding.Unicode.GetBytes(script);
            string b64 = Convert.ToBase64String(bytes);
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {b64}",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            if (proc is null) return false;
            proc.WaitForExit(20000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private void RelaunchElevated(bool allUsers, bool startMenu, bool desktop, bool autoStart, bool linkPlugin)
    {
        string? setupExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(setupExe)) return;

        string args = $"--auto-install --all-users:{allUsers} --start-menu:{startMenu} --desktop:{desktop} --auto-start:{autoStart} --link-plugin:{linkPlugin}";
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = setupExe,
                Arguments = args,
                Verb = "runas",
                UseShellExecute = true
            });
            Application.Current.Shutdown();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User cancelled UAC
        }
    }

    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_installedExePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _installedExePath,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(_installedExePath)!
            });
        }
        Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
