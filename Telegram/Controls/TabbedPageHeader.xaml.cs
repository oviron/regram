//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Windows.UI;
using Windows.UI.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls
{
    public sealed partial class TabbedPageHeader : UserControl
    {
        private GestureRecognizer _recognizer;
        private object _sender;

        public TabbedPageHeader()
        {
            InitializeComponent();

#if !WINUI3
            LayoutRoot.Background = new SolidColorBrush(Colors.Transparent);
#endif

            InitializeHolding(BackButton);
            InitializeHolding(ForwardButton);

            Unloaded += OnUnloaded;
        }

        // The recognizer is no XAML object, so the garbage collector can't see through its
        // reference to the handler: left subscribed, it keeps this and the whole page alive.
        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_recognizer != null)
            {
                _recognizer.Holding -= OnHolding;
                _recognizer = null;
            }
        }

        private void OnHolding(GestureRecognizer sender, HoldingEventArgs args)
        {
            if (args.HoldingState == HoldingState.Started)
            {
                if (_sender == BackButton)
                {
                    BackButton.ReleasePointerCaptures();
                    GoBackRequested?.Invoke(BackButton, args);
                }
                else if (_sender == ForwardButton)
                {
                    ForwardButton.ReleasePointerCaptures();
                    GoForwardRequested?.Invoke(ForwardButton, args);
                }

                _sender = null;
            }
        }

        private void InitializeHolding(UIElement element)
        {
            element.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressed), true);
            element.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
            element.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnPointerCanceled), true);
            element.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleased), true);
        }

        private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_recognizer == null)
            {
                _recognizer = new GestureRecognizer();
                _recognizer.GestureSettings = GestureSettings.HoldWithMouse;
                _recognizer.Holding += OnHolding;
            }

            _sender = sender;
            _recognizer.TryProcessDownEvent(e.GetCurrentPoint(this));
        }

        private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            _sender = sender;
            _recognizer?.TryProcessMoveEvents(e.GetIntermediatePoints(this));
        }

        private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            _sender = sender;
            _recognizer?.TryCompleteGesture();
        }

        private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
        {
            _sender = sender;
            _recognizer?.TryProcessUpEvent(e.GetCurrentPoint(this));
        }

        public bool CanGoBack
        {
            get => BackButton.IsEnabled;
            set => BackButton.IsEnabled = value;
        }

        public bool CanGoForward
        {
            get => ForwardButton.IsEnabled;
            set => ForwardButton.IsEnabled = value;
        }

        public event RoutedEventHandler GoBackClick
        {
            add => BackButton.Click += value;
            remove => BackButton.Click -= value;
        }

        public event EventHandler<UIElement, object> GoBackRequested;

        public event RoutedEventHandler GoForwardClick
        {
            add => ForwardButton.Click += value;
            remove => ForwardButton.Click -= value;
        }

        public event EventHandler<UIElement, object> GoForwardRequested;

        public Uri Source
        {
            set
            {
                if (value != null)
                {
                    var pathAndQuery = value.PathAndQuery;
                    if (pathAndQuery == "/")
                    {
                        pathAndQuery = string.Empty;
                    }

                    SourceText.Text = value.Host + pathAndQuery + value.Fragment;

                    DomainText.Text = value.Host;
                    PathText.Text = pathAndQuery + value.Fragment;
                }
            }
        }

        /// <summary>
        /// In place of <see cref="Source"/>, for a page that has no address.
        /// </summary>
        public string FileName
        {
            set
            {
                SourceText.Text = value;
                DomainText.Text = value;
                PathText.Text = string.Empty;
            }
        }

        public object Options
        {
            get => OptionsPresenter.Content;
            set => OptionsPresenter.Content = value;
        }

        private void BackButton_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            GoBackRequested?.Invoke(sender, args);
        }

        private void ForwardButton_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            GoForwardRequested?.Invoke(sender, args);
        }
    }
}
