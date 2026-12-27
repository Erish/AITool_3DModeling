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
    public static Brush ResourceBrush(string key, Color fallback)
    {
        try
        {
            var resources = Application.Current.Resources;
            if (resources.ContainsKey(key) && resources[key] is Brush brush)
                return brush;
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
               : Color.FromArgb(255, 243, 243, 243));

    public static Brush CardBackground(bool isDark) => ResourceBrush(
        "CardBackgroundFillColorDefaultBrush",
        isDark ? Color.FromArgb(255, 62, 62, 62)
               : Color.FromArgb(255, 255, 255, 255));

    public static Brush CardStroke(bool isDark) => ResourceBrush(
        "CardStrokeColorDefaultBrush",
        isDark ? Color.FromArgb(40, 255, 255, 255)
               : Color.FromArgb(35, 0, 0, 0));

    /// <summary>Acrylic for floating viewport panels (transient surfaces).</summary>
    public static Brush OverlayBackground(bool isDark) => ResourceBrush(
        "AcrylicInAppFillColorDefaultBrush",
        isDark ? Color.FromArgb(215, 45, 45, 48)
               : Color.FromArgb(215, 249, 249, 249));

    public static Brush PrimaryText(bool isDark) => ResourceBrush(
        "TextFillColorPrimaryBrush",
        isDark ? Colors.White : Color.FromArgb(255, 27, 27, 27));

    public static Brush SecondaryText(bool isDark) => ResourceBrush(
        "TextFillColorSecondaryBrush",
        isDark ? Color.FromArgb(255, 197, 197, 197)
               : Color.FromArgb(255, 93, 93, 93));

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
