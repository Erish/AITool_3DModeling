using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AITool.Modeling3D;

/// <summary>
/// Fluent theme tokens resolved from WinUI theme resources instead of
/// hardcoded colors (ui-ux-pro-max WinUI guidance: "Use WinUI theme
/// resources", Mica for the long-lived main window, Acrylic for
/// transient overlays). Callers re-resolve on ActualThemeChanged so
/// the system light/dark setting is followed live. The 3D viewport
/// and UV canvas stay dark in both themes, like other modeling tools.
/// Selection orange is kept as the app accent (design-system note in
/// design-system/aitool-3dmodeling/MASTER.md).
/// </summary>
internal static class FluentTheme
{
    public static Brush ResourceBrush(string key, Color fallback,
        bool isDark = true)
    {
        try
        {
            var resources = Application.Current.Resources;
            if (resources.ContainsKey(key) && resources[key] is Brush brush)
                return brush;
            // Theme resources live in the theme dictionaries; a plain
            // lookup on Application.Resources misses them.
            foreach (var themeKey in new[]
                     { isDark ? "Dark" : "Light", "Default" })
            {
                if (resources.ThemeDictionaries.TryGetValue(themeKey,
                        out var dictObject) &&
                    dictObject is ResourceDictionary dict &&
                    dict.ContainsKey(key) && dict[key] is Brush themed)
                    return themed;
            }
            foreach (var merged in resources.MergedDictionaries)
            {
                foreach (var themeKey in new[]
                         { isDark ? "Dark" : "Light", "Default" })
                {
                    if (merged.ThemeDictionaries.TryGetValue(themeKey,
                            out var dictObject) &&
                        dictObject is ResourceDictionary dict &&
                        dict.ContainsKey(key) && dict[key] is Brush themed)
                        return themed;
                }
                if (merged.ContainsKey(key) && merged[key] is Brush brush2)
                    return brush2;
            }
        }
        catch
        {
            // Fall through to the fallback color.
        }
        return new SolidColorBrush(fallback);
    }

    public static Brush PanelBackground(bool isDark) => ResourceBrush(
        "LayerFillColorDefaultBrush",
        isDark ? Color.FromArgb(255, 51, 51, 51)
               : Color.FromArgb(255, 243, 243, 243), isDark);

    public static Brush CardBackground(bool isDark) => ResourceBrush(
        "CardBackgroundFillColorDefaultBrush",
        isDark ? Color.FromArgb(255, 62, 62, 62)
               : Color.FromArgb(255, 255, 255, 255), isDark);

    public static Brush CardStroke(bool isDark) => ResourceBrush(
        "CardStrokeColorDefaultBrush",
        isDark ? Color.FromArgb(40, 255, 255, 255)
               : Color.FromArgb(35, 0, 0, 0), isDark);

    /// <summary>
    /// In-app acrylic for the floating viewport panels. WinUI 3's
    /// AcrylicBrush only samples the host backdrop, so in-app acrylic
    /// comes from the AcrylicInAppFillColorDefaultBrush theme
    /// resource (resolved through the theme dictionaries above).
    /// </summary>
    public static Brush OverlayBackground(bool isDark) => ResourceBrush(
        "AcrylicInAppFillColorDefaultBrush",
        isDark ? Color.FromArgb(215, 45, 45, 48)
               : Color.FromArgb(215, 249, 249, 249), isDark);

    public static Brush PrimaryText(bool isDark) => ResourceBrush(
        "TextFillColorPrimaryBrush",
        isDark ? Colors.White : Color.FromArgb(255, 27, 27, 27));

    public static Brush SecondaryText(bool isDark) => ResourceBrush(
        "TextFillColorSecondaryBrush",
        isDark ? Color.FromArgb(255, 197, 197, 197)
               : Color.FromArgb(255, 93, 93, 93), isDark);

    /// <summary>Selection / active accent, matching the viewport highlight.</summary>
    public static Brush Accent { get; } =
        new SolidColorBrush(Color.FromArgb(255, 240, 140, 40));

    public static Style? AccentButtonStyle
    {
        get
        {
            try
            {
                var resources = Application.Current.Resources;
                if (resources.ContainsKey("AccentButtonStyle") &&
                    resources["AccentButtonStyle"] is Style style)
                    return style;
            }
            catch
            {
                // Default button styling applies.
            }
            return null;
        }
    }

    /// <summary>Tabular numeric font for counts and status readouts.</summary>
    public static FontFamily NumericFont { get; } =
        new("Cascadia Mono, Consolas, Yu Gothic UI");
}
