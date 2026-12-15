//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Common;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Chats;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Controls.Cells
{
    public sealed partial class StarWithdrawCell : UserControl
    {
        public ChatStarsViewModel ViewModel => DataContext as ChatStarsViewModel;

        public StarWithdrawCell()
        {
            InitializeComponent();
        }

        private DispatcherTimer _countdownTimer;

        public void OnNavigatedTo(NavigatedEventArgs e)
        {
            ViewModel.PropertyChanged += OnPropertyChanged;

            UpdateAmount(ViewModel.AvailableAmount, ViewModel.UsdRate);
            UpdateButtons();
            UpdateCountdown();
        }

        public void OnNavigatedFrom(NavigatedEventArgs e)
        {
            ViewModel.PropertyChanged -= OnPropertyChanged;
            _countdownTimer?.Stop();
        }

        public void UpdateText(string header, string footer)
        {
            Root.Header = header;
            Root.Footer = footer;
        }

        private void OnPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ViewModel.AvailableAmount) or nameof(ViewModel.UsdRate))
            {
                UpdateAmount(ViewModel.AvailableAmount, ViewModel.UsdRate);
                UpdateButtons();
            }
            else if (e.PropertyName is nameof(ViewModel.WithdrawalEnabled))
            {
                UpdateButtons();
            }
            else if (e.PropertyName == nameof(ViewModel.NextWithdrawalDate))
            {
                UpdateCountdown();
            }
        }

        private void UpdateButtons()
        {
            // withdrawal_enabled false means never, so neither button has anything to offer; a
            // zero balance only takes away the withdrawal, while ads stay on offer.
            ButtonsPanel.Visibility = ViewModel.WithdrawalEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;

            TransferButton.Visibility = ViewModel.AvailableAmount.IsPositive()
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void UpdateAmount(StarAmount amount, double usdRate)
        {
            if (amount == null)
            {
                return;
            }

            // Nanostars are billionths of a star, so they have to be placed against that
            // exponent: printed raw, 50,000,000 of them read as ".50000000" rather than ".05".
            var split = Formatter.SplitAmount(BigInteger.Abs(Formatter.Nanostars(amount)), 9, 9);

            CryptocurrencyAmountLabel.Text = Icons.PremiumStar + " " + split.Integer;
            CryptocurrencyDecimalLabel.Text = split.Fraction;

            AmountLabel.Text = string.Format("~{0}", Formatter.FormatAmount(StarAmountCell.ToUsdCents(amount, usdRate), "USD"));
        }

        private void UpdateCountdown()
        {
            _countdownTimer?.Stop();

            if (ViewModel.NextWithdrawalDate != 0)
            {
                if (_countdownTimer == null)
                {
                    _countdownTimer = new DispatcherTimer();
                    _countdownTimer.Interval = TimeSpan.FromMilliseconds(500);
                    _countdownTimer.Tick += Countdown_Tick;
                }

                _countdownTimer.Start();
                Countdown_Tick(null, null);
            }
            else
            {
                TransferCountdown.Visibility = Visibility.Collapsed;
                TransferText.Margin = new Thickness(0);
            }
        }

        private void Countdown_Tick(object sender, object e)
        {
            var date = Formatter.ToLocalTime(ViewModel.NextWithdrawalDate);
            var diff = date - DateTime.Now;

            if (diff > TimeSpan.Zero)
            {
                TransferCountdown.Text = Icons.LockClosedFilled12 + Icons.Spacing + diff.ToDuration();
                TransferCountdown.Visibility = Visibility.Visible;
                TransferText.Margin = new Thickness(0, -4, 0, 0);
            }
            else
            {
                _countdownTimer.Stop();
                TransferCountdown.Visibility = Visibility.Collapsed;
                TransferText.Margin = new Thickness(0);
            }
        }
    }
}
