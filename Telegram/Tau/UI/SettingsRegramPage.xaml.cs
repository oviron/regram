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
            OledMode.Content = TauStrings.Get("OledModeTitle");

            DangerousSection.Header = TauStrings.Get("SettingsDangerousSection");
            GhostMode.Content = TauStrings.Get("GhostModeTitle");
            DeletedMessages.Content = TauStrings.Get("DeletedMessagesTitle");
            EditHistory.Content = TauStrings.Get("EditHistoryTitle");
            ContentProtection.Content = TauStrings.Get("ContentProtectionTitle");
            ViewOnce.Content = TauStrings.Get("ViewOnceTitle");

            Reconsider.Content = TauStrings.Get("SettingsReconsider");

            // TODO(Regram): move to TauResources.resw as "SettingsCorruptNotice".
            CorruptNotice.Text = Get("SettingsCorruptNotice",
                "Regram settings could not be read and were reset to defaults. The damaged file was kept as a backup.");
        }

        /// <summary>The Regram branch of the Settings search index.</summary>
        public static SettingsSearchEntry BuildSearchEntry()
        {
            var page = typeof(SettingsRegramPage);
            var icon = new Assets.Icons.Tips();

            return new SettingsSearchPage(page, TauStrings.Get("SettingsRegramTitle"), icon, new SettingsSearchEntry[]
            {
                new SettingsSearchPage(page, TauStrings.Get("SettingsSafeSection")),
                new SettingsSearchPage(page, TauStrings.Get("OledModeTitle")),
                new SettingsSearchPage(page, TauStrings.Get("SettingsDangerousSection")),
                new SettingsSearchPage(page, TauStrings.Get("SettingsReconsider")),
                new SettingsSearchPage(page, TauStrings.Get("GhostModeTitle")),
                new SettingsSearchPage(page, TauStrings.Get("DeletedMessagesTitle")),
                new SettingsSearchPage(page, TauStrings.Get("EditHistoryTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ContentProtectionTitle")),
                new SettingsSearchPage(page, TauStrings.Get("ViewOnceTitle"))
            });
        }

        private static string Get(string key, string fallback)
        {
            var value = TauStrings.Get(key);
            return value == key ? fallback : value;
        }
    }
}
