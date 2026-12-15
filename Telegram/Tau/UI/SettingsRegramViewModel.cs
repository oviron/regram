//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Updates;
using Telegram.Tau.Core;
using Telegram.Tau.Themes;
using Telegram.Views.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Tau.UI
{
    public partial class SettingsRegramViewModel : ViewModelBase, IHandle
    {
        private readonly ICloudUpdateService _updates;

        public SettingsRegramViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator,
            ICloudUpdateService updates)
            : base(clientService, settingsService, aggregator)
        {
            _updates = updates;
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            Refresh();
            if (_updates.NextUpdate != null) ShowUpdateStatus();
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

        public bool CheckGitHubUpdates
        {
            get => TauSettings.CheckGitHubUpdates;
            set => Update(settings => settings with { CheckGitHubUpdates = value });
        }

        private bool _updateActionsEnabled = true;
        public bool UpdateActionsEnabled
        {
            get => _updateActionsEnabled;
            private set => Set(ref _updateActionsEnabled, value);
        }

        private string _updateStatus;
        public string UpdateStatus
        {
            get => _updateStatus;
            private set => Set(ref _updateStatus, value);
        }

        public Visibility OpenUpdateVisibility => _updates.NextUpdate != null ? Visibility.Visible : Visibility.Collapsed;

        private void ShowUpdateStatus()
        {
            RaisePropertyChanged(nameof(OpenUpdateVisibility));
            UpdateStatus = _updates.NextUpdate is { } update
                ? TauStrings.Format("UpdateAvailableFormat", (_updates as TauGitHubUpdateService)?.ReleaseTag ?? update.Version.ToString())
                : TauStrings.Get("UpdateCurrent");
        }

        public async void CheckForUpdates()
        {
            if (!UpdateActionsEnabled) return;
            UpdateActionsEnabled = false;
            UpdateStatus = TauStrings.Get("UpdateChecking");
            try
            {
                await _updates.UpdateAsync(force: true);
                if (_updates is TauGitHubUpdateService { LastCheckFailed: true })
                    UpdateStatus = TauStrings.Get("UpdateCheckFailed");
                else
                    ShowUpdateStatus();
            }
            finally
            {
                UpdateActionsEnabled = true;
            }
        }

        public async void OpenUpdate()
        {
            if (!UpdateActionsEnabled) return;
            UpdateActionsEnabled = false;
            UpdateStatus = TauStrings.Get("UpdateOpening");
            try
            {
                if (await _updates.LaunchAsync())
                    ShowUpdateStatus();
                else
                    UpdateStatus = TauStrings.Get("UpdateOpenFailed");
            }
            finally
            {
                UpdateActionsEnabled = true;
            }
        }

        // Ghost intent is per account, keyed like ClientService.Tau: (long)Session.Id, including 0.
        // These rows show the raw intent; the whole section is hidden without consent.
        private GhostSettings Ghost => GetRawGhost(TauSettings.Current, GhostKey(ClientService));

        public bool GhostEnabled
        {
            get => Ghost.Enabled;
            set
            {
                if (value != Ghost.Enabled)
                {
                    SetGhostEnabled(ClientService, Aggregator, value);
                }
            }
        }

        public bool GhostHideOnline
        {
            get => Ghost.HideOnline;
            set => UpdateGhost(ghost => ghost with { HideOnline = value });
        }

        public bool GhostHideReadReceipts
        {
            get => Ghost.HideReadReceipts;
            set => UpdateGhost(ghost => ghost with { HideReadReceipts = value });
        }

        public bool GhostHideTyping
        {
            get => Ghost.HideTyping;
            set => UpdateGhost(ghost => ghost with { HideTyping = value });
        }

        public bool GhostHideContentOpened
        {
            get => Ghost.HideContentOpened;
            set => UpdateGhost(ghost => ghost with { HideContentOpened = value });
        }

        public bool GhostHideStories
        {
            get => Ghost.HideStories;
            set => UpdateGhost(ghost => ghost with { HideStories = value });
        }

        public bool GhostHideChannelViews
        {
            get => Ghost.HideChannelViews;
            set => UpdateGhost(ghost => ghost with { HideChannelViews = value });
        }

        public bool GhostReadOnReply
        {
            get => Ghost.ReadOnReply;
            set => UpdateGhost(ghost => ghost with { ReadOnReply = value });
        }

        public bool GhostSendScheduledWithDelay
        {
            get => Ghost.SendScheduledWithDelay;
            set => UpdateGhost(ghost => ghost with { SendScheduledWithDelay = value });
        }

        private static readonly int[] _autoOfflineDelays = { 0, 3, 5, 10, 15, 30, 60 };

        public List<SettingsOptionItem<int>> AutoOfflineDelayOptions { get; } = CreateAutoOfflineDelayOptions();

        public int AutoOfflineDelay
        {
            get
            {
                // A stored value outside the list (the setting allows up to 300) shows the nearest one.
                var delay = Ghost.AutoOfflineDelaySeconds;
                var index = 0;

                for (int i = 1; i < _autoOfflineDelays.Length; i++)
                {
                    if (Math.Abs(_autoOfflineDelays[i] - delay) < Math.Abs(_autoOfflineDelays[index] - delay))
                    {
                        index = i;
                    }
                }

                return index;
            }
            set
            {
                if (value >= 0 && value < _autoOfflineDelays.Length && _autoOfflineDelays[value] != Ghost.AutoOfflineDelaySeconds)
                {
                    UpdateGhost(ghost => ghost with { AutoOfflineDelaySeconds = _autoOfflineDelays[value] });
                }
            }
        }

        private static List<SettingsOptionItem<int>> CreateAutoOfflineDelayOptions()
        {
            var options = new List<SettingsOptionItem<int>>();

            foreach (var delay in _autoOfflineDelays)
            {
                options.Add(new SettingsOptionItem<int>(delay, delay == 0
                    ? TauStrings.Get("GhostAutoOfflineNever")
                    : TauStrings.Format("GhostSecondsFormat", delay)));
            }

            return options;
        }

        // Raw intent, like the Ghost rows: the whole section is hidden without consent.
        public bool SaveDeletedMessages
        {
            get => TauSettings.Current.SaveDeletedMessagesRaw;
            set => Update(settings => settings with { SaveDeletedMessagesRaw = value });
        }

        public bool SaveEditHistory
        {
            get => TauSettings.Current.SaveEditHistoryRaw;
            set => Update(settings => settings with { SaveEditHistoryRaw = value });
        }

        public async void ClearAllDeletedMessages()
        {
            var confirm = await ShowPopupAsync(TauStrings.Get("ClearAllDeletedConfirm"), TauStrings.Get("ClearAllDeletedTitle"), Strings.OK, Strings.Cancel, destructive: true);
            if (confirm == Telegram.Controls.ModalPopupResult.Primary && ClientService is ClientService clientService)
            {
                clientService.ClearAllTauDeletedMessages();
            }
        }

        // Raw intent, like the rows above: the whole section is hidden without consent.
        public bool BypassContentProtection
        {
            get => TauSettings.Current.BypassContentProtectionRaw;
            set => Update(settings => settings with { BypassContentProtectionRaw = value });
        }

        public bool KeepViewOnceMedia
        {
            get => TauSettings.Current.IgnoreViewOnceMediaRaw;
            set => Update(settings => settings with { IgnoreViewOnceMediaRaw = value });
        }

        public bool KeepViewOnceInSecretChats
        {
            get => TauSettings.Current.IgnoreViewOnceInSecretChatsRaw;
            set
            {
                if (value == TauSettings.Current.IgnoreViewOnceInSecretChatsRaw)
                {
                    return;
                }

                // Turning it off takes effect at once; turning it on needs both confirmations.
                if (value)
                {
                    ConfirmKeepViewOnceInSecretChats();
                }
                else
                {
                    Update(settings => settings with { IgnoreViewOnceInSecretChatsRaw = false });
                }
            }
        }

        private async void ConfirmKeepViewOnceInSecretChats()
        {
            if (await TauProtectionUi.ConfirmSecretChatsViewOnceAsync(this))
            {
                Update(settings => settings with { IgnoreViewOnceInSecretChatsRaw = true }, nameof(KeepViewOnceInSecretChats));
            }
            else
            {
                // The toggle flipped on its own; put it back.
                RaisePropertyChanged(nameof(KeepViewOnceInSecretChats));
            }
        }

        public async void Reconsider()
        {
            await TauConsentPopup.ShowReconsiderAsync(NavigationService);
            Refresh();

            // Consent decides whether Ghost Mode hides online, so resync the active session.
            ClientService.Options.Online = true;

            // The chat list header offers the Ghost Mode toggle only with consent.
            Aggregator.Publish(new TauSettingsChanged());
        }

        public void Refresh()
        {
            // One snapshot, so every row reflects the same decision.
            var settings = TauSettings.Current;

            DangerousVisibility = settings.DangerousFeaturesAllowed ? Visibility.Visible : Visibility.Collapsed;
            CorruptVisibility = settings.CorruptSettingsDetected ? Visibility.Visible : Visibility.Collapsed;

            RaiseGhostChanged();
            RaiseStorageChanged();
        }

        private void Update(Func<TauSettingsSnapshot, TauSettingsSnapshot> transform, [CallerMemberName] string propertyName = null)
        {
            // A false result still applies in memory; LastStorageError says why it was not saved.
            TauSettings.TryUpdate(transform);

            RaisePropertyChanged(propertyName);
            Aggregator.Publish(new TauSettingsChanged());
        }

        private void UpdateGhost(Func<GhostSettings, GhostSettings> transform, [CallerMemberName] string propertyName = null)
        {
            var key = GhostKey(ClientService);
            Update(settings => settings with
            {
                PerAccountGhostSettings = settings.PerAccountGhostSettings.SetItem(key, transform(GetRawGhost(settings, key)))
            }, propertyName);

            // The page is open in an active window, so resync online like the quick toggle does.
            ClientService.Options.Online = true;
        }

        private void RaiseStorageChanged()
        {
            RaisePropertyChanged(nameof(SaveDeletedMessages));
            RaisePropertyChanged(nameof(SaveEditHistory));
            RaisePropertyChanged(nameof(BypassContentProtection));
            RaisePropertyChanged(nameof(KeepViewOnceMedia));
            RaisePropertyChanged(nameof(KeepViewOnceInSecretChats));
        }

        private void RaiseGhostChanged()
        {
            RaisePropertyChanged(nameof(GhostEnabled));
            RaisePropertyChanged(nameof(GhostHideOnline));
            RaisePropertyChanged(nameof(GhostHideReadReceipts));
            RaisePropertyChanged(nameof(GhostHideTyping));
            RaisePropertyChanged(nameof(GhostHideContentOpened));
            RaisePropertyChanged(nameof(GhostHideStories));
            RaisePropertyChanged(nameof(GhostHideChannelViews));
            RaisePropertyChanged(nameof(GhostReadOnReply));
            RaisePropertyChanged(nameof(GhostSendScheduledWithDelay));
            RaisePropertyChanged(nameof(AutoOfflineDelay));
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<TauSettingsChanged>(this, Handle);
            Aggregator.Subscribe<UpdateAppVersion>(this, _ => BeginOnUIThread(ShowUpdateStatus));
        }

        public void Handle(TauSettingsChanged update)
        {
            // The header toggle or Ctrl+Shift+G may change Ghost Mode while this page is open.
            BeginOnUIThread(() =>
            {
                RaiseGhostChanged();
                RaiseStorageChanged();
            });
        }

        public static long GhostKey(IClientService clientService) => (long)clientService.Session.Id;

        private static GhostSettings GetRawGhost(TauSettingsSnapshot settings, long key)
        {
            return settings.PerAccountGhostSettings.TryGetValue(key, out var ghost) ? ghost : new GhostSettings();
        }

        /// <summary>Effective state for the account, as the request gateway sees it.</summary>
        public static bool IsGhostEnabled(IClientService clientService)
        {
            return TauSettings.GetGhostSettings(GhostKey(clientService)).Enabled;
        }

        /// <summary>The header toggle and Ctrl+Shift+G. Returns the new state, or null without consent.</summary>
        public static bool? ToggleGhost(IClientService clientService, IEventAggregator aggregator)
        {
            if (!TauSettings.DangerousFeaturesAllowed)
            {
                return null;
            }

            var enabled = !IsGhostEnabled(clientService);
            SetGhostEnabled(clientService, aggregator, enabled);
            return enabled;
        }

        private static void SetGhostEnabled(IClientService clientService, IEventAggregator aggregator, bool enabled)
        {
            var key = GhostKey(clientService);

            // A false result still applies in memory; LastStorageError says why it was not saved.
            TauSettings.TryUpdate(settings =>
            {
                var ghost = GetRawGhost(settings, key) with { Enabled = enabled };

                // Turning on an account that never chose anything would hide nothing, so start from
                // the core stealth flags once. Once an entry is saved, every choice is kept as is.
                if (enabled && !settings.PerAccountGhostSettings.ContainsKey(key))
                {
                    ghost = ghost with
                    {
                        HideOnline = true,
                        HideReadReceipts = true,
                        HideTyping = true,
                        HideContentOpened = true,
                        HideStories = true,
                        HideChannelViews = true
                    };
                }

                return settings with { PerAccountGhostSettings = settings.PerAccountGhostSettings.SetItem(key, ghost) };
            });

            // Both toggles are used from an active window, so ask to be online again: the options
            // gateway turns the request into offline while Ghost Mode hides it.
            clientService.Options.Online = true;

            aggregator.Publish(new TauSettingsChanged());
        }
    }
}
