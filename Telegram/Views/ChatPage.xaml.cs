//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Delegates;
using Windows.UI.Composition;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views
{
    public sealed partial class ChatPage : HostedPage, IChatPage
    {
        public DialogViewModel ViewModel => DataContext as DialogViewModel;

        public ChatPage()
        {
            InitializeComponent();

            // Resident, it stays in the tree between chats and while the pane is empty, so a chat
            // opens without the page being loaded again.
            Retention = ApiInfo.IsXbox
                ? PageRetention.Discard
                : PageRetention.Resident;
            Transition = PageTransition.None;

            // Reused for another chat, the view keeps the last one on screen until the new one is loaded.
            DefersInPlaceTransition = true;
        }

        public override string GetTitle()
        {
            return View.ChatTitle;
        }

        public override HostedPagePositionBase GetPosition()
        {
            return null;
        }

        public void OnBackRequested(BackRequestedRoutedEventArgs args)
        {
            View.OnBackRequested(args);
        }

        public void Search()
        {
            View.Search();
        }

        public void Deactivate(bool navigation)
        {
            View.Deactivate(navigation);

            if (navigation)
            {
                return;
            }

            DataContext = new object();
        }

        public void Activate(INavigationService navigationService)
        {
            var viewModel = navigationService.Session.Resolve<DialogViewModel, IDialogDelegate>(View);
            viewModel.NavigationService = navigationService;
            DataContext = viewModel;
            View.Activate(viewModel);
        }

        protected override void OnParked()
        {
            View.Park();
        }

        public void PopupOpened()
        {
            View.PopupOpened();
        }

        public void PopupClosed()
        {
            View.PopupClosed();
        }

        public void StartBannerAnimation(ScalarKeyFrameAnimation translate)
        {
            View.StartBannerAnimation(translate);
        }

        public void CompleteBannerAnimation()
        {
            View.CompleteBannerAnimation();
        }
    }
}
