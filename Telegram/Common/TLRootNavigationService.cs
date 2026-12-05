//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Threading.Tasks;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Authorization;
using Telegram.Views;
using Telegram.Views.Authorization;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Common
{
    public partial class TLRootNavigationService : NavigationService
    //, IHandle<UpdateAuthorizationState>
    {
        private readonly ILifetimeService _lifetimeService;

        public TLRootNavigationService(ISession session, WindowContext window, NavigationFrame frame, string id)
            : base(session, window, frame, id)
        {
            _lifetimeService = LifetimeService.Current;
        }

        public async void Handle(UpdateAuthorizationState update)
        {
            Logger.Info(update.AuthorizationState);

            switch (update.AuthorizationState)
            {
                case AuthorizationStateReady:
                    await Telegram.Tau.UI.TauConsentPopup.ShowIfPendingAsync(this); // Regram
                    Navigate(typeof(MainPage));
                    break;
                case AuthorizationStateWaitPhoneNumber:
                case AuthorizationStateWaitOtherDeviceConfirmation:
                case AuthorizationStateWaitPremiumPurchase:
                    if (Frame.Content is AuthorizationPage page && page.DataContext is AuthorizationViewModel viewModel)
                    {
                        await viewModel.NavigatedToAsync(null, NavigationMode.Refresh, null);
                    }
                    else
                    {
                        Navigate(typeof(AuthorizationPage));
                    }

                    if (_lifetimeService.Count > 1)
                    {
                        ClearBackStack();
                        AddToBackStack(typeof(BlankPage));
                    }
                    break;
                case AuthorizationStateWaitCode:
                    await NavigateOrRefreshAsync(typeof(AuthorizationCodePage));
                    break;
                case AuthorizationStateWaitEmailAddress:
                    await NavigateOrRefreshAsync(typeof(AuthorizationEmailAddressPage));
                    break;
                case AuthorizationStateWaitEmailCode:
                    await NavigateOrRefreshAsync(typeof(AuthorizationEmailCodePage));
                    break;
                case AuthorizationStateWaitRegistration:
                    await NavigateOrRefreshAsync(typeof(AuthorizationRegistrationPage));
                    break;
                case AuthorizationStateWaitPassword waitPassword:
                    // TDLib keeps the recovery pattern once recovery was requested, across restarts
                    // too, so the recovery step comes back until the password is entered.
                    await NavigateOrRefreshAsync(string.IsNullOrEmpty(waitPassword.RecoveryEmailAddressPattern)
                        ? typeof(AuthorizationPasswordPage)
                        : typeof(AuthorizationRecoveryPage));
                    break;
            }
        }

        // TDLib reports a state again when it changes inside the same step (a resent code, a
        // requested recovery), and Navigate skips the page already shown.
        private Task NavigateOrRefreshAsync(Type sourcePageType)
        {
            var page = Frame.Content;
            if (page != null && page.GetType() == sourcePageType && page.DataContext is ViewModelBase viewModel)
            {
                return viewModel.NavigatedToAsync(null, NavigationMode.Refresh, null);
            }

            Navigate(sourcePageType);
            return Task.CompletedTask;
        }
    }
}
