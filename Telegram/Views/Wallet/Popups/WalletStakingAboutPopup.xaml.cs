//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Td.Api;

namespace Telegram.Views.Wallet.Popups
{
    /// <summary>
    /// What staking is, as an offer or as an explanation of one already taken.
    /// </summary>
    public sealed partial class WalletStakingAboutPopup : ModalPopup
    {
        public WalletStakingAboutPopup(TonWalletStakingInfo staking, bool canStake)
        {
            InitializeComponent();

            EarnInfo.Subtitle = string.Format(Strings.WalletStakingIntroEarnInfo, WalletHelper.StakingRate(staking));
            PrimaryButtonText = canStake ? Strings.WalletStakingIntroButton : Strings.Understood;
        }
    }
}
