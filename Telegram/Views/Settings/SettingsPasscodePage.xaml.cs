//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.ViewModels.Settings;
using Windows.Security.Credentials.UI;
using Windows.UI.Xaml;

namespace Telegram.Views.Settings
{
    public sealed partial class SettingsPasscodePage : HostedPage
    {
        public SettingsPasscodeViewModel ViewModel => DataContext as SettingsPasscodeViewModel;

        public SettingsPasscodePage()
        {
            InitializeComponent();
            Title = Strings.Passcode;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            UserConsentVerifierAvailability availability;
            try
            {
                availability = await UserConsentVerifier.CheckAvailabilityAsync();
            }
            catch
            {
                // All the remote procedure calls must be wrapped in a try-catch block
                availability = UserConsentVerifierAvailability.DeviceBusy;
            }

            Biometrics.Visibility = availability == UserConsentVerifierAvailability.Available
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }
}
