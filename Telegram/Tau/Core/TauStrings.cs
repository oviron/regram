//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Telegram.Tau.Core
{
    /// <summary>
    /// Regram localization lookup backed by <c>Strings/*/TauResources.resw</c>.
    /// Falls back to built-in English defaults when no package resource context
    /// is available (e.g. unit tests), and to the key itself when unknown.
    /// </summary>
    public static class TauStrings
    {
        private static readonly Dictionary<string, string> _defaults = new()
        {
            ["RegramTitle"] = "Regram",
            ["ConsentTitle"] = "Dangerous Features Warning",
            ["ConsentBody"] = "The features in this section modify how Regram talks to Telegram servers (for example, hiding your online status, keeping deleted or view-once messages, or bypassing content protection). Using them violates the Telegram API Terms of Service and may lead to your account being limited, restricted, or permanently banned. These features are disabled by default. By enabling them, you acknowledge these risks and accept full responsibility for any consequences.",
            ["ConsentEnable"] = "Enable",
            ["ConsentDisable"] = "Disable",
            ["SettingsRegramTitle"] = "Regram",
            ["SettingsRegramSubtitle"] = "Privacy, appearance, and power features",
            ["SettingsSafeSection"] = "Safe Features",
            ["SettingsDangerousSection"] = "Dangerous Features",
            ["SettingsReconsider"] = "Reconsider Risk Consent",
            ["SettingsCorruptNotice"] = "Regram settings could not be read and were reset to defaults. The damaged file was kept as a backup.",
            ["GhostModeTitle"] = "Ghost Mode",
            ["DeletedMessagesTitle"] = "Deleted Messages",
            ["EditHistoryTitle"] = "Edit History",
            ["DeletedBadge"] = "deleted",
            ["SaveDeletedMessagesTitle"] = "Save Deleted Messages",
            ["SaveEditHistoryTitle"] = "Save Edit History",
            ["ClearAllDeletedTitle"] = "Clear All Deleted Messages",
            ["ClearAllDeletedConfirm"] = "Remove every saved deleted message of this account from this device? This cannot be undone.",
            ["ClearDeletedTitle"] = "Clear Deleted Messages",
            ["ClearDeletedConfirm"] = "Click Again to Clear",
            ["DeletedMessagesEmpty"] = "No deleted messages are saved for this chat.",
            ["DeletedAtFormat"] = "Deleted {0}",
            ["EditedAtFormat"] = "Edited {0}",
            ["EditHistoryCurrent"] = "Current version",
            ["EditHistoryVersionFormat"] = "Version {0}",
            ["DeletedMediaSaved"] = "(saved copy)",
            ["ShowBotApiIdTitle"] = "Show Bot API ID in Profile",
            ["ShowDcTitle"] = "Show DC in Profile",
            ["ShowSecondsTitle"] = "Show Seconds in Message Time",
            ["HideStoriesTitle"] = "Hide Stories in Chat List",
            ["ExtendedAccountLimitTitle"] = "Allow 10+ Accounts",
            ["OledModeTitle"] = "OLED Mode",
            ["SettingsUpdatesSection"] = "Updates",
            ["CheckGitHubUpdatesTitle"] = "Check GitHub Releases for updates",
            ["CheckUpdatesNow"] = "Check for updates now",
            ["OpenUpdate"] = "Open update",
            ["UpdateChecking"] = "Checking for updates…",
            ["UpdateCurrent"] = "Regram is up to date.",
            ["UpdateAvailableFormat"] = "Regram {0} is available.",
            ["UpdateCheckFailed"] = "Couldn’t check for updates. Try again later.",
            ["UpdateOpening"] = "Preparing the update…",
            ["UpdateOpenFailed"] = "Couldn’t download, verify or open the update. Try again later.",
            ["ContentProtectionTitle"] = "Bypass Content Protection",
            ["ViewOnceTitle"] = "Keep View-Once Media",
            ["SecretChatsViewOnceWarning"] = "Warning: this also applies to secret chats. The sender explicitly chose end-to-end encrypted, self-destructing media and expects it to disappear after viewing. Keeping it breaks that expectation and the sender's privacy, and further increases the risk of account restriction. Enable this only if you fully understand and accept these consequences.",
            ["SecretChatsSection"] = "Secret Chats",
            ["SecretChatsFooter"] = "Keeps view-once media from end-to-end encrypted secret chats. Turning it on requires two confirmations.",
            ["ViewOnceSecretChatsTitle"] = "Keep View-Once in Secret Chats",
            ["SecretChatsViewOnceConfirm"] = "Final confirmation: view-once and self-destructing media from secret chats will be stored on this device, against the sender's choice. Enable it anyway?",
            ["SecretChatsViewOnceContinue"] = "Continue",
            ["SecretChatsViewOnceEnable"] = "Enable in Secret Chats",
            ["ForwardCopyFailed"] = "Some messages could not be copied: {0}",
            ["ForwardCopyDownloadFailed"] = "Media could not be downloaded for copying.",
            ["KeptMediaUnavailable"] = "The kept copy of this media is not available.",
            ["GhostModeFooter"] ="Ghost Mode settings apply to the current account only.",
            ["GhostHideOnlineTitle"] = "Hide Online Status",
            ["GhostHideReadReceiptsTitle"] = "Don't Send Read Receipts",
            ["GhostHideTypingTitle"] = "Don't Send Typing Status",
            ["GhostHideContentOpenedTitle"] = "Don't Mark Voice, Video and View-Once Messages as Opened",
            ["GhostHideStoriesTitle"] = "Don't Mark Stories as Viewed",
            ["GhostHideChannelViewsTitle"] = "Don't Count Channel Post Views",
            ["GhostReadOnReplyTitle"] = "Mark as Read When Replying",
            ["GhostScheduleSendTitle"] = "Send as Scheduled Message (+12 s)",
            ["GhostAutoOfflineTitle"] = "Go Offline After Sending",
            ["GhostAutoOfflineNever"] = "Never",
            ["GhostSecondsFormat"] = "{0} s",
            ["GhostPillLabel"] = "Ghost",
            ["GhostToggleOn"] = "Ghost Mode: On (Ctrl+Shift+G)",
            ["GhostToggleOff"] = "Ghost Mode: Off (Ctrl+Shift+G)",
            ["GhostToastOn"] = "Ghost Mode is on",
            ["GhostToastOff"] = "Ghost Mode is off",
        };

#if WINDOWS_UWP
        private static readonly Lazy<Windows.ApplicationModel.Resources.ResourceLoader> _loader = new(CreateLoader);

        private static Windows.ApplicationModel.Resources.ResourceLoader CreateLoader()
        {
            try
            {
                return Windows.ApplicationModel.Resources.ResourceLoader.GetForViewIndependentUse("TauResources");
            }
            catch
            {
                return null;
            }
        }
#endif

        public static string Get(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

#if WINDOWS_UWP
            try
            {
                var value = _loader.Value?.GetString(key);
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
            catch
            {
                // No package/resource context: use built-in defaults.
            }
#endif

            return _defaults.TryGetValue(key, out var fallback) ? fallback : key;
        }

        public static string Format(string key, params object[] args)
        {
            var format = Get(key);
            if (args == null || args.Length == 0)
            {
                return format;
            }

            try
            {
                return string.Format(CultureInfo.CurrentCulture, format, args);
            }
            catch (FormatException)
            {
                return format;
            }
        }
    }
}
