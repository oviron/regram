//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Wallet;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Wallet.Popups
{
    /// <summary>
    /// Stakes grams, or takes them back.
    /// </summary>
    public sealed partial class WalletStakeAmountPopup : WalletPopup
    {
        private readonly IClientService _clientService;
        private readonly INavigationService _navigationService;

        private readonly bool _unstake;

        // What was known before this opened, which no amount is checked against.
        private readonly TonWalletStakingInfo _stale;

        // Everything was asked for, which stands until another amount is typed.
        private bool _all;

        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1.5);

        // Every click after the first would be a second transaction of real money.
        private bool _sending;

        public WalletStakeAmountPopup(IClientService clientService, IWalletService wallet, INavigationService navigationService, bool unstake)
            : base(wallet, navigationService)
        {
            InitializeComponent();

            _clientService = clientService;
            _navigationService = navigationService;
            _unstake = unstake;
            _stale = State.Staking;

            Title = unstake ? Strings.WalletUnstakeTitle : Strings.WalletStakeTitle;

            UpdatePhoto(false);

            AllButton.Content = unstake ? Strings.WalletUnstakeAll : Strings.WalletStakeAll;

            // At the popup rather than at the field, so it does not matter which part of the
            // screen holds focus.
            CharacterReceived += OnCharacterReceived;
            KeyDown += OnKeyDown;

            // A focused button takes the space bar as a press, and this one spends money.
            FocusPrimaryButton = false;

            Amount.Initialize(clientService, State);

            UpdateWalletState(State);
        }

        protected override void OnLoaded()
        {
            base.OnLoaded();

            Amount.FocusField();

            _ = _wallet.RefreshStakingAsync();
        }

        protected override void UpdateWalletState(WalletState state)
        {
            Amount.UpdateState(state);

            BalanceLabel.Text = _unstake
                ? string.Format(Strings.WalletStakedAmount, WalletHelper.GramsSummary(state.Staking?.StakedAmount ?? 0))
                : string.Format(Strings.WalletBalanceAmount, WalletHelper.GramsSummary(state.BalanceNanograms));

            if (_sending)
            {
                return;
            }

            var limit = Limit;
            if (IsAll && limit > BigInteger.Zero && limit != Amount.Nanograms)
            {
                Amount.Nanograms = limit;
            }
            else
            {
                UpdateAmount();
            }
        }

        private bool IsAll => _all && Amount.IsPinned;

        private BigInteger Limit => _unstake
            ? State.Staking?.StakedAmount ?? 0
            : WalletHelper.StakingMax(State.BalanceNanograms);

        private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
        {
            if (!_sending)
            {
                Amount.HandleCharacter(args);
            }
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (!_sending)
            {
                Amount.HandleKey(e);
            }
        }

        private void Amount_Changed(object sender, EventArgs e)
        {
            _all &= Amount.IsPinned;

            if (!_sending)
            {
                UpdateAmount();
            }
        }

        private void UpdateAmount()
        {
            var nanograms = Amount.Nanograms;
            var valid = Validate(nanograms, out var error, out var topUp);
            var updating = State.IsStakingUpdating;

            Amount.Error = error;

            TopUpButton.Visibility = topUp ? Visibility.Visible : Visibility.Collapsed;
            UpdatingLabel.Visibility = updating ? Visibility.Visible : Visibility.Collapsed;
            AllButton.IsEnabled = Limit > BigInteger.Zero;

            IsPrimaryButtonEnabled = valid && !updating;

            if (nanograms > BigInteger.Zero)
            {
                PrimaryButtonContent = string.Format(_unstake ? Strings.WalletUnstakeAmountButton : Strings.WalletStakeAmountButton, Formatter.Grams(nanograms));
            }
            else
            {
                PrimaryButtonContent = _unstake ? Strings.WalletUnstakeTitle : Strings.WalletStakeTitle;
            }

            if (State.Staking is not TonWalletStakingInfo staking)
            {
                return;
            }

            if (_unstake)
            {
                UpdateReturn(staking, nanograms);
            }
            else
            {
                UpdateReward(staking, nanograms);
            }
        }

        private void UpdateReward(TonWalletStakingInfo staking, BigInteger nanograms)
        {
            var rate = WalletHelper.StakingRate(staking);

            if (nanograms > BigInteger.Zero)
            {
                InfoTitle.Text = string.Format(Strings.WalletStakeEarnTitle, WalletHelper.GramsEstimate(WalletHelper.StakingReward(staking, nanograms)));
                InfoText.Text = string.Format(Strings.WalletStakeEarnInfo, rate);
            }
            else
            {
                InfoTitle.Text = string.Format(Strings.WalletStakeEarnEmptyTitle, rate);
                InfoText.Text = Strings.WalletStakeEarnEmptyInfo;
            }
        }

        private void UpdateReturn(TonWalletStakingInfo staking, BigInteger nanograms)
        {
            // All of it, until something is typed.
            var amount = nanograms.IsZero ? staking.StakedAmount : BigInteger.Min(nanograms, staking.StakedAmount);
            var now = BigInteger.Min(amount, staking.AvailableAmount);
            var later = amount - now;

            UpdatePhoto(later > BigInteger.Zero);

            if (later.IsZero)
            {
                InfoTitle.Text = Strings.WalletUnstakeInstantTitle;
                InfoText.Text = Strings.WalletUnstakeInstantInfo;
                return;
            }

            var left = WalletHelper.StakingTimeLeft(staking);
            var when = left > TimeSpan.Zero
                ? string.Format(Strings.WalletStakingInTime, Locale.FormatTtl(Math.Max(60, (int)left.TotalSeconds)))
                : Strings.WalletStakingSoon;

            if (now.IsZero)
            {
                InfoTitle.Text = Strings.WalletUnstakeRoundTitle;
                InfoText.Text = string.Format(Strings.WalletUnstakeRoundInfo, WalletHelper.GramsSummary(later), when);
            }
            else
            {
                InfoTitle.Text = Strings.WalletUnstakeTwoPartsTitle;
                InfoText.Text = string.Format("① {0}\n② {1}",
                    string.Format(Strings.WalletUnstakePartNow, WalletHelper.GramsSummary(now)),
                    string.Format(Strings.WalletUnstakePartLater, WalletHelper.GramsSummary(later), when));
            }
        }

        private string _glyph;

        private void UpdatePhoto(bool later)
        {
            var glyph = later ? Icons.ClockFilled : Icons.ArrowTrendingLinesFilled;
            if (glyph != _glyph)
            {
                _glyph = glyph;
                Photo.Source = ProfilePictureSourceText.GetGlyph(glyph, 3);
            }
        }

        /// <summary>
        /// Whether the amount can be sent. Where it cannot, <paramref name="error"/> says why, or
        /// is null for there being nothing to say yet.
        /// </summary>
        private bool Validate(BigInteger nanograms, out string error, out bool topUp)
        {
            var state = State;

            error = null;
            topUp = false;

            if (state.Staking is not TonWalletStakingInfo staking || staking == _stale)
            {
                return false;
            }

            if (!state.IsStakingUpdating && HasPendingTransfer(state))
            {
                error = Strings.WalletStakingWaitTransfer;
            }
            else if (staking.IsHalted)
            {
                error = Strings.WalletStakingErrorHalted;
            }
            else if (staking.AreDepositsClosed && !_unstake)
            {
                error = Strings.WalletStakingErrorDepositsClosed;
            }
            else if (_unstake && staking.StakedAmount <= 0)
            {
                error = Strings.WalletStakingErrorNothing;
            }
            else if (_unstake && state.BalanceNanograms < WalletHelper.UnstakingValue + WalletHelper.StakingFeeReserve)
            {
                error = string.Format(Strings.WalletUnstakeNeedFee, Formatter.Grams(WalletHelper.UnstakingValue));
                topUp = true;
            }
            else if (nanograms.IsZero)
            {
                return false;
            }
            else if (_unstake)
            {
                if (nanograms < WalletHelper.UnstakingMin && !SendsAll(nanograms))
                {
                    error = string.Format(Strings.WalletStakeMinimum, Formatter.Grams(WalletHelper.UnstakingMin));
                }
                else if (nanograms > staking.StakedAmount)
                {
                    error = string.Format(Strings.WalletStakedAmount, WalletHelper.GramsSummary(staking.StakedAmount));
                }
            }
            else if (nanograms < WalletHelper.StakingMin)
            {
                error = string.Format(Strings.WalletStakeMinimum, Formatter.Grams(WalletHelper.StakingMin));
            }
            else if (nanograms > Limit)
            {
                error = nanograms <= state.BalanceNanograms
                    ? string.Format(Strings.WalletStakeNeedReserve, Formatter.Grams(Missing(state, nanograms)))
                    : Strings.WalletInsufficientFunds;
                topUp = true;
            }

            return error == null;
        }

        // Up to the next hundredth, so that what it asks for is never less than what is missing.
        private static BigInteger Missing(WalletState state, BigInteger nanograms)
        {
            const long hundredth = 10_000_000;

            var missing = nanograms + WalletHelper.StakingReserve + WalletHelper.StakingAllReserve - state.BalanceNanograms;
            return (missing + hundredth - 1) / hundredth * hundredth;
        }

        // Too little to ever be unstaked on its own cannot be left behind.
        private bool SendsAll(BigInteger nanograms)
        {
            return IsAll || (_unstake && Limit - nanograms < WalletHelper.UnstakingMin);
        }

        // The balance does not say yet what is on its way out.
        private static bool HasPendingTransfer(WalletState state)
        {
            foreach (var item in state.Activity)
            {
                if (item.State is TonWalletTransactionStatePending)
                {
                    return true;
                }
                else if (item.State is TonWalletTransactionStateSucceeded)
                {
                    break;
                }
            }

            return false;
        }

        private void Info_Click(object sender, RoutedEventArgs e)
        {
            if (State.Staking is TonWalletStakingInfo staking)
            {
                _navigationService.ShowPopup(new WalletStakingAboutPopup(staking, false));
            }
        }

        private void TopUp_Click(object sender, RoutedEventArgs e)
        {
            _navigationService.ShowPopup(new WalletSharePopup(_clientService, _wallet, _navigationService));
        }

        private void All_Click(object sender, RoutedEventArgs e)
        {
            var limit = Limit;
            if (_sending || limit <= BigInteger.Zero)
            {
                return;
            }

            _all = true;
            Amount.Nanograms = limit;
        }

        private async void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            var nanograms = Amount.Nanograms;
            if (_sending || State.IsStakingUpdating || !Validate(nanograms, out _, out _))
            {
                args.Cancel = true;
                return;
            }

            var deferral = args.GetDeferral();

            _sending = true;
            IsPrimaryButtonPending = true;

            var sent = await SendAsync(nanograms, SendsAll(nanograms));

            _sending = false;
            IsPrimaryButtonPending = false;

            if (!sent)
            {
                args.Cancel = true;
                UpdateAmount();

                _ = _wallet.RefreshStakingAsync();
            }

            deferral.Complete();
        }

        /// <summary>
        /// Answers whether the popup is done with. It is not where nothing was signed: the amount
        /// is still there for another try.
        /// </summary>
        private async Task<bool> SendAsync(BigInteger nanograms, bool all)
        {
            Function request = _unstake
                ? new GetTonWalletUnstakeTransaction(all ? 0 : (long)nanograms, all)
                : new GetTonWalletStakeTransaction(all ? 0 : (long)nanograms + WalletHelper.StakingReserve, all);

            var response = await _clientService.SendAsync(request);

            if (response is Error { Message: "WALLET_STAKING_POOL_UNREACHABLE" })
            {
                await Task.Delay(RetryDelay);
                response = await _clientService.SendAsync(request);
            }

            if (response is not TonWalletStakingTransaction transaction)
            {
                ShowError(response as Error);
                return false;
            }

            var balance = State.BalanceNanograms;
            var value = transaction.GramAmount;

            bool expected;

            if (_unstake)
            {
                expected = value > 0 && value <= WalletHelper.UnstakingValueMax;
            }
            else if (all)
            {
                expected = value > WalletHelper.StakingReserve && value <= balance;
            }
            else
            {
                expected = value == nanograms + WalletHelper.StakingReserve;
            }

            if (!expected)
            {
                Logger.Error("wallet staking refused a transaction of " + value);

                ShowMessage(Strings.WalletStakingErrorMismatch);
                return false;
            }

            if (value + WalletHelper.StakingFeeReserve > balance)
            {
                ShowMessage(Strings.WalletStakingErrorBalanceLow);
                return false;
            }

            if (!_unstake)
            {
                nanograms = value - WalletHelper.StakingReserve;
            }

            TonWalletTransactionType type = _unstake
                ? new TonWalletTransactionTypeStakingWithdrawalRequest()
                : new TonWalletTransactionTypeStakingDeposit(-(long)nanograms);

            using var lease = _wallet.CreateLease(_navigationService);

            try
            {
                var bound = await WalletHelper.EnsureBoundAsync(_clientService, _wallet, _navigationService, lease);
                if (!bound)
                {
                    return false;
                }

                var result = await _wallet.SendStakingTransactionAsync(transaction, type, lease);

                switch (result.Status)
                {
                    case WalletTransactionStatus.Sent:
                        ShowSent(nanograms, all);
                        return true;
                    case WalletTransactionStatus.InsufficientBalance:
                        ShowMessage(Strings.WalletStakingErrorBalanceLow);
                        return false;
                    case WalletTransactionStatus.Refused:
                        ShowError(result.Error);
                        return false;
                    default:
                        ShowMessage(Strings.WalletTransferFailed);
                        return false;
                }
            }
            catch (WalletTransferInProgressException)
            {
                ShowMessage(Strings.WalletStakingWaitTransfer);
                return false;
            }
            catch (WalletAccessDeniedException)
            {
                // Asked to authorize it and declined: an answer, not a failure.
                return false;
            }
            catch (WalletNotBoundException)
            {
                ShowMessage(Strings.WalletStakingErrorWalletUnavailable);
                return false;
            }
            catch (Exception ex)
            {
                Logger.Error("wallet staking failed: " + ex.Message);

                // Closed, because there is no being sure that nothing left.
                ShowMessage(Strings.WalletTransferFailed);
                return true;
            }
        }

        private void ShowSent(BigInteger nanograms, bool all)
        {
            string text;

            if (_unstake)
            {
                text = all ? Strings.WalletUnstakingAllSent : string.Format(Strings.WalletUnstakingSent, Formatter.Grams(nanograms));
            }
            else
            {
                text = string.Format(Strings.WalletStakingSent, Formatter.Grams(nanograms));
            }

            _navigationService.ShowToast(text, ToastPopupIcon.Success);
        }

        private void ShowError(Error error)
        {
            ShowMessage(error?.Message switch
            {
                "WALLET_STAKE_AMOUNT_TOO_SMALL" => Strings.WalletStakingErrorTooSmall,
                "WALLET_UNSTAKE_AMOUNT_TOO_SMALL" => Strings.WalletUnstakingErrorTooSmall,
                "WALLET_STAKING_DEPOSITS_CLOSED" => Strings.WalletStakingErrorDepositsClosed,
                "WALLET_STAKING_POOL_HALTED" => Strings.WalletStakingErrorHalted,
                "WALLET_STAKING_POOL_UNREACHABLE" => Strings.WalletStakingErrorUnreachable,
                "WALLET_STAKING_NOTHING" => Strings.WalletStakingErrorNothing,
                "WALLET_STAKING_BALANCE_LOW" => Strings.WalletStakingErrorBalanceLow,
                "WALLET_STAKING_DISABLED" => Strings.WalletStakingErrorDisabled,
                "WALLET_CREATING" => Strings.GiftOnchainErrorWalletCreating,
                "WALLET_UNAVAILABLE" => Strings.WalletStakingErrorWalletUnavailable,
                _ => string.Format(Strings.UnknownErrorCode, error?.Message)
            });
        }

        private void ShowMessage(string text)
        {
            _ = MessagePopup.ShowNestedAsync(XamlRoot, text, _unstake ? Strings.WalletUnstakeTitle : Strings.WalletStakeTitle, Strings.OK);
        }
    }
}
