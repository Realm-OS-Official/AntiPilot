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
            SetBrush(resources, "WinBg", "#202020");
            SetBrush(resources, "WinNavBg", "#1C1C1C");
            SetBrush(resources, "WinCardBg", "#2B2B2B");
            SetBrush(resources, "WinCardAltBg", "#323232");
            SetBrush(resources, "WinHoverBg", "#383838");
            SetBrush(resources, "WinBorder", "#3A3A3A");
            SetBrush(resources, "WinDivider", "#303030");

            SetBrush(resources, "WinAccent", "#60CDFF");
            SetBrush(resources, "WinAccentHover", "#56BBEB");
            SetBrush(resources, "WinOnAccent", "#000000");
            SetBrush(resources, "WinAccentSubtle", "#263A47");

            SetBrush(resources, "WinSuccess", "#6CCB5F");
            SetBrush(resources, "WinSuccessBg", "#1F3022");
            SetBrush(resources, "WinSuccessFg", "#DDF7D9");

            SetBrush(resources, "WinCaution", "#FCE100");
            SetBrush(resources, "WinCautionBg", "#352F1A");
            SetBrush(resources, "WinCautionFg", "#FFF4CE");

            SetBrush(resources, "WinCritical", "#C42B1C");
            SetBrush(resources, "WinCriticalBg", "#3B1D1D");
            SetBrush(resources, "WinCriticalFg", "#FDE7E9");

            SetBrush(resources, "WinTextPrimary", "#FFFFFF");
            SetBrush(resources, "WinTextSecondary", "#B6B6B6");
        }
        else
        {
            SetBrush(resources, "WinBg", "#F3F3F3");
            SetBrush(resources, "WinNavBg", "#EEEEEE");
            SetBrush(resources, "WinCardBg", "#FFFFFF");
            SetBrush(resources, "WinCardAltBg", "#F6F6F6");
            SetBrush(resources, "WinHoverBg", "#EAEAEA");
            SetBrush(resources, "WinBorder", "#E2E2E2");
            SetBrush(resources, "WinDivider", "#E5E5E5");

            SetBrush(resources, "WinAccent", "#0067C0");
            SetBrush(resources, "WinAccentHover", "#005A9E");
            SetBrush(resources, "WinOnAccent", "#FFFFFF");
            SetBrush(resources, "WinAccentSubtle", "#E6F2FB");

            SetBrush(resources, "WinSuccess", "#0F7B0F");
            SetBrush(resources, "WinSuccessBg", "#DFF6DD");
            SetBrush(resources, "WinSuccessFg", "#0F5B0F");

            SetBrush(resources, "WinCaution", "#9D5D00");
            SetBrush(resources, "WinCautionBg", "#FFF4CE");
            SetBrush(resources, "WinCautionFg", "#6B3F00");

            SetBrush(resources, "WinCritical", "#C42B1C");
            SetBrush(resources, "WinCriticalBg", "#FDE7E9");
            SetBrush(resources, "WinCriticalFg", "#8C1911");

            SetBrush(resources, "WinTextPrimary", "#1A1A1A");
            SetBrush(resources, "WinTextSecondary", "#5C5C5C");
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var color = (WpfColor)WpfColorConverter.ConvertFromString(hex);
        resources[key] = new SolidColorBrush(color);
    }
}
