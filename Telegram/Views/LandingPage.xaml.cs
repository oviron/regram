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
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Hosting;

namespace Telegram.Views
{
    /// <summary>
    /// What the detail pane shows while no chat is open: the tips, or folded away, a line asking
    /// for a chat.
    /// </summary>
    public sealed partial class LandingPage : NavigationPage, IActivablePage
    {
        // The tips stay folded until their content has landed, so they never appear half built,
        // but not for longer than this when a request is slow.
        private static readonly TimeSpan RevealTimeout = TimeSpan.FromSeconds(2);

        private INavigationService _navigationService;
        private IClientService _clientService;
        private IEventAggregator _aggregator;

        private MasterDetailView _masterDetail;

        private bool _revealed;

        public LandingPage()
        {
            InitializeComponent();
            DataContext = new object();

            Retention = PageRetention.Keep;
            Transition = PageTransition.None;
        }

        public void Activate(INavigationService navigationService)
        {
            _navigationService = navigationService;
            _clientService ??= navigationService.Session.Resolve<IClientService>();
            _aggregator ??= navigationService.Session.Resolve<IEventAggregator>();
        }

        public void Deactivate(bool navigating)
        {
            Tips?.SetActive(false);
        }

        public void PopupOpened()
        {
        }

        public void PopupClosed()
        {
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            if (_navigationService != null)
            {
                BlankPage.ResetChatTheme(_navigationService, ActualTheme, _clientService, _aggregator);
            }

            Tips?.Refresh();
            UpdateTips(false);
        }

        // A single column lays the page out at full size under the chat list, whose background
        // lets it show through, so it shows nothing there. The state is Unknown until the first
        // arrange, which counts as covered, so the tips are not realized for a column that
        // turns out to be single.
        private bool IsCovered => _masterDetail?.CurrentState is not (MasterDetailState.Compact or MasterDetailState.Expanded);

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _masterDetail = this.GetParent<MasterDetailView>();

            if (_masterDetail != null)
            {
                _masterDetail.ViewStateChanged += OnViewStateChanged;
            }

            UpdateCovered();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_masterDetail != null)
            {
                _masterDetail.ViewStateChanged -= OnViewStateChanged;
                _masterDetail = null;
            }
        }

        private void OnViewStateChanged(object sender, EventArgs e)
        {
            UpdateCovered();
        }

        private void UpdateCovered()
        {
            var covered = IsCovered;
            LayoutRoot.Visibility = covered ? Visibility.Collapsed : Visibility.Visible;

            if (covered)
            {
                Tips?.SetActive(false);
            }
            else
            {
                UpdateTips(false);
            }
        }

        private void ToggleTips_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.AreLandingTipsCollapsed = !AppSettings.AreLandingTipsCollapsed;
            UpdateTips(true);
        }

        private void UpdateTips(bool animate)
        {
            var collapsed = AppSettings.AreLandingTipsCollapsed;
            ToggleTips.Glyph = collapsed ? Icons.LightbulbFilled : Icons.Dismiss;

            if (IsCovered)
            {
                return;
            }

            if (Tips == null)
            {
                if (collapsed || _navigationService == null)
                {
                    ShowHideSelectChat(true);
                    return;
                }

                FindName(nameof(Tips));

                Tips.Initialize(_navigationService);
                ShowHideTips(false, false);

                Reveal();
            }
            else if (_revealed)
            {
                ShowHideTips(!collapsed, animate);
            }
        }

        private async void Reveal()
        {
            var load = Tips.LoadAsync();
            await Task.WhenAny(load, Task.Delay(RevealTimeout));

            _revealed = true;
            ShowHideTips(!AppSettings.AreLandingTipsCollapsed, true);
        }

        private void ShowHideSelectChat(bool show)
        {
            ElementComposition.GetElementVisual(SelectChat).Opacity = show ? 1 : 0;
            UpdateSelectChatAccessibility(show);
        }

        // The line only fades, so a screen reader would still read it under the tips.
        private void UpdateSelectChatAccessibility(bool show)
        {
            AutomationProperties.SetAccessibilityView(SelectChatText, show ? AccessibilityView.Content : AccessibilityView.Raw);
        }

        // The tips fade with a slight zoom, while the line under them cross-fades the other way.
        private void ShowHideTips(bool show, bool animate)
        {
            var tips = ElementComposition.GetElementVisual(Tips);
            var selectChat = ElementComposition.GetElementVisual(SelectChat);

            var scale = show ? Vector3.One : new Vector3(0.96f, 0.96f, 1);

            Tips.IsHitTestVisible = show;
            Tips.SetActive(show && !IsCovered);

            UpdateSelectChatAccessibility(!show);

            if (show)
            {
                Tips.Visibility = Visibility.Visible;
            }

            // The tips fill the page, so its centre is theirs, and it is laid out even while they
            // are collapsed.
            tips.CenterPoint = new Vector3(ActualSize / 2, 0);

            if (!animate)
            {
                tips.Opacity = show ? 1 : 0;
                tips.Scale = scale;
                selectChat.Opacity = show ? 0 : 1;
                return;
            }

            var compositor = tips.Compositor;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            var duration = Constants.FastAnimation;

            var scaleAnimation = compositor.CreateVector3KeyFrameAnimation();
            scaleAnimation.InsertKeyFrame(1, scale);
            scaleAnimation.Duration = duration;

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(1, show ? 1 : 0);
            opacity.Duration = duration;

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, show ? 0 : 1);
            fade.Duration = duration;

            tips.StartAnimation("Scale", scaleAnimation);
            tips.StartAnimation("Opacity", opacity);
            selectChat.StartAnimation("Opacity", fade);

            batch.End();

            if (!show)
            {
                batch.Completed += HideBatch_Completed;
            }
        }

        // Collapsed once folded away, so that nothing on the cards is read out or plays.
        private void HideBatch_Completed(object sender, CompositionBatchCompletedEventArgs args)
        {
            if (sender is CompositionScopedBatch batch)
            {
                batch.Completed -= HideBatch_Completed;
            }

            if (Tips != null && AppSettings.AreLandingTipsCollapsed)
            {
                Tips.Visibility = Visibility.Collapsed;
            }
        }
    }
}
