//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Navigation.Services;
using Telegram.Tau.Core;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.Tau.UI
{
    /// <summary>
    /// The dangerous-features risk consent. Primary is Disable and the default, so Enter
    /// always declines. Secondary is Enable: locked for <see cref="CountdownSeconds"/>,
    /// never focusable and never reachable by keyboard. Nothing closes the popup but a choice.
    /// </summary>
    public sealed partial class TauConsentPopup : ModalPopup
    {
        private const int CountdownSeconds = 10;

        private static readonly object _sync = new();
        private static Task<bool> _current;

        private readonly DispatcherTimer _timer;
        private Button _enableButton;
        private int _remaining = CountdownSeconds;
        private bool _decisionMade;

        public TauConsentPopup()
        {
            InitializeComponent();

            Title = TauStrings.Get("ConsentTitle");
            Body.Text = TauStrings.Get("ConsentBody");

            PrimaryButtonText = TauStrings.Get("ConsentDisable");
            UpdateCountdown();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += OnTick;

            Opened += OnOpened;
            Closing += OnClosing;
            Closed += OnClosed;
            PrimaryButtonClick += OnDisableClick;
            SecondaryButtonClick += OnEnableClick;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        /// <summary>
        /// Shows the consent if no decision for the current consent version exists yet.
        /// Concurrent callers (one per window) share the same popup. True if a choice was made.
        /// </summary>
        public static Task<bool> ShowIfPendingAsync(INavigationService navigation)
        {
            return TauSettings.IsPendingConsent
                ? ShowSharedAsync(navigation)
                : Task.FromResult(false);
        }

        /// <summary>
        /// Shows the consent unconditionally, so the user can change an earlier choice.
        /// </summary>
        public static Task ShowReconsiderAsync(INavigationService navigation)
        {
            return ShowSharedAsync(navigation);
        }

        private static Task<bool> ShowSharedAsync(INavigationService navigation)
        {
            lock (_sync)
            {
                if (_current is { IsCompleted: false })
                {
                    return _current;
                }

                return _current = ShowCoreAsync(navigation?.XamlRoot);
            }
        }

        private static async Task<bool> ShowCoreAsync(XamlRoot xamlRoot)
        {
            if (xamlRoot == null)
            {
                return false;
            }

            var popup = new TauConsentPopup();
            await popup.ShowQueuedAsync(xamlRoot);

            return popup._decisionMade;
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            // Pointer only: a button that cannot take focus cannot be pressed with Enter or Space.
            _enableButton = GetTemplateChild("SecondaryButton") as Button;

            if (_enableButton != null)
            {
                _enableButton.IsTabStop = false;
            }
        }

        private void OnOpened(ModalPopup sender, ModalPopupOpenedEventArgs args)
        {
            _timer.Start();
        }

        private void OnClosed(ModalPopup sender, ModalPopupClosedEventArgs args)
        {
            _timer.Stop();
        }

        private void OnTick(object sender, object e)
        {
            _remaining = Math.Max(0, _remaining - 1);
            UpdateCountdown();

            if (_remaining == 0)
            {
                _timer.Stop();
            }
        }

        private void UpdateCountdown()
        {
            var text = TauStrings.Get("ConsentEnable");

            SecondaryButtonText = _remaining > 0 ? $"{text} ({_remaining})" : text;
            IsSecondaryButtonEnabled = _remaining == 0;
        }

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            // Belt and braces: should Enable ever get focus, the keyboard still cannot press it.
            if (_enableButton != null
                && e.Key is VirtualKey.Enter or VirtualKey.Space or VirtualKey.GamepadA
                && FocusManagerEx.TryGetFocusedElement(XamlRoot) == _enableButton)
            {
                e.Handled = true;
            }
        }

        private void OnDisableClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            _decisionMade = true;
            TauSettings.SetConsent(ConsentDecision.Disabled);
        }

        private void OnEnableClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            if (_remaining > 0)
            {
                args.Cancel = true;
                return;
            }

            _decisionMade = true;
            TauSettings.SetConsent(ConsentDecision.Enabled);
        }

        private void OnClosing(ModalPopup sender, ModalPopupClosingEventArgs args)
        {
            // Escape, the back gesture and Hide() all end up here: only a choice may close.
            args.Cancel = !_decisionMade;
        }
    }
}
