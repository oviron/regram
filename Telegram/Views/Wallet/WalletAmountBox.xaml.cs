//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Globalization;
using System.Numerics;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Native.Graphics;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Services.Wallet;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Wallet
{
    /// <summary>
    /// An amount of grams being typed, in grams or in the chosen currency.
    /// </summary>
    public sealed partial class WalletAmountBox : StackPanel
    {
        private IClientService _clientService;
        private WalletState _state = WalletState.None;

        // Whether the field holds the chosen currency rather than grams. What is sent is always in
        // grams; this only decides which of the two the user is typing.
        private bool _inCurrency;

        // Set while the code writes the field, so that a swap is not mistaken for typing.
        private bool _updating;

        // What the field means, when the field cannot say it exactly. The chosen currency has two
        // decimals and grams have nine, so rendering an amount into money truncates it and reading
        // that back truncates again - always downward, because BigInteger division rounds towards
        // zero. Swapping back and forth without typing would walk the amount to nothing. So a swap
        // pins the amount it converted, every read prefers the pin, and the first keystroke drops
        // it.
        private BigInteger? _pinned;

        public WalletAmountBox()
        {
            InitializeComponent();

            Amount.Validate = ValidateAmount;

            SwapGlyph.Text = Icons.ArrowSort;
            SuffixGram.Text = GramSuffix;
        }

        public void Initialize(IClientService clientService, WalletState state)
        {
            _clientService = clientService;
            UpdateState(state);

            PrefixCurrency.Text = CurrencySymbol;
            SuffixCurrency.Text = Currency;
        }

        /// <summary>
        /// The amount was typed, swapped or set.
        /// </summary>
        public event EventHandler Changed;

        /// <summary>
        /// Whether what the field holds was set rather than typed since.
        /// </summary>
        public bool IsPinned => _pinned != null;

        /// <summary>
        /// The stone beside the amount, which is what flies out of the popup when a transfer leaves.
        /// </summary>
        public Scene3DPanel Stone => Diamond;

        /// <summary>
        /// What the field holds, or zero while it holds nothing that parses. Set, it is shown as
        /// though it had been typed.
        /// </summary>
        public BigInteger Nanograms
        {
            get => Read();
            set
            {
                Show(value);
                RaiseChanged();
            }
        }

        /// <summary>
        /// What is wrong with the amount, or null.
        /// </summary>
        public string Error
        {
            get => Validation.Text;
            set
            {
                Validation.Text = value ?? string.Empty;
                Validation.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// The field is not a text box: nothing gives it focus on its own.
        /// </summary>
        public void FocusField()
        {
            Amount.Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// The balance, the currency and its rate, all of which move while a popup is up.
        /// </summary>
        public void UpdateState(WalletState state)
        {
            _state = state;

            // The rates may have just arrived, or gone: the swap is only offered while there is
            // something to swap into.
            SwapButton.IsEnabled = _inCurrency || state.CurrencyRate > 0;

            UpdateConverted(Read());
        }

        private const string GramSuffix = "GRAM";

        /// <summary>
        /// What the field holds, in nanograms, or zero while it holds nothing that parses.
        /// </summary>
        private BigInteger Read()
        {
            // The pin is what the user entered; the field is only how it is being shown. Sending
            // the pin rather than the rendering is also what keeps the fee and the button
            // agreeing with themselves across a swap.
            if (_pinned is BigInteger pinned)
            {
                return pinned;
            }

            if (!TryParseUnits(Amount.Text, _inCurrency ? Formatter.GetAmountExponent(Currency) : TonDecimals, out var units))
            {
                return BigInteger.Zero;
            }

            if (!_inCurrency)
            {
                return units;
            }

            // Typed in money: through the rate, and back to the smallest unit the chain deals in.
            // Zero when the rate is not known, which reads as nothing typed and leaves the button
            // disabled - the one answer that cannot send the wrong amount.
            return WalletHelper.TryToNanograms(_clientService, _state, units, Formatter.GetAmountExponent(Currency), out var nanograms)
                ? nanograms
                : BigInteger.Zero;
        }

        private const int TonDecimals = 9;

        private string Currency => _state.Currency ?? "USD";

        private string CurrencySymbol
        {
            get
            {
                try
                {
                    var formatter = Locale.GetCurrencyFormatter(Currency);
                    if (formatter.Symbol != Currency)
                    {
                        return formatter.Symbol ?? string.Empty;
                    }

                    return string.Empty;
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        /// <summary>
        /// An amount as it would have been typed: no group separators, and no trailing zeros.
        /// </summary>
        /// <remarks>
        /// The formatters group thousands, which is right everywhere an amount is read and wrong
        /// in the one place it is written - the field holds what <see cref="TryParseUnits"/> reads
        /// back, and that treats a group separator as a decimal one and gives up.
        /// </remarks>
        private static string Typed(BigInteger units, int exponent)
        {
            if (units <= BigInteger.Zero)
            {
                return string.Empty;
            }

            var scale = BigInteger.Pow(10, exponent);
            var whole = BigInteger.DivRem(units, scale, out var rest);

            var text = whole.ToString(CultureInfo.InvariantCulture);
            if (rest.IsZero)
            {
                return text;
            }

            var fraction = rest.ToString(CultureInfo.InvariantCulture)
                .PadLeft(exponent, '0')
                .TrimEnd('0');

            return text + LocaleService.Current.CurrentCulture.NumberFormat.NumberDecimalSeparator + fraction;
        }

        /// <summary>
        /// Reads a typed amount as an exact integer of its smallest unit.
        /// </summary>
        /// <remarks>
        /// Never through a double: a tenth is not one, and an amount of money must arrive as the
        /// number that was typed.
        /// </remarks>
        private static bool TryParseUnits(string text, int exponent, out BigInteger units)
        {
            units = BigInteger.Zero;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var separator = text.IndexOfAny(Separators);

            var whole = separator < 0 ? text : text.Substring(0, separator);
            var fraction = separator < 0 ? string.Empty : text.Substring(separator + 1);

            if (fraction.Length > exponent)
            {
                return false;
            }

            if (!IsDigits(whole) || !IsDigits(fraction))
            {
                return false;
            }

            var scale = BigInteger.Pow(10, exponent);

            units = (whole.Length > 0 ? BigInteger.Parse(whole) : BigInteger.Zero) * scale;

            if (fraction.Length > 0)
            {
                units += BigInteger.Parse(fraction.PadRight(exponent, '0'));
            }

            return true;
        }

        private static readonly char[] Separators = new[] { '.', ',' };

        private static bool IsDigits(string value)
        {
            foreach (var character in value)
            {
                if (character is < '0' or > '9')
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Offers the field what was typed at the popup, whichever part of it holds focus.
        /// </summary>
        public void HandleCharacter(CharacterReceivedRoutedEventArgs args)
        {
            if (args.Handled = Amount.TryAppend(args.Character))
            {
                Diamond.Kick(args.Character == '\b' ? -360 : 250);
            }
        }

        /// <summary>
        /// Ctrl+V and Ctrl+Z, which arrive as control characters that the field would otherwise be
        /// offered as digits.
        /// </summary>
        public void HandleKey(KeyRoutedEventArgs e)
        {
            if (!WindowContext.IsKeyDown(VirtualKey.Control))
            {
                return;
            }

            if (e.Key == VirtualKey.V)
            {
                e.Handled = true;
                PasteAmount();
            }
            else if (e.Key == VirtualKey.Z)
            {
                if (e.Handled = Amount.TryUndo())
                {
                    Diamond.Kick(-360);
                }
            }
        }

        /// <summary>
        /// Puts the clipboard in the field, if it holds an amount.
        /// </summary>
        /// <remarks>
        /// It replaces rather than inserts, because the field has no caret for a paste to land at -
        /// see <see cref="AmountTextBlock.TryReplace"/>. Anything that is not a number is left
        /// alone rather than partly taken: half a pasted string is not an amount the user meant.
        /// </remarks>
        private async void PasteAmount()
        {
            var clipboard = ClipboardEx.TryGetContent();
            if (clipboard == null || !clipboard.Contains(StandardDataFormats.Text))
            {
                return;
            }

            try
            {
                Amount.TryReplace(await clipboard.GetTextAsync());
            }
            catch
            {
                // Reading it is a remote call and the other side can go away mid-paste.
            }
        }

        /// <summary>
        /// Whether the field will take what this keystroke would make of it.
        /// </summary>
        /// <remarks>
        /// More decimals than the unit has are refused rather than silently dropped, so that what
        /// is on screen is what will be sent. The unit changes with the swap, which is why this is
        /// asked per keystroke rather than settled once.
        /// </remarks>
        private bool ValidateAmount(string text)
        {
            var exponent = _inCurrency ? Formatter.GetAmountExponent(Currency) : TonDecimals;

            if (!TryParseUnits(text, exponent, out var units))
            {
                return false;
            }

            // Nanograms go on the wire as an int64, so long.MaxValue of them is the ceiling. In
            // grams that is 9223372036.854775807 and the field stops there; in money it is
            // whatever the rate makes of the same amount, so more digits are allowed for it.
            if (!_inCurrency)
            {
                return units <= long.MaxValue;
            }

            // No rate is not a reason to refuse a keystroke: nothing typed here can be sent
            // either, because Nanograms answers zero and the button stays down.
            return !WalletHelper.TryToNanograms(_clientService, _state, units, exponent, out var nanograms)
                || nanograms <= long.MaxValue;
        }

        private void Amount_TextChanged(object sender, EventArgs e)
        {
            if (_updating)
            {
                return;
            }

            // Typed, so the field is the truth again.
            _pinned = null;

            RaiseChanged();
        }

        private void RaiseChanged()
        {
            UpdateConverted(Read());
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// The same amount the other way round, under the field.
        /// </summary>
        /// <remarks>
        /// Blank rather than approximate while the rates are still coming: an amount converted at
        /// no rate is not a rough answer, it is a different currency's number wearing this one's
        /// name. The field itself is always grams or always the chosen currency, so nothing here
        /// is lost by saying nothing.
        /// </remarks>
        private void UpdateConverted(BigInteger nanograms)
        {
            if (_inCurrency)
            {
                Converted.Text = string.Format("{0} {1}", Formatter.GramExact(nanograms).Join(), GramSuffix);
            }
            else if (WalletHelper.TryToCurrency(_clientService, _state, nanograms, out var amount))
            {
                Converted.Text = string.Format("\u2248 {0}", Formatter.FormatAmountExact(amount, WalletHelper.CurrencyDecimals, Currency));
            }
            else
            {
                Converted.Text = string.Empty;
            }
        }

        private void Swap_Click(object sender, RoutedEventArgs e)
        {
            // Nothing to swap into while the rates are still coming: the field would be handed an
            // amount converted at no rate, and the button would then send it.
            if (!_inCurrency && _state.CurrencyRate <= 0)
            {
                return;
            }

            var nanograms = Read();

            _inCurrency = !_inCurrency;
            ShowHideCurrency(_inCurrency);

            Show(nanograms);
            RaiseChanged();
        }

        private void Show(BigInteger nanograms)
        {
            _pinned = nanograms > BigInteger.Zero ? nanograms : null;
            _updating = true;

            try
            {
                if (_inCurrency)
                {
                    var exponent = Formatter.GetAmountExponent(Currency);

                    Amount.Text = WalletHelper.TryToCurrency(_clientService, _state, nanograms, out var amount)
                        ? Typed(Formatter.Rescale(amount, WalletHelper.CurrencyDecimals, exponent), exponent)
                        : string.Empty;
                }
                else
                {
                    Amount.Text = Typed(nanograms, TonDecimals);
                }
            }
            finally
            {
                _updating = false;
            }
        }

        private bool _currencyCollapsed = true;
        private bool _currencySwapped;
        private int _currencyGeneration;

        private async void ShowHideCurrency(bool show)
        {
            if (_currencyCollapsed != show)
            {
                return;
            }

            var generation = ++_currencyGeneration;

            _currencyCollapsed = !show;
            PrefixGram.Visibility = Visibility.Visible;
            SuffixGram.Visibility = Visibility.Visible;

            PrefixCurrency.Visibility = Visibility.Visible;
            SuffixCurrency.Visibility = Visibility.Visible;

            if (!_currencySwapped)
            {
                _currencySwapped = true;
                await Amount.UpdateLayoutAsync();
            }

            var batch = BootStrapper.Current.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (s, args) =>
            {
                if (generation != _currencyGeneration)
                {
                    return;
                }

                PrefixCurrency.Margin = new Thickness(0);
                SuffixCurrency.Margin = new Thickness(0);

                PrefixGram.Margin = new Thickness(0);
                SuffixGram.Margin = new Thickness(0);

                if (_currencyCollapsed)
                {
                    PrefixCurrency.Visibility = Visibility.Collapsed;
                    SuffixCurrency.Visibility = Visibility.Collapsed;
                }
                else
                {
                    PrefixGram.Visibility = Visibility.Collapsed;
                    SuffixGram.Visibility = Visibility.Collapsed;
                }
            };

            ShowHideCurrencyPrefix(show);
            ShowHideCurrencySuffix(show);

            batch.End();
        }

        private void ShowHideCurrencyPrefix(bool show)
        {
            FrameworkElement next = show ? PrefixCurrency : PrefixGram;
            FrameworkElement prev = show ? PrefixGram : PrefixCurrency;

            var nextVisual = ElementComposition.GetElementVisual(next);
            var prevVisual = ElementComposition.GetElementVisual(prev);

            Canvas.SetZIndex(next, 1);
            Canvas.SetZIndex(prev, 0);

            ElementCompositionPreview.SetIsTranslationEnabled(PrefixGram, true);
            ElementCompositionPreview.SetIsTranslationEnabled(PrefixCurrency, true);

            nextVisual.CenterPoint = new Vector3(nextVisual.Size.X / 2, 0, 0);

            // A spring rather than a curve: the symbol swings in and settles, which reads as the
            // one mark turning over rather than as two marks crossfading.
            var anim = prevVisual.Compositor.CreateSpringScalarAnimation();
            anim.InitialValue = show ? 35 : -35;
            anim.FinalValue = 0;
            anim.DampingRatio = 0.5f;

            var translation = prevVisual.Compositor.CreateScalarKeyFrameAnimation();
            translation.InsertKeyFrame(0, show ? 8 : -8);
            translation.InsertKeyFrame(1, 0);

            var easing = prevVisual.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1));

            var fadeOut = prevVisual.Compositor.CreateScalarKeyFrameAnimation();
            fadeOut.InsertKeyFrame(0, 1);
            fadeOut.InsertKeyFrame(1, 0, easing);
            fadeOut.Duration = Constants.FastAnimation;

            var fadeIn = prevVisual.Compositor.CreateScalarKeyFrameAnimation();
            fadeIn.InsertKeyFrame(0, 0);
            fadeIn.InsertKeyFrame(1, 1, easing);
            fadeIn.Duration = Constants.FastAnimation;

            prevVisual.StartAnimation("Opacity", fadeOut);
            nextVisual.StartAnimation("Opacity", fadeIn);

            nextVisual.StartAnimation("RotationAngleInDegrees", anim);
            nextVisual.StartAnimation("Translation.X", translation);

            if (next.ActualSize.X < prev.ActualSize.X)
            {
                prev.Margin = new Thickness(next.ActualSize.X - prev.ActualSize.X, 0, 0, 0);
            }
            else
            {
                prev.Margin = new Thickness();
            }

            next.Margin = new Thickness();
        }

        private void ShowHideCurrencySuffix(bool show)
        {
            var next = show ? SuffixCurrency : SuffixGram;
            var prev = show ? SuffixGram : SuffixCurrency;

            var nextVisual = ElementComposition.GetElementVisual(next);
            var prevVisual = ElementComposition.GetElementVisual(prev);

            nextVisual.CenterPoint = new Vector3(nextVisual.Size.X / 2, -4, 0);
            prevVisual.CenterPoint = new Vector3(prevVisual.Size.X / 2, prevVisual.Size.Y - 4, 0);

            var easing = prevVisual.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1));

            var fadeOut = prevVisual.Compositor.CreateScalarKeyFrameAnimation();
            fadeOut.InsertKeyFrame(0, 1);
            fadeOut.InsertKeyFrame(1, 0, easing);
            fadeOut.Duration = Constants.FastAnimation;

            var fadeIn = prevVisual.Compositor.CreateScalarKeyFrameAnimation();
            fadeIn.InsertKeyFrame(0, 0);
            fadeIn.InsertKeyFrame(1, 1, easing);
            fadeIn.Duration = Constants.FastAnimation;

            var slideOut = prevVisual.Compositor.CreateVector3KeyFrameAnimation();
            slideOut.InsertKeyFrame(0, new Vector3(1, 1, 1));
            slideOut.InsertKeyFrame(1, new Vector3(1, 0, 1), easing);
            slideOut.Duration = Constants.FastAnimation;

            var slideIn = prevVisual.Compositor.CreateVector3KeyFrameAnimation();
            slideIn.InsertKeyFrame(0, new Vector3(1, 0, 1));
            slideIn.InsertKeyFrame(1, new Vector3(1, 1, 1), easing);
            slideIn.Duration = Constants.FastAnimation;

            prevVisual.StartAnimation("Opacity", fadeOut);
            nextVisual.StartAnimation("Opacity", fadeIn);
            prevVisual.StartAnimation("Scale", slideOut);
            nextVisual.StartAnimation("Scale", slideIn);

            if (next.ActualSize.X < prev.ActualSize.X)
            {
                prev.Margin = new Thickness(0, 0, next.ActualSize.X - prev.ActualSize.X, 0);
            }
            else
            {
                prev.Margin = new Thickness();
            }

            next.Margin = new Thickness();
        }
    }
}
