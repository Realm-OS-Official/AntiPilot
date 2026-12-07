using System.Windows;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;

namespace AntiPilot.UI.Theme;

public static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;

    public static void ApplyTheme(ResourceDictionary resources, bool dark)
    {
        IsDark = dark;
        if (dark)
        {
            // Antigravity Obsidian Dark Palette
            SetBrush(resources, "WinBg", "#0B0D12");
            SetBrush(resources, "WinNavBg", "#0F1117");
            SetBrush(resources, "WinCardBg", "#141720");
            SetBrush(resources, "WinCardAltBg", "#1A1E29");
            SetBrush(resources, "WinHoverBg", "#212634");
            SetBrush(resources, "WinBorder", "#242A38");
            SetBrush(resources, "WinDivider", "#1C202B");

            SetBrush(resources, "WinAccent", "#FFFFFF");
            SetBrush(resources, "WinAccentHover", "#E2E8F0");
            SetBrush(resources, "WinOnAccent", "#0B0D12");
            SetBrush(resources, "WinAccentSubtle", "#192236");
            SetBrush(resources, "WinBrandBlue", "#3B82F6");

            SetBrush(resources, "WinSuccess", "#34D399");
            SetBrush(resources, "WinSuccessBg", "#0E221B");
            SetBrush(resources, "WinSuccessFg", "#A7F3D0");

            SetBrush(resources, "WinCaution", "#FBBF24");
            SetBrush(resources, "WinCautionBg", "#261E0E");
            SetBrush(resources, "WinCautionFg", "#FDE68A");

            SetBrush(resources, "WinCritical", "#EF4444");
            SetBrush(resources, "WinCriticalBg", "#291216");
            SetBrush(resources, "WinCriticalFg", "#FECACA");

            SetBrush(resources, "WinTextPrimary", "#F8FAFC");
            SetBrush(resources, "WinTextSecondary", "#94A3B8");
        }
        else
        {
            // Antigravity Crisp Light Canvas
            SetBrush(resources, "WinBg", "#FFFFFF");
            SetBrush(resources, "WinNavBg", "#FAFAFB");
            SetBrush(resources, "WinCardBg", "#F8F9FA");
            SetBrush(resources, "WinCardAltBg", "#F1F3F5");
            SetBrush(resources, "WinHoverBg", "#EAECEF");
            SetBrush(resources, "WinBorder", "#E5E7EB");
            SetBrush(resources, "WinDivider", "#ECEEF2");

            SetBrush(resources, "WinAccent", "#111111");
            SetBrush(resources, "WinAccentHover", "#27272A");
            SetBrush(resources, "WinOnAccent", "#FFFFFF");
            SetBrush(resources, "WinAccentSubtle", "#EEF2FF");
            SetBrush(resources, "WinBrandBlue", "#2563EB");

            SetBrush(resources, "WinSuccess", "#10B981");
            SetBrush(resources, "WinSuccessBg", "#ECFDF5");
            SetBrush(resources, "WinSuccessFg", "#065F46");

            SetBrush(resources, "WinCaution", "#D97706");
            SetBrush(resources, "WinCautionBg", "#FFFBEB");
            SetBrush(resources, "WinCautionFg", "#92400E");

            SetBrush(resources, "WinCritical", "#DC2626");
            SetBrush(resources, "WinCriticalBg", "#FEF2F2");
            SetBrush(resources, "WinCriticalFg", "#991B1B");

            SetBrush(resources, "WinTextPrimary", "#111111");
            SetBrush(resources, "WinTextSecondary", "#5F6368");
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var color = (WpfColor)WpfColorConverter.ConvertFromString(hex);
        resources[key] = new SolidColorBrush(color);
    }
}
