//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Td.Api;
using Telegram.ViewModels.Communities;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Popups
{
    public sealed partial class CommunityPopup : ModalPopup
    {
        public CommunityViewModel ViewModel => DataContext as CommunityViewModel;

        private static readonly ChatList _chatListMain = new ChatListMain();

        public CommunityPopup()
        {
            InitializeComponent();

            Closing += OnClosing;
        }

        private void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            // Enter presses the button from the search box too.
            if (SearchField != null && SearchField.FocusState != FocusState.Unfocused)
            {
                args.Cancel = true;
            }
            else if (CanAddChat(ViewModel.Community))
            {
                args.Cancel = true;
                ViewModel.AddChat();
            }
        }

        private void OnClosing(ModalPopup sender, ModalPopupClosingEventArgs args)
        {
            // Escape reaches the popup as a dismissal before the search box sees the key, so
            // the first one leaves search rather than the popup.
            if (args.Result == ModalPopupResult.None && SearchRoot?.Visibility == Visibility.Visible)
            {
                args.Cancel = true;
                CloseSearch();
            }
        }

        #region Binding

        private ProfilePictureSource ConvertPhoto(Community community)
        {
            return community == null ? null : ProfilePictureSource.Community(ViewModel.ClientService, community);
        }

        private string ConvertName(Community community)
        {
            // The title row stands in for Title, so the dialog takes its name from here.
            _name = community?.Name;
            UpdateAutomationName();

            return _name ?? string.Empty;
        }

        private string _name;

        protected override string AutomationName => _name;

        private Visibility ConvertSettings(Community community)
        {
            return community != null && community.IsAdministrator() ? Visibility.Visible : Visibility.Collapsed;
        }

        // Administrators have them in the settings.
        private Visibility ConvertNotifications(Community community)
        {
            return community != null && community.HaveAccess && !community.IsAdministrator() ? Visibility.Visible : Visibility.Collapsed;
        }

        private string ConvertRequests(CommunityFullInfo fullInfo)
        {
            return Locale.Declension(Strings.R.CommunityPendingRequestsRow, fullInfo?.AddChatRequestCount ?? 0);
        }

        private Visibility ConvertRequestsVisibility(Community community, CommunityFullInfo fullInfo)
        {
            return community != null && community.CanEditChatList() && fullInfo?.AddChatRequestCount > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static bool CanAddChat(Community community)
        {
            return community != null && community.CanAddChat();
        }

        private string ConvertPrimaryButtonText(Community community)
        {
            return CanAddChat(community) ? Strings.CommunityAddAChatToCommunity : Strings.OK;
        }

        // A lone button only takes the whole width, which the longer text needs, in this layout.
        private ModalPopupButtonsLayout ConvertButtonsLayout(Community community)
        {
            return CanAddChat(community) ? ModalPopupButtonsLayout.Vertical : ModalPopupButtonsLayout.Horizontal;
        }

        #endregion

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenSettings();
        }

        private void Notifications_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenNotifications();
        }

        private void Requests_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenRequests();
        }

        #region Chats

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CommunityChat communityChat)
            {
                ViewModel.Open(communityChat);
            }
        }

        private void OnChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new TextListViewItem();
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
                args.ItemContainer.ContextRequested += OnContextRequested;
            }

            args.IsContainerPrepared = true;
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }

            var clientService = ViewModel.ClientService;

            if (args.ItemContainer.ContentTemplateRoot is ChatCell content && args.Item is CommunityChat communityChat && clientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                if (communityChat.GetCommunityChatType(clientService) == CommunityChatType.Joined)
                {
                    content.UpdateChat(clientService, chat, _chatListMain);
                }
                else
                {
                    content.UpdateChatWithSubtitle(clientService, chat, CommunityHelper.GetSubtitle(clientService, chat));
                }
            }

            args.Handled = true;
        }

        private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (ScrollingHost.ItemFromContainer(sender) is not CommunityChat communityChat || !ViewModel.CanRemove(communityChat))
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ViewModel.Remove, communityChat, Strings.CommunityMenuRemoveFromCommunity, Icons.Dismiss, destructive: true);
            flyout.ShowAt(sender, args);
        }

        #endregion

        #region Search

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            FindName(nameof(SearchRoot));

            TitleRoot.Visibility = Visibility.Collapsed;
            SearchRoot.Visibility = Visibility.Visible;
            SearchField.Focus(FocusState.Keyboard);
        }

        private void SearchBack_Click(object sender, RoutedEventArgs e)
        {
            CloseSearch();
        }

        private void CloseSearch()
        {
            ViewModel.Query = string.Empty;
            SearchField.Text = string.Empty;

            SearchRoot.Visibility = Visibility.Collapsed;
            TitleRoot.Visibility = Visibility.Visible;
        }

        private void OnSearchItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is Message message)
            {
                // Opening hides the popup, which OnClosing would otherwise turn into leaving search.
                CloseSearch();
                ViewModel.OpenMessage(message);
            }
        }

        private void OnSearchChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new TextListViewItem();
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
            }

            args.IsContainerPrepared = true;
        }

        private void OnSearchContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }

            if (args.Phase == 0)
            {
                args.RegisterUpdateCallback(2, OnSearchContainerContentChanging);
            }
            else if (args.ItemContainer.ContentTemplateRoot is ChatCell content && args.Item is Message message)
            {
                content.UpdateMessage(ViewModel.ClientService, message, false);
            }

            args.Handled = true;
        }

        #endregion
    }
}
