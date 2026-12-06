using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AntiPilot.Services;

public sealed class UpdateSettings
{
    public string GitHubRepo { get; set; } = "";
    public bool CheckDaily { get; set; } = true;
    public DateTime? LastCheckedUtc { get; set; }
}

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string LatestVersion,
    string CurrentVersion,
    string? AssetName,
    string? DownloadUrl,
    string? ReleasePageUrl,
    string? ReleaseNotes);

public static class UpdateService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AntiPilot",
        "update-settings.json");

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AntiPilot", InstallManager.AppVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static UpdateSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(SettingsPath)) ?? new UpdateSettings();
            }
        }
        catch { }
        return new UpdateSettings();
    }

    public static void SaveSettings(UpdateSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static string? NormalizeRepo(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = input.Trim();
        if (s.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            s = s["https://github.com/".Length..];
        else if (s.StartsWith("http://github.com/", StringComparison.OrdinalIgnoreCase))
            s = s["http://github.com/".Length..];

        s = s.Trim('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];

        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        return $"{parts[0]}/{parts[1]}";
    }

    public static bool ShouldCheckDaily(UpdateSettings settings)
    {
        if (!settings.CheckDaily) return false;
        if (NormalizeRepo(settings.GitHubRepo) is null) return false;
        if (!settings.LastCheckedUtc.HasValue) return true;
        return (DateTime.UtcNow - settings.LastCheckedUtc.Value).TotalHours >= 24;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(string? repoInput = null, CancellationToken ct = default)
    {
        var settings = LoadSettings();
        string? repo = NormalizeRepo(repoInput ?? settings.GitHubRepo);
        if (repo is null)
        {
            throw new InvalidOperationException("No GitHub repository configured (expected 'owner/repo').");
        }

        string url = $"https://api.github.com/repos/{repo}/releases/latest";
        using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
        string htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? (htmlEl.GetString() ?? "") : "";
        string body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";

        string? assetName = null;
        string? downloadUrl = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string dl = asset.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dl)) continue;

                if (name.Equals("AntiPilotSetup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    downloadUrl = dl;
                    break;
                }
                if (downloadUrl is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    downloadUrl = dl;
                }
            }
        }

        settings.LastCheckedUtc = DateTime.UtcNow;
        SaveSettings(settings);

        bool isNewer = IsNewerVersion(tagName, InstallManager.AppVersion, out string normalizedLatest);
        return new UpdateCheckResult(
            UpdateAvailable: isNewer,
            LatestVersion: normalizedLatest,
            CurrentVersion: InstallManager.AppVersion,
            AssetName: assetName,
            DownloadUrl: downloadUrl,
            ReleasePageUrl: htmlUrl,
            ReleaseNotes: body);
    }

    public static async Task DownloadAndRunInstallerAsync(
        string downloadUrl,
        bool isAllUsersInstall,
        CancellationToken ct = default)
    {
        string tempSetup = Path.Combine(Path.GetTempPath(), "AntiPilotSetup-update.exe");
        using (var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(tempSetup);
            await src.CopyToAsync(dst, ct).ConfigureAwait(false);
        }

        string args = isAllUsersInstall ? "--silent --all-users --relaunch" : "--silent --relaunch";
        var psi = new ProcessStartInfo
        {
            FileName = tempSetup,
            Arguments = args,
            UseShellExecute = true
        };
        if (isAllUsersInstall && !ElevationService.IsCurrentProcessElevated())
        {
            psi.Verb = "runas";
        }
        Process.Start(psi);
    }

    public static bool IsInstalledInProgramFiles()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        string dir = Path.GetFullPath(Path.GetDirectoryName(exe) ?? "").TrimEnd('\\');
        return dir.Equals(Path.GetFullPath(InstallManager.GetAllUsersInstallDir()).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNewerVersion(string tag, string current, out string normalizedLatest)
    {
        string cleanTag = tag.Trim().TrimStart('v', 'V');
        int dash = cleanTag.IndexOf('-');
        if (dash > 0) cleanTag = cleanTag[..dash];
        normalizedLatest = cleanTag;

        if (Version.TryParse(cleanTag, out var latestVer) && Version.TryParse(current, out var curVer))
        {
            return latestVer > curVer;
        }
        return !string.IsNullOrWhiteSpace(cleanTag) &&
               !string.Equals(cleanTag, current, StringComparison.OrdinalIgnoreCase);
    }
}
