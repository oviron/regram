//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Views;

namespace Telegram.Tau.UI
{
    public sealed partial class SettingsRegramPage : HostedPage
    {
        public SettingsRegramViewModel ViewModel => DataContext as SettingsRegramViewModel;

        public SettingsRegramPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = TauStrings.Get("SettingsRegramTitle");

            SafeSection.Header = TauStrings.Get("SettingsSafeSection");
            SafeSection.Footer = TauStrings.Get("SettingsRegramSubtitle");
            ShowBotApiId.Content = TauStrings.Get("ShowBotApiIdTitle");
            ShowDc.Content = TauStrings.Get("ShowDcTitle");
            ShowSeconds.Content = TauStrings.Get("ShowSecondsTitle");
            HideStories.Content = TauStrings.Get("HideStoriesTitle");
            ExtendedAccountLimit.Content = TauStrings.Get("ExtendedAccountLimitTitle");
            OledMode.Content = TauStrings.Get("OledModeTitle");

            UpdatesSection.Header = TauStrings.Get("SettingsUpdatesSection");
            GitHubUpdates.Content = TauStrings.Get("CheckGitHubUpdatesTitle");
            CheckUpdates.Content = TauStrings.Get("CheckUpdatesNow");
            OpenUpdate.Content = TauStrings.Get("OpenUpdate");

            DangerousSection.Header = TauStrings.Get("SettingsDangerousSection");
            DangerousSection.Footer = TauStrings.Get("GhostModeFooter");
            GhostMode.Content = TauStrings.Get("GhostModeTitle");
            GhostHideOnline.Content = TauStrings.Get("GhostHideOnlineTitle");
            GhostHideReadReceipts.Content = TauStrings.Get("GhostHideReadReceiptsTitle");
            GhostHideTyping.Content = TauStrings.Get("GhostHideTypingTitle");
            GhostHideContentOpened.Content = TauStrings.Get("GhostHideContentOpenedTitle");
            GhostHideStories.Content = TauStrings.Get("GhostHideStoriesTitle");
            GhostHideChannelViews.Content = TauStrings.Get("GhostHideChannelViewsTitle");
            GhostReadOnReply.Content = TauStrings.Get("GhostReadOnReplyTitle");
            GhostScheduleSend.Content = TauStrings.Get("GhostScheduleSendTitle");
            GhostAutoOffline.Content = TauStrings.Get("GhostAutoOfflineTitle");
            DeletedMessages.Content = TauStrings.Get("SaveDeletedMessagesTitle");
            EditHistory.Content = TauStrings.Get("SaveEditHistoryTitle");
            ClearAllDeleted.Content = TauStrings.Get("ClearAllDeletedTitle");
            ContentProtection.Content = TauStrings.Get("ContentProtectionTitle");
            ViewOnce.Content = TauStrings.Get("ViewOnceTitle");

            // Secret chats get their own red section: it needs two confirmations to turn on.
            SecretChatsSection.Header = TauStrings.Get("SecretChatsSection");
            SecretChatsSection.Footer = TauStrings.Get("SecretChatsFooter");
            SecretViewOnceText.Text = TauStrings.Get("ViewOnceSecretChatsTitle");

            Reconsider.Content = TauStrings.Get("SettingsReconsider");

            CorruptNotice.Text = TauStrings.Get("SettingsCorruptNotice");
        }

        /// <summary>The Regram branch of the Settings search index.</summary>
        public static SettingsSearchEntry BuildSearchEntry()
        {
            var page = typeof(SettingsRegramPage);
            var icon = new Assets.Icons.Tips();

            return new SettingsSearchPage(page, TauStrings.Get("SettingsRegramTitle"), icon, new SettingsSearchEntry[]
            {
                new SettingsSearchPage(page, TauStrings.Get("SettingsSafeSection")),
                new SettingsSearchPage(page, TauStrings.Get("ShowBotApiIdTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ShowDcTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ShowSecondsTitle")),
                new SettingsSearchPage(page, TauStrings.Get("HideStoriesTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ExtendedAccountLimitTitle")),
                new SettingsSearchPage(page, TauStrings.Get("OledModeTitle")),
                new SettingsSearchPage(page, TauStrings.Get("SettingsUpdatesSection")),
                new SettingsSearchPage(page, TauStrings.Get("CheckGitHubUpdatesTitle")),
                new SettingsSearchPage(page, TauStrings.Get("CheckUpdatesNow")),
                new SettingsSearchPage(page, TauStrings.Get("SettingsDangerousSection")),
                new SettingsSearchPage(page, TauStrings.Get("SettingsReconsider")),
                new SettingsSearchPage(page, TauStrings.Get("GhostModeTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostHideOnlineTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostHideReadReceiptsTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostHideTypingTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostHideContentOpenedTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostHideStoriesTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostHideChannelViewsTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostReadOnReplyTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostScheduleSendTitle")),
                new SettingsSearchPage(page, TauStrings.Get("GhostAutoOfflineTitle")),
                new SettingsSearchPage(page, TauStrings.Get("SaveDeletedMessagesTitle")),
                new SettingsSearchPage(page, TauStrings.Get("SaveEditHistoryTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ClearAllDeletedTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ContentProtectionTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ViewOnceTitle")),
                new SettingsSearchPage(page, TauStrings.Get("SecretChatsSection")),
                new SettingsSearchPage(page, TauStrings.Get("ViewOnceSecretChatsTitle"))
            });
        }
    }
}
