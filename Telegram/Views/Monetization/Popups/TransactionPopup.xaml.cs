//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Telegram.Views.Monetization.Popups
{
    public sealed partial class TransactionPopup : ModalPopup
    {
        private readonly ChatRevenueTransaction _info;

        public TransactionPopup(IClientService clientService, Chat chat, ChatRevenueTransaction info)
        {
            InitializeComponent();

            _info = info;

            if (info.Type is ChatRevenueTransactionTypeSponsoredMessageEarnings earnings)
            {
                Pill.SetChat(clientService, chat);
                Pill.Visibility = Visibility.Visible;

                Date.Text = Formatter.DateAt(earnings.StartDate) + " - " + Formatter.DateAt(earnings.EndDate);
                Message.Text = Strings.MonetizationTransactionDetailProceed;
                LearnCommand.Content = Strings.OK;
            }
            else if (info.Type is ChatRevenueTransactionTypeFragmentWithdrawal withdrawal)
            {
                Pill.Visibility = Visibility.Collapsed;

                if (withdrawal.State is RevenueWithdrawalStateSucceeded succeeded)
                {
                    Date.Text = Formatter.DateAt(succeeded.Date);
                    Message.Text = Strings.MonetizationTransactionDetailWithdraw;
                    LearnCommand.Content = Strings.MonetizationTransactionDetailWithdrawButton;
                }
                else if (withdrawal.State is RevenueWithdrawalStatePending)
                {
                    Date.Text = Formatter.DateAt(withdrawal.WithdrawalDate);
                    Message.Text = Strings.MonetizationTransactionPending;
                    LearnCommand.Content = Strings.OK;
                }
                else if (withdrawal.State is RevenueWithdrawalStateFailed)
                {
                    Date.Text = Formatter.DateAt(withdrawal.WithdrawalDate);
                    Message.Text = Strings.MonetizationTransactionNotCompleted;
                    LearnCommand.Content = Strings.OK;
                }
            }
            else if (info.Type is ChatRevenueTransactionTypeFragmentRefund refund)
            {
                Pill.Visibility = Visibility.Collapsed;

                Date.Text = Formatter.DateAt(refund.RefundDate);
                Message.Text = Strings.MonetizationTransactionDetailRefund;
                LearnCommand.Content = Strings.OK;
            }

            var exponent = Formatter.GetAmountExponent(info.Cryptocurrency);
            var amount = Formatter.SplitAmount(BigInteger.Abs(info.CryptocurrencyAmount), exponent, exponent);

            Symbol.Text = info.CryptocurrencyAmount < 0 ? "-" : "+";
            Amount.Text = amount.Integer;
            Decimal.Text = amount.Fraction;

            Title.Foreground = BootStrapper.Current.Resources[info.CryptocurrencyAmount < 0 ? "SystemFillColorCriticalBrush" : "SystemFillColorSuccessBrush"] as Brush;
        }

        private void Learn_Click(object sender, RoutedEventArgs e)
        {
            Hide(ModalPopupResult.Primary);

            if (_info?.Type is ChatRevenueTransactionTypeFragmentWithdrawal withdrawal && withdrawal.State is RevenueWithdrawalStateSucceeded succeeded)
            {
                MessageHelper.OpenUrl(null, null, succeeded.Url);
            }
        }
    }
}
