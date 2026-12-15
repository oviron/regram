//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Numerics;
using Telegram.Common;
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Wallet;
using Windows.UI.Xaml;

namespace Telegram.Views.Wallet.Popups
{
    /// <summary>
    /// What is staked. Primary stakes more, secondary unstakes.
    /// </summary>
    public sealed partial class WalletStakePopup : WalletPopup
    {
        private readonly IClientService _clientService;

        public WalletStakePopup(IClientService clientService, IWalletService wallet, INavigationService navigationService)
            : base(wallet, navigationService)
        {
            InitializeComponent();

            _clientService = clientService;

            UpdateWalletState(State);
        }

        protected override void UpdateWalletState(WalletState state)
        {
            var staking = state.Staking;
            if (staking == null)
            {
                IsPrimaryButtonEnabled = false;
                IsSecondaryButtonEnabled = false;
                return;
            }

            BigInteger staked = staking.StakedAmount;

            Staked.Text = Formatter.GramSummary(staked).Join();
            Converted.Text = WalletHelper.TryToCurrency(_clientService, state, staked, out var converted)
                ? string.Format(" ≈ {0}", Formatter.FormatAmountExact(converted, WalletHelper.CurrencyDecimals, state.Currency))
                : string.Empty;

            RateRow.Content = string.Format(Strings.WalletStakingRatePerYear, WalletHelper.StakingRate(staking));

            if (staking.IsHalted)
            {
                Status.Text = Strings.WalletStakingHalted;
            }
            else if (staking.AreDepositsClosed)
            {
                Status.Text = Strings.WalletStakingDepositsClosed;
            }

            Status.Visibility = staking.IsHalted || staking.AreDepositsClosed
                ? Visibility.Visible
                : Visibility.Collapsed;

            PrimaryButtonText = staking.IsHalted || staking.AreDepositsClosed ? null : Strings.WalletStakingStakeMore;
            SecondaryButtonText = staking.IsHalted ? null : Strings.WalletStakingUnstake;

            IsPrimaryButtonEnabled = true;
            IsSecondaryButtonEnabled = staking.StakedAmount > 0;
        }
    }
}
