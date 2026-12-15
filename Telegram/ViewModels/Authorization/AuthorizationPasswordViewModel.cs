//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Authorization
{
    public partial class AuthorizationPasswordViewModel : ViewModelBase
    {
        private AuthorizationStateWaitPassword _parameters;

        public AuthorizationPasswordViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            SendCommand = new RelayCommand(SendExecute, () => !IsLoading);
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (ClientService.AuthorizationState is AuthorizationStateWaitPassword waitPassword)
            {
                IsLoading = false;
                IsPasswordWrong = false;

                _parameters = waitPassword;
                PasswordHint = waitPassword.PasswordHint;
            }

            // Arriving from the recovery step after the user gave up on the email.
            if (parameter is true)
            {
                IsResettable = true;
            }

            return Task.CompletedTask;
        }

        private string _passwordHint;
        public string PasswordHint
        {
            get => _passwordHint;
            set => Set(ref _passwordHint, value);
        }

        private string _password;
        public string Password
        {
            get => _password;
            set
            {
                if (Set(ref _password, value))
                {
                    IsPasswordWrong = false;
                }
            }
        }

        private bool _isPasswordWrong;
        public bool IsPasswordWrong
        {
            get => _isPasswordWrong;
            set => Set(ref _isPasswordWrong, value);
        }

        private bool _isResettable;
        public bool IsResettable
        {
            get => _isResettable;
            set => Set(ref _isResettable, value);
        }

        public RelayCommand SendCommand { get; }
        private async void SendExecute()
        {
            if (string.IsNullOrEmpty(_password))
            {
                RaisePropertyChanged("PASSWORD_INVALID");
                return;
            }

            IsLoading = true;

            var response = await ClientService.SendAsync(new CheckAuthenticationPassword(_password));
            if (response is Error error)
            {
                IsLoading = false;
                Logger.Error(error.Message);

                if (error.MessageEquals(ErrorType.PASSWORD_HASH_INVALID) || error.Message == "SRP_PASSWORD_CHANGED")
                {
                    // The attempt stays selected, so it can be revealed and checked or typed over.
                    IsPasswordWrong = true;
                    RaisePropertyChanged("PASSWORD_WRONG");
                }
                else if (error.IsFloodWait(out int retryAfter))
                {
                    await ShowPopupAsync(AlertsService.GetFloodWaitText(retryAfter), Strings.AppName, Strings.OK);
                }
                else if (error.Code != -1000)
                {
                    await ShowPopupAsync(error.Message, Strings.AppName, Strings.OK);
                }
            }
        }

        public async void Forgot()
        {
            if (_parameters == null || IsLoading)
            {
                return;
            }

            if (_parameters.HasRecoveryEmailAddress)
            {
                IsLoading = true;

                var response = await ClientService.SendAsync(new RequestAuthenticationPasswordRecovery());
                if (response is Error error)
                {
                    IsLoading = false;

                    if (error.IsFloodWait(out int retryAfter))
                    {
                        await ShowPopupAsync(AlertsService.GetFloodWaitText(retryAfter), Strings.AppName, Strings.OK);
                    }
                    else
                    {
                        await ShowPopupAsync(error.Message, Strings.AppName, Strings.OK);
                    }
                }
            }
            else
            {
                await ShowPopupAsync(Strings.RestorePasswordNoEmailText, Strings.RestorePasswordNoEmailTitle, Strings.OK);
                IsResettable = true;
            }
        }

        public void Reset()
        {
            ResetAccount(this);
        }

        /// <summary>
        /// Deletes the account behind a forgotten password. The server only allows it a week
        /// after it was first asked for while the account is in use somewhere, and says how long
        /// is left; on success TDLib closes the session and sign-in starts over.
        /// </summary>
        internal static async void ResetAccount(ViewModelBase viewModel)
        {
            var confirm = await viewModel.ShowPopupAsync(Strings.ResetMyAccountWarningText, Strings.ResetMyAccountWarning, Strings.ResetMyAccountWarningReset, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            viewModel.IsLoading = true;

            var response = await viewModel.ClientService.SendAsync(new DeleteAccount("Forgot password", string.Empty));
            if (response is Error error)
            {
                viewModel.IsLoading = false;
                Logger.Error(error.Message);

                const string waitPrefix = "2FA_CONFIRM_WAIT_";

                if (error.Message.StartsWith(waitPrefix) && int.TryParse(error.Message.Substring(waitPrefix.Length), out int seconds))
                {
                    var message = FormatResetWait(viewModel.Session.AuthorizationPhoneNumber, seconds);
                    await viewModel.ShowPopupAsync(message, Strings.ResetAccount, Strings.OK);
                }
                else if (error.Message.StartsWith("2FA_RECENT_CONFIRM"))
                {
                    await viewModel.ShowPopupAsync(Strings.ResetAccountCancelledAlert, Strings.AppName, Strings.OK);
                }
                else if (error.IsFloodWait(out int retryAfter))
                {
                    await viewModel.ShowPopupAsync(AlertsService.GetFloodWaitText(retryAfter), Strings.AppName, Strings.OK);
                }
                else if (error.Code != -1000)
                {
                    await viewModel.ShowPopupAsync(error.Message, Strings.AppName, Strings.OK);
                }
            }
        }

        private static FormattedText FormatResetWait(string phoneNumber, int seconds)
        {
            var days = seconds / 86400;
            var hours = seconds % 86400 / 3600;
            var minutes = seconds % 3600 / 60;

            var parts = new List<string>(3);

            if (days > 0)
            {
                parts.Add(Locale.Declension(Strings.R.Days, days));
            }

            if (hours > 0)
            {
                parts.Add(Locale.Declension(Strings.R.Hours, hours));
            }

            if (minutes > 0 || parts.Count == 0)
            {
                parts.Add(Locale.Declension(Strings.R.Minutes, Math.Max(1, minutes)));
            }

            var status = Strings.ResetAccountStatus + " **" + string.Join(", ", parts) + "**";

            // Sign-in by QR code or passkey never names a number.
            var markdown = string.IsNullOrEmpty(phoneNumber)
                ? status
                : string.Format(Strings.ResetAccountInfo, Common.PhoneNumber.Format(phoneNumber)) + "\n\n" + status;

            return ClientEx.ParseMarkdown(markdown);
        }
    }
}
