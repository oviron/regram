//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Wallet;
using Windows.UI.Xaml;

namespace Telegram.Views.Wallet.Popups
{
    /// <summary>
    /// The unstaked grams that come back when the current round ends.
    /// </summary>
    public sealed partial class WalletStakingPendingPopup : WalletPopup
    {
        private readonly IClientService _clientService;
        private readonly DispatcherTimer _timer;

        public WalletStakingPendingPopup(IClientService clientService, IWalletService wallet, INavigationService navigationService)
            : base(wallet, navigationService)
        {
            InitializeComponent();

            _clientService = clientService;

            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);

            PrimaryButtonText = Strings.OK;

            UpdateWalletState(State);
        }

        protected override void OnLoaded()
        {
            base.OnLoaded();

            _timer.Tick += OnTick;
            _timer.Start();
        }

        protected override void OnUnloaded()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;

            base.OnUnloaded();
        }

        private void OnTick(object sender, object e)
        {
            UpdateStatus(State);
        }

        protected override void UpdateWalletState(WalletState state)
        {
            // Nothing is pending once the grams are back, and what is on screen is still what
            // came back.
            if (state.Staking is not { PendingAmount: > 0 } staking)
            {
                return;
            }

            Amount.Text = "+" + Formatter.Grams(staking.PendingAmount, capital: true);
            Converted.Text = WalletHelper.TryToCurrency(_clientService, state, staking.PendingAmount, out var converted)
                ? Formatter.FormatAmountExact(converted, WalletHelper.CurrencyDecimals, state.Currency)
                : string.Empty;

            UpdateStatus(state);
        }

        private void UpdateStatus(WalletState state)
        {
            if (state.Staking is not { PendingAmount: > 0 } staking)
            {
                return;
            }

            var left = WalletHelper.StakingTimeLeft(staking);

            StatusRow.Content = left > TimeSpan.Zero
                ? string.Format(Strings.WalletStakingStatusUnlocksIn, WalletHelper.StakingCountdown(left))
                : Strings.WalletStakingStatusUnlocksSoon;
        }
    }
}
