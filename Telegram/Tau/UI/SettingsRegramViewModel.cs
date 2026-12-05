//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Tau.Themes;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Tau.UI
{
    public partial class SettingsRegramViewModel : ViewModelBase
    {
        public SettingsRegramViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            Refresh();
            return Task.CompletedTask;
        }

        private Visibility _dangerousVisibility = Visibility.Collapsed;
        public Visibility DangerousVisibility
        {
            get => _dangerousVisibility;
            set => Set(ref _dangerousVisibility, value);
        }

        private Visibility _corruptVisibility = Visibility.Collapsed;
        public Visibility CorruptVisibility
        {
            get => _corruptVisibility;
            set => Set(ref _corruptVisibility, value);
        }

        public bool ShowBotApiIdInProfile
        {
            get => TauSettings.Current.ShowBotApiIdInProfile;
            set => Update(settings => settings with { ShowBotApiIdInProfile = value });
        }

        public bool ShowDcInProfile
        {
            get => TauSettings.Current.ShowDcInProfile;
            set => Update(settings => settings with { ShowDcInProfile = value });
        }

        public bool ShowSecondsInMessageTime
        {
            get => TauSettings.Current.ShowSecondsInMessageTime;
            set => Update(settings => settings with { ShowSecondsInMessageTime = value });
        }

        public bool HideStoriesInChatList
        {
            get => TauSettings.Current.HideStoriesInChatList;
            set => Update(settings => settings with { HideStoriesInChatList = value });
        }

        public bool EnableExtendedAccountLimit
        {
            get => TauSettings.Current.EnableExtendedAccountLimit;
            set => Update(settings => settings with { EnableExtendedAccountLimit = value });
        }

        public bool OledModeEnabled
        {
            get => TauSettings.Current.OledModeEnabled;
            set
            {
                if (value == TauSettings.Current.OledModeEnabled)
                {
                    return;
                }

                // NightModeService replaces "pending" with the theme it is about to cover.
                Update(settings => value
                    ? TauOledState.EnableOled(settings, "pending")
                    : TauOledState.DisableOled(settings).Updated);

                NightModeService.Current.Update(force: true);
            }
        }

        private string _ghostModeStatus;
        public string GhostModeStatus
        {
            get => _ghostModeStatus;
            set => Set(ref _ghostModeStatus, value);
        }

        private string _deletedMessagesStatus;
        public string DeletedMessagesStatus
        {
            get => _deletedMessagesStatus;
            set => Set(ref _deletedMessagesStatus, value);
        }

        private string _editHistoryStatus;
        public string EditHistoryStatus
        {
            get => _editHistoryStatus;
            set => Set(ref _editHistoryStatus, value);
        }

        private string _contentProtectionStatus;
        public string ContentProtectionStatus
        {
            get => _contentProtectionStatus;
            set => Set(ref _contentProtectionStatus, value);
        }

        private string _viewOnceStatus;
        public string ViewOnceStatus
        {
            get => _viewOnceStatus;
            set => Set(ref _viewOnceStatus, value);
        }

        public async void Reconsider()
        {
            await TauConsentPopup.ShowReconsiderAsync(NavigationService);
            Refresh();
        }

        public void Refresh()
        {
            // One snapshot, so every row reflects the same decision.
            var settings = TauSettings.Current;
            var ghost = settings.GetGhostSettings(ClientService.Options.MyId);

            DangerousVisibility = settings.DangerousFeaturesAllowed ? Visibility.Visible : Visibility.Collapsed;
            CorruptVisibility = settings.CorruptSettingsDetected ? Visibility.Visible : Visibility.Collapsed;

            GhostModeStatus = Status(ghost.HideOnline || ghost.HideReadReceipts || ghost.HideTyping || ghost.HideContentOpened);
            DeletedMessagesStatus = Status(settings.SaveDeletedMessages);
            EditHistoryStatus = Status(settings.SaveEditHistory);
            ContentProtectionStatus = Status(settings.BypassContentProtection);
            ViewOnceStatus = Status(settings.IgnoreViewOnceMedia);
        }

        private void Update(Func<TauSettingsSnapshot, TauSettingsSnapshot> transform, [CallerMemberName] string propertyName = null)
        {
            // A false result still applies in memory; LastStorageError says why it was not saved.
            TauSettings.TryUpdate(transform);

            RaisePropertyChanged(propertyName);
            Aggregator.Publish(new TauSettingsChanged());
        }

        private static string Status(bool enabled)
        {
            return enabled ? Strings.NotificationsOn : Strings.NotificationsOff;
        }
    }
}
