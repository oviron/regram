// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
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
using AppAcrylicBrush = Microsoft.UI.Xaml.Media.AcrylicBrush;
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
        private const uint ForegroundSecondary = 0xC4C4CC;
        private const uint ForegroundTertiary = 0xA1A1AA;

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

        // Secondary text a custom dark theme may have made too dark for the OLED surfaces. Kept
        // as it is when it reads well enough on the lightest of them, replaced otherwise. Disabled
        // text (BaseMediumLow, TextFillColorDisabled) is left alone, as WCAG exempts it.
        private static readonly (string Key, uint Color)[] SecondaryForegroundKeys =
        {
            ("TextFillColorSecondaryBrush", ForegroundSecondary),
            ("SystemControlForegroundBaseMediumHighBrush", ForegroundSecondary),
            ("TextFillColorTertiaryBrush", ForegroundTertiary),
            ("SystemControlForegroundBaseMediumBrush", ForegroundTertiary),
            ("SystemControlPageTextBaseMediumBrush", ForegroundTertiary),
            ("SystemControlDescriptionTextForegroundBrush", ForegroundTertiary),
        };

        // Every acrylic in the dark dictionary is pinned to its fallback, so no material shows
        // through. These get an OLED colour too; any other one on a neutral dark grey (flyouts,
        // command bars, tooltips, teaching tips) gets SurfacePrimary, and the rest (accent,
        // inverse) keep their own fallback. Theme.Update rewrites all of it when OLED goes off.
        private static readonly (string Key, uint Color)[] AcrylicKeys =
        {
            ("NavigationViewDefaultPaneBackground", Background),
            ("NavigationViewTopPaneBackground", Background),
            ("AcrylicBackgroundFillColorDefaultBrush", SurfacePrimary),
            ("AcrylicInAppFillColorDefaultBrush", SurfacePrimary),
        };

        // App.xaml owns these MUX brushes separately from the brushes rebuilt by Theme.Update.
        private static readonly string[] AppAcrylicKeys =
        {
            "MenuFlyoutPresenterInAppBackground",
            "AcrylicToastFillColorBaseBrush",
            "PageSubHeaderBackgroundBrush2",
        };

        // Keep each window's XAML objects on their UI thread until OLED is switched off.
        [ThreadStatic]
        private static Dictionary<AppAcrylicBrush, (Color Tint, Color Fallback, double Opacity, double? Luminosity)>? _appAcrylics;

        private static readonly bool ForegroundAccessible =
            TauOledState.MeetsWcagAA(Foreground, Background)
            && TauOledState.MeetsWcagAA(Foreground, SurfacePrimary)
            && TauOledState.MeetsWcagAA(Foreground, SurfaceSecondary)
            && TauOledState.MeetsWcagAA(ForegroundSecondary, SurfaceSecondary)
            && TauOledState.MeetsWcagAA(ForegroundTertiary, SurfaceSecondary);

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

        // v2 adds what each base wears (built-in variant, preset or theme file), which the themes
        // page changes without going through the base theme. v1 is still read.
        public static string CaptureSnapshot()
        {
            var appearance = AppSettings.Appearance;
            return string.Join("|", "2",
                ((int)appearance.RequestedTheme).ToString(CultureInfo.InvariantCulture),
                ((int)appearance.NightMode).ToString(CultureInfo.InvariantCulture),
                appearance.ForceNightMode ? "1" : "0",
                FormatWorn(appearance.GetWorn(TelegramTheme.Light)),
                FormatWorn(appearance.GetWorn(TelegramTheme.Dark)));
        }

        private static string FormatWorn(ThemeIdentity? identity)
        {
            return identity == null
                ? string.Empty
                : string.Join(":",
                    ((int)identity.Kind).ToString(CultureInfo.InvariantCulture),
                    ((int)identity.Type).ToString(CultureInfo.InvariantCulture),
                    Uri.EscapeDataString(identity.Id ?? string.Empty));
        }

        private static bool TryParseWorn(string value, out ThemeIdentity? identity)
        {
            identity = null;
            if (value.Length == 0)
            {
                return true;
            }

            var parts = value.Split(':');
            if (parts.Length != 3
                || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kind)
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type)
                || !Enum.IsDefined(typeof(ThemeKind), kind)
                || !Enum.IsDefined(typeof(TelegramThemeType), type))
            {
                return false;
            }

            identity = new ThemeIdentity((ThemeKind)kind, Uri.UnescapeDataString(parts[2]), (TelegramThemeType)type);
            return true;
        }

        private static bool IsReal(string? snapshot) => !string.IsNullOrEmpty(snapshot) && snapshot != PendingSnapshot;

        private static bool TryRestoreSnapshot(string? snapshot)
        {
            var parts = snapshot?.Split('|');
            if (parts is not (["1", _, _, _] or ["2", _, _, _, _, _])
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int theme)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int nightMode)
                || !Enum.IsDefined(typeof(TelegramTheme), theme)
                || !Enum.IsDefined(typeof(NightMode), nightMode)
                || parts[3] is not ("0" or "1"))
            {
                return false;
            }

            ThemeIdentity? light = null, dark = null;
            if (parts.Length == 6 && (!TryParseWorn(parts[4], out light) || !TryParseWorn(parts[5], out dark)))
            {
                return false;
            }

            var appearance = AppSettings.Appearance;
            RestoreWorn(appearance, TelegramTheme.Light, light);
            RestoreWorn(appearance, TelegramTheme.Dark, dark);

            if ((int)appearance.RequestedTheme != theme) appearance.RequestedTheme = (TelegramTheme)theme;
            if ((int)appearance.NightMode != nightMode) appearance.NightMode = (NightMode)nightMode;
            if (appearance.ForceNightMode != (parts[3] == "1")) appearance.ForceNightMode = parts[3] == "1";
            return true;
        }

        // Wears again what a base wore when OLED went on, if something got past the lock since. A
        // chat theme preset cannot be worn again without its colours, which only the chat has.
        private static void RestoreWorn(AppearanceSettings appearance, TelegramTheme requested, ThemeIdentity? identity)
        {
            if (identity == null || appearance.GetWorn(requested) == identity)
            {
                return;
            }

            if (identity.Kind == ThemeKind.Variant)
            {
                appearance.WearVariant(identity.Type, identity.Id, null, false);
            }
            else if (identity.Kind == ThemeKind.File)
            {
                appearance.WearThemeFile(requested, AppearanceSettings.GetThemeFilePath(identity.Id), false);
            }
            else
            {
                appearance.WearPreset(requested, identity.Id, null);
            }

            if (appearance.GetWorn(requested) != identity)
            {
                Logger.Error($"OLED: could not wear {identity.Kind} {identity.Id} on {requested} again");
            }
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
                SyncFluentSurfaces(IsEnabled);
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

        // The Fluent dictionary is merged alongside Theme. Its page and panel aliases share
        // these three brushes, so updating them in place also repaints existing controls.
        private static void SyncFluentSurfaces(bool oled)
        {
            foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
            {
                if (dictionary.Source is { IsAbsoluteUri: true } source
                    && source.AbsolutePath.Equals("/Tau/Themes/TauFluentTheme.xaml", StringComparison.OrdinalIgnoreCase)
                    && dictionary.ThemeDictionaries["Dark"] is ResourceDictionary dark)
                {
                    SetSurface(dark, "TauShellBackground", oled);
                    SetSurface(dark, "TauChatListBackground", oled);
                    SetSurface(dark, "TauChatCanvasBackground", oled);
                    return;
                }
            }
        }

        private static void SetSurface(ResourceDictionary dark, string name, bool oled)
        {
            if (dark[name + "Brush"] is SolidColorBrush brush)
            {
                brush.Color = oled ? ToColor(Background) : (Color)dark[name + "Color"];
            }
        }

        private static void SyncAppAcrylics(bool oled)
        {
            if (!oled)
            {
                if (_appAcrylics != null)
                {
                    foreach (var (brush, saved) in _appAcrylics)
                    {
                        brush.TintColor = saved.Tint;
                        brush.FallbackColor = saved.Fallback;
                        brush.TintOpacity = saved.Opacity;
                        brush.TintLuminosityOpacity = saved.Luminosity;
                    }

                    _appAcrylics = null;
                }
                return;
            }

            // OLED forces dark, which App.xaml names Default. Leave Light untouched.
            var themes = Application.Current?.Resources?.ThemeDictionaries;
            if (themes == null || !themes.TryGetValue("Default", out var value) || value is not ResourceDictionary dark)
            {
                return;
            }

            _appAcrylics ??= new();
            foreach (var key in AppAcrylicKeys)
            {
                if (dark.TryGetValue(key, out var item) && item is AppAcrylicBrush brush)
                {
                    // Repeated theme updates must preserve the first pre-OLED values.
                    _appAcrylics.TryAdd(brush, (brush.TintColor, brush.FallbackColor,
                        brush.TintOpacity, brush.TintLuminosityOpacity));
                    brush.TintColor = Colors.Black;
                    brush.FallbackColor = Colors.Black;
                    brush.TintOpacity = 1.0;
                    brush.TintLuminosityOpacity = 1.0;
                }
            }
        }

        /// <summary>Syncs App.xaml and recolours the dark dictionary Theme has just written.</summary>
        public static void Apply(TelegramTheme requested, ResourceDictionary target)
        {
            if (requested != TelegramTheme.Dark)
            {
                return;
            }

            var oled = IsEnabled;
            SyncAppAcrylics(oled);
            if (!oled)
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

                foreach (var (key, replacement) in SecondaryForegroundKeys)
                {
                    if (target.TryGetValue(key, out object value) && value is SolidColorBrush brush
                        && !ReadableOnEverySurface(brush.Color))
                    {
                        brush.Color = ToColor(replacement);
                    }
                }
            }

            foreach (var item in target)
            {
                if (item.Value is not AcrylicBrush brush)
                {
                    continue;
                }

                uint? rgb = IsNeutralDark(brush.FallbackColor) ? SurfacePrimary : null;
                foreach (var (key, color) in AcrylicKeys)
                {
                    if (Equals(item.Key, key))
                    {
                        rgb = color;
                        break;
                    }
                }

                if (rgb is uint value)
                {
                    var color = ToColor(value);
                    brush.TintColor = color;
                    brush.TintOpacity = 1;
                    brush.FallbackColor = color;
                }

                brush.AlwaysUseFallback = true;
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
                // At cold start Theme.Apply runs before App.xaml finishes merging our dictionary.
                SyncFluentSurfaces(true);
                SyncAppAcrylics(true);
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

        // An opaque grey, as the fallback of a dark surface acrylic is: #1C1C1C, #2C2C2C and so on.
        private static bool IsNeutralDark(Color color)
        {
            var max = Math.Max(color.R, Math.Max(color.G, color.B));
            var min = Math.Min(color.R, Math.Min(color.G, color.B));
            return color.A == 0xFF && max < 0x40 && max - min <= 8;
        }

        // A translucent colour composites differently over each surface, and not always darkest
        // on the darkest one, so each is checked.
        private static bool ReadableOnEverySurface(Color color)
        {
            foreach (var surface in new[] { Background, SurfacePrimary, SurfaceSecondary })
            {
                if (!TauOledState.MeetsWcagAA(Flatten(color, surface), surface))
                {
                    return false;
                }
            }

            return true;
        }

        // What a translucent colour looks like on an opaque background, as 0xRRGGBB.
        private static uint Flatten(Color color, uint background)
        {
            uint Blend(byte channel, int shift)
            {
                var under = (background >> shift) & 0xFF;
                return (uint)Math.Round((channel * color.A + under * (0xFF - color.A)) / 255.0);
            }

            return (Blend(color.R, 16) << 16) | (Blend(color.G, 8) << 8) | Blend(color.B, 0);
        }

        private static Color ToColor(uint rgb) => Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}
