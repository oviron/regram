// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Tau.Core;
using Telegram.Td.Api;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
#if WINUI3
using AcrylicBrush = Microsoft.UI.Xaml.Media.AcrylicBrush;
#else
using AcrylicBrush = Windows.UI.Xaml.Media.AcrylicBrush;
#endif

#nullable enable

namespace Telegram.Tau.Themes
{
    /// <summary>
    /// OLED mode on top of the dark theme. Nothing in AppSettings.Appearance is changed while it
    /// is on: NightModeService forces dark, Theme recolours the dark dictionary after the fact and
    /// the backdrop and wallpaper are suppressed where they are drawn. The appearance settings are
    /// still snapshotted when it turns on, so whatever slipped through the theme lock in between is
    /// put back when it turns off.
    /// </summary>
    public static class TauOledService
    {
        public const string PendingSnapshot = "pending";

        private const uint Background = 0x000000;
        private const uint SurfacePrimary = 0x0E0E10;
        private const uint SurfaceSecondary = 0x16161A;
        private const uint Foreground = 0xFFFFFF;

        // Dark theme keys, all of ThemeValueKind.Color in ThemeDefaults.Dark. Anything the
        // dictionary does not hold, or holds as another brush type, is skipped rather than added.
        private static readonly (string Key, uint Color)[] SolidKeys =
        {
            // Lists, chat, panes and page chrome.
            ("ApplicationPageBackgroundThemeBrush", Background),
            ("ChatPageBackgroundBrush", Background),
            ("PageHeaderBackgroundBrush", Background),
            ("PageSubHeaderBackgroundBrush", Background),
            ("PageBackgroundDarkBrush", Background),
            ("SystemControlPageBackgroundChromeLowBrush", Background),
            ("SystemControlBackgroundAltHighBrush", Background),
            ("SolidBackgroundFillColorBaseBrush", Background),
            ("SolidBackgroundFillColorBaseAltBrush", Background),

            // Cards (SettingsItemBackground aliases CardBackgroundFillColorDefaultBrush), dialogs.
            ("CardBackgroundFillColorDefaultBrush", SurfacePrimary),
            ("ContentDialogBackground", SurfacePrimary),
            ("PageTitleBackgroundBrush", SurfacePrimary),
            ("SolidBackgroundFillColorSecondaryBrush", SurfacePrimary),
            ("SystemControlBackgroundChromeMediumBrush", SurfacePrimary),
            ("LayerFillColorDefaultBrush", SurfacePrimary),

            ("CardBackgroundFillColorSecondaryBrush", SurfaceSecondary),
            ("SolidBackgroundFillColorTertiaryBrush", SurfaceSecondary),
            ("SolidBackgroundFillColorQuarternaryBrush", SurfaceSecondary),
            ("SystemControlPageBackgroundChromeMediumLowBrush", SurfaceSecondary),
            ("SystemControlBackgroundChromeMediumLowBrush", SurfaceSecondary),
            ("PageHeaderBorderBrush", SurfaceSecondary),
            ("TelegramSeparatorMediumBrush", SurfaceSecondary),
        };

        private static readonly string[] ForegroundKeys =
        {
            "TextFillColorPrimaryBrush",
            "SystemControlForegroundBaseHighBrush",
            "SystemControlPageTextBaseHighBrush",
            "PageHeaderForegroundBrush",
        };

        // Acrylic in ThemeDefaults.Dark: pinned to their fallback, so no material shows through.
        private static readonly (string Key, uint Color)[] AcrylicKeys =
        {
            ("NavigationViewDefaultPaneBackground", Background),
            ("NavigationViewTopPaneBackground", Background),
            ("AcrylicBackgroundFillColorDefaultBrush", SurfacePrimary),
            ("AcrylicInAppFillColorDefaultBrush", SurfacePrimary),
        };

        private static readonly bool ForegroundAccessible =
            TauOledState.MeetsWcagAA(Foreground, Background)
            && TauOledState.MeetsWcagAA(Foreground, SurfacePrimary)
            && TauOledState.MeetsWcagAA(Foreground, SurfaceSecondary);

        private static readonly Td.Api.Background Wallpaper =
            new(0, false, true, string.Empty, null, new BackgroundTypeFill(new BackgroundFillSolid((int)Background)));

        private static readonly object Gate = new();
        private static readonly object Marker = new();
        private static bool _applied;
        private static string? _snapshot;

        // Window roots this service took off the backdrop, so a root's own background is never
        // cleared by mistake.
        private static readonly ConditionalWeakTable<Control, object> Suppressed = new();

        // First touched by Theme while the first window is built, so this is the state the app
        // started in, from settings read synchronously in App(), before anything can toggle it.
        static TauOledService()
        {
            var current = TauSettings.Current;
            _applied = current.OledModeEnabled;
            _snapshot = IsReal(current.OledPreviousThemeSnapshot) ? current.OledPreviousThemeSnapshot : null;
        }

        public static bool IsEnabled => TauSettings.Current.OledModeEnabled;

        public static bool CanChangeTheme => TauOledState.CanChangeTheme(TauSettings.Current);

        #region Snapshot

        public static string CaptureSnapshot()
        {
            var appearance = AppSettings.Appearance;
            return string.Join("|", "1",
                ((int)appearance.RequestedTheme).ToString(CultureInfo.InvariantCulture),
                ((int)appearance.NightMode).ToString(CultureInfo.InvariantCulture),
                appearance.ForceNightMode ? "1" : "0");
        }

        private static bool IsReal(string? snapshot) => !string.IsNullOrEmpty(snapshot) && snapshot != PendingSnapshot;

