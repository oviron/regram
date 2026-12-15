//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Globalization.NumberFormatting;
using Windows.System.UserProfile;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Popups
{
    public sealed partial class SuggestPostPopup : ModalPopup
    {
        public long Minimum { get; set; } = 0;
        public long Maximum { get; set; } = long.MaxValue;

        public InputScopeNameValue InputScope { get; set; }
        public INumberFormatter2 Formatter { get; set; }

        private readonly IClientService _clientService;

        public SuggestPostPopup(IClientService clientService, InputSuggestedPostInfo suggestedPostInfo)
        {
            InitializeComponent();
            Formatter = GetRegionalSettingsAwareDecimalFormatter();

            _clientService = clientService;

            Title = Strings.PostSuggestionsOfferTitle;

            SendDateFooter.Text = string.Format("{0} {1}", Strings.PostSuggestionsAddTimeHint, string.Format(Strings.PostSuggestionsAddTimeHint2, (clientService.Options.SuggestedPostLifetimeMin / 3600.0).ToString("N0")));

            var scope = new InputScope();
            var name = new InputScopeName();

            name.NameValue = InputScopeNameValue.Number;

            scope.Names.Add(name);
            Label.InputScope = scope;

            var priceStar = suggestedPostInfo?.Price as SuggestedPostPriceStar;
            Label.Text = Formatter.FormatInt(priceStar?.StarCount ?? 0);

            Label.Focus(FocusState.Keyboard);
            Label.SelectionStart = Label.Text.Length;
            Label.Padding = new Thickness(36, Label.Padding.Top, Label.Padding.Right, Label.Padding.Bottom);

            if (suggestedPostInfo != null && suggestedPostInfo.SendDate != 0)
            {
                SendDate.Content = Telegram.Converters.Formatter.DateAt(suggestedPostInfo.SendDate);
            }

            // Suggested posts can no longer be paid in Grams, so a Gram price is dropped rather than carried over.
            SuggestedPostInfo = suggestedPostInfo == null || suggestedPostInfo.Price is SuggestedPostPriceStar
                ? suggestedPostInfo
                : new InputSuggestedPostInfo(null, suggestedPostInfo.SendDate);
        }

        public InputSuggestedPostInfo SuggestedPostInfo { get; private set; }

        // This was largely copied from Calculator's GetRegionalSettingsAwareDecimalFormatter()
        private DecimalFormatter GetRegionalSettingsAwareDecimalFormatter()
        {
            DecimalFormatter formatter = null;

            var currentLocale = Locale.GetUserDefaultLocaleName();
            if (currentLocale != null)
            {
                // GetUserDefaultLocaleName may return an invalid bcp47 language tag with trailing non-BCP47 friendly characters,
                // which if present would start with an underscore, for example sort order
                // (see https://msdn.microsoft.com/en-us/library/windows/desktop/dd373814(v=vs.85).aspx).
                // Therefore, if there is an underscore in the locale name, trim all characters from the underscore onwards.

                var underscore = currentLocale.IndexOf('_');
                if (underscore != -1)
                {
                    currentLocale.Substring(0, underscore);
                }

                if (Windows.Globalization.Language.IsWellFormed(currentLocale))
                {
                    formatter = new DecimalFormatter(new[] { currentLocale }, GlobalizationPreferences.HomeGeographicRegion);
                }
            }

            if (formatter == null)
            {
                formatter = new DecimalFormatter();
            }

            formatter.IntegerDigits = 1;
            formatter.FractionDigits = 0;

            return formatter;
        }

        public event EventHandler<InputPopupValidatingEventArgs> Validating;

        private void OnBeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
        {
            var newValue = (Formatter as INumberParser)?.ParseInt(args.NewText);
            if (newValue >= Minimum && newValue <= Maximum)
            {
                OnValueChanged(newValue.Value);
            }
            else
            {
                OnValueChanged(0);
                SuggestedPostInfo = new InputSuggestedPostInfo(null, SuggestedPostInfo?.SendDate ?? 0);

                if (newValue > Maximum)
                {
                    VisualUtilities.QueueCallbackForCompositionRendered(InvalidateToMaximum);
                }

                args.Cancel = args.NewText.Length > 0;
            }
        }

        private void InvalidateToMaximum()
        {
            var selectionStart = Label.SelectionStart;

            Label.Text = Formatter.FormatInt(Maximum);
            Label.SelectionStart = selectionStart + 1;

            VisualUtilities.ShakeView(InputRoot);
        }

        private void OnValueChanged(long value)
        {
            var xtr = value / 1000d;
            var usd = xtr * _clientService.Options.ThousandStarToUsdRate;

            SuggestedPostInfo = new InputSuggestedPostInfo(value > 0 ? new SuggestedPostPriceStar(value) : null, SuggestedPostInfo?.SendDate ?? 0);
            Price.Text = "~" + Telegram.Converters.Formatter.FormatAmount((long)usd, "USD");

            IsPrimaryButtonEnabled = value == 0 || (value >= _clientService.Options.SuggestedPostStarCountMin && value <= _clientService.Options.SuggestedPostStarCountMax);
            PrimaryButtonText = string.Format(Strings.PostSuggestionsOfferStars.ReplaceStar(Icons.Premium), value);
        }

        private void Label_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Enter)
            {
                return;
            }

            Hide(ModalPopupResult.Primary);
        }

        private void Label_TextChanged(object sender, TextChangedEventArgs e)
        {
            //IsPrimaryButtonEnabled = Label.Text.Length >= MinLength;
        }

        private async void SendDate_Click(object sender, RoutedEventArgs e)
        {
            var popup = new ChooseDateTimePopup
            {
                Title = Strings.PostSuggestionsAddTime,
                Content = Strings.PostSuggestionsAddTimeHint,
                PrimaryButtonContent = Strings.OK,
                SecondaryButtonContent = Strings.Cancel
            };

            var confirm = await popup.ShowAsync(XamlRoot);
            if (confirm == ModalPopupResult.Primary)
            {
                SuggestedPostInfo = new InputSuggestedPostInfo(SuggestedPostInfo?.Price, (int)popup.Value.ToUnixTimeSeconds());
                SendDate.Content = Telegram.Converters.Formatter.DateAt(popup.Value);
            }
        }
    }
}
