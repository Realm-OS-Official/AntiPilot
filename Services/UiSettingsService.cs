using System.IO;
using System.Text.Json;

namespace AntiPilot.Services;

public sealed class UiSettings
{
    public bool IsDark { get; set; } = true;
    public bool OnboardingSeen { get; set; }
    public bool SeparateAiCursor { get; set; } = true;
    public bool AllowMouse { get; set; } = true;
    public bool AllowKeyboard { get; set; } = true;
    public bool AllowScreenshots { get; set; } = true;
    public bool AllowWindowControl { get; set; } = true;
    public bool ShowClickIndicator { get; set; } = true;
}

public static class UiSettingsService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AntiPilot",
        "ui-settings.json");

    public static UiSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(SettingsPath)) ?? new UiSettings();
            }
        }
        catch { }
        return new UiSettings();
    }

    public static void Save(UiSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(
                SettingsPath,
                JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
