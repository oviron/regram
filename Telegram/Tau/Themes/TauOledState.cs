// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using Telegram.Tau.Core;

#nullable enable

namespace Telegram.Tau.Themes
{
    public static class TauOledState
    {
        public const string OledBackgroundHex = "#000000";
        public const string OledSurfacePrimaryHex = "#0E0E10";
        public const string OledSurfaceSecondaryHex = "#16161A";
        public const double MinWcagContrastRatio = 4.5;

        /// <summary>WCAG relative luminance of an sRGB color encoded as 0xRRGGBB; ignores alpha.</summary>
        public static double RelativeLuminance(uint rgb) =>
            0.2126 * Linearize((rgb >> 16) & 0xFF)
            + 0.7152 * Linearize((rgb >> 8) & 0xFF)
            + 0.0722 * Linearize(rgb & 0xFF);

        private static double Linearize(uint channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        public static double ComputeContrastRatio(uint rgb1, uint rgb2)
        {
            var first = RelativeLuminance(rgb1);
            var second = RelativeLuminance(rgb2);
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }

        public static bool MeetsWcagAA(uint fg, uint bg) => ComputeContrastRatio(fg, bg) >= MinWcagContrastRatio;

        public static TauSettingsSnapshot EnableOled(TauSettingsSnapshot current, string? currentThemeSnapshot)
        {
            ArgumentNullException.ThrowIfNull(current);
            return current.OledModeEnabled ? current : current with
            {
                OledModeEnabled = true,
                OledPreviousThemeSnapshot = currentThemeSnapshot,
            };
        }

        public static (TauSettingsSnapshot Updated, string? ThemeToRestore) DisableOled(TauSettingsSnapshot current)
        {
            ArgumentNullException.ThrowIfNull(current);
            return (current with { OledModeEnabled = false, OledPreviousThemeSnapshot = null },
                current.OledPreviousThemeSnapshot);
        }

        public static bool CanChangeTheme(TauSettingsSnapshot current) => !current.OledModeEnabled;

        public static bool ShouldDisableBackdropAndWallpapers(TauSettingsSnapshot current) => current.OledModeEnabled;
    }
}