        private static bool TryRestoreSnapshot(string? snapshot)
        {
            var parts = snapshot?.Split('|');
            if (parts is not { Length: 4 } || parts[0] != "1"
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int theme)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int nightMode)
                || !Enum.IsDefined(typeof(TelegramTheme), theme)
                || !Enum.IsDefined(typeof(NightMode), nightMode)
                || parts[3] is not ("0" or "1"))
            {
                return false;
            }

            var appearance = AppSettings.Appearance;
            if ((int)appearance.RequestedTheme != theme) appearance.RequestedTheme = (TelegramTheme)theme;
            if ((int)appearance.NightMode != nightMode) appearance.NightMode = (NightMode)nightMode;
            if (appearance.ForceNightMode != (parts[3] == "1")) appearance.ForceNightMode = parts[3] == "1";
            return true;
        }

        /// <summary>
        /// Called by NightModeService before it computes the theme. Persists the snapshot of a
        /// fresh "pending" enable, and restores it on the way out. On a transition, also puts the
        /// backdrop and the wallpapers of every window in line with the new state.
        /// </summary>
        public static void Sync()
        {
            bool changed;

            lock (Gate)
            {
                var current = TauSettings.Current;
                if (current.OledModeEnabled)
                {
                    if (!IsReal(current.OledPreviousThemeSnapshot))
                    {
                        // Captured before any override, as nothing in the settings is overridden.
                        var captured = _snapshot ?? CaptureSnapshot();
                        TauSettings.TryUpdate(s => s.OledModeEnabled && !IsReal(s.OledPreviousThemeSnapshot)
                            ? s with { OledPreviousThemeSnapshot = captured }
                            : s);
                        _snapshot = captured;
                    }
                    else
                    {
                        _snapshot = current.OledPreviousThemeSnapshot;
                    }

                    changed = !_applied;
                    _applied = true;
                }
                else
                {
                    if (_applied && !TryRestoreSnapshot(_snapshot))
                    {
                        Logger.Error("OLED: no theme snapshot to restore");
                    }

                    changed = _applied;
                    _applied = false;
                    _snapshot = null;
                }
            }

            if (changed)
            {
                Refresh();
            }
        }

        private static void Refresh()
        {
#if !WINUI3
            _ = WindowContext.ForEachAsync(window => window.UpdateBackdropMaterial());
#endif

            // The dark dictionary is only rewritten when dark is the theme being shown, so on the
            // way out it would keep the OLED colours for a later switch that does not rewrite it.
            _ = WindowContext.ForEachAsync(window =>
            {
                window.Theme.Update(ElementTheme.Dark);
                window.ReapplyChatTheme();
            });

            // ChatBackgroundControl re-resolves its wallpaper on this, and the override is
            // decided there.
            foreach (var session in LifetimeService.Current.Items)
            {
                var clientService = session.ClientService;
                session.Aggregator.Publish(new UpdateDefaultBackground(false, clientService.GetDefaultBackground(false)));
                session.Aggregator.Publish(new UpdateDefaultBackground(true, clientService.GetDefaultBackground(true)));
            }
        }

        #endregion

        #region Hooks

        /// <summary>Recolours the dark dictionary Theme has just written. A no-op otherwise.</summary>
        public static void Apply(TelegramTheme requested, ResourceDictionary target)
        {
            if (requested != TelegramTheme.Dark || !IsEnabled)
            {
                return;
            }

            foreach (var (key, color) in SolidKeys)
            {
                SetSolid(target, key, color);
            }

            Debug.Assert(ForegroundAccessible, "OLED foreground fails WCAG AA");
            if (ForegroundAccessible)
            {
                foreach (var key in ForegroundKeys)
                {
                    SetSolid(target, key, Foreground);
                }
            }

            foreach (var (key, rgb) in AcrylicKeys)
            {
                if (target.TryGetValue(key, out object value) && value is AcrylicBrush brush)
                {
                    var color = ToColor(rgb);
                    brush.TintColor = color;
                    brush.TintOpacity = 1;
                    brush.FallbackColor = color;
                    brush.AlwaysUseFallback = true;
                }
            }
        }

        /// <summary>A solid black fill in place of the wallpaper, pattern or gradient.</summary>
        public static bool TrySuppressWallpaper(out Td.Api.Background background)
        {
            background = Wallpaper;
            return TauOledState.ShouldDisableBackdropAndWallpapers(TauSettings.Current);
        }

#if !WINUI3
        /// <summary>
        /// Takes <paramref name="root"/> off Mica and paints it black while OLED is on. Gives back
        /// a root it painted, and returns false so the caller applies the backdrop as usual.
        /// </summary>
        public static bool TrySuppressBackdrop(Control root)
        {
            if (TauOledState.ShouldDisableBackdropAndWallpapers(TauSettings.Current))
            {
                Microsoft.UI.Xaml.Controls.BackdropMaterial.SetApplyToRootOrPageBackground(root, false);
                root.Background = new SolidColorBrush(ToColor(Background));
                Suppressed.AddOrUpdate(root, Marker);
                return true;
            }

            if (Suppressed.TryGetValue(root, out _))
            {
                Suppressed.Remove(root);
                root.ClearValue(Control.BackgroundProperty);
            }

            return false;
        }
#endif

        #endregion

        private static void SetSolid(ResourceDictionary target, string key, uint rgb)
        {
            if (target.TryGetValue(key, out object value) && value is SolidColorBrush brush)
            {
                brush.Color = ToColor(rgb);
            }
        }

        private static Color ToColor(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}
