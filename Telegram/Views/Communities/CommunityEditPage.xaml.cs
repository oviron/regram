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

namespace Telegram.Views.Communities
{
    public sealed partial class CommunityEditPage : HostedPage
    {
        public CommunityEditViewModel ViewModel => DataContext as CommunityEditViewModel;

        public CommunityEditPage()
        {
            InitializeComponent();
            Title = Strings.CommunitySettingsTitle;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.Continue();
        }

        private void SetPhoto_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.SetPhoto();
        }

        private void CreatePhoto_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.CreatePhoto();
        }

        private void DeletePhoto_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.DeletePhoto();
        }

        private void Administrators_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenAdministrators();
        }

        private void Banned_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenBanned();
        }

        private void Requests_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenRequests();
        }

        private void Notifications_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.OpenNotifications();
        }

        private void AddChat_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.AddChat();
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.Delete();
        }

        #region Binding

        private ProfilePictureSource ConvertPhoto(Community community)
        {
            return community == null ? null : ProfilePictureSource.Community(ViewModel.ClientService, community);
        }

        private string ConvertSetPhoto(Community community)
        {
            return community?.Photo != null ? Strings.CommunitySettingsChangePhoto : Strings.CommunitySettingsSetPhoto;
        }

        private string ConvertWhoCanAddChats(bool members)
        {
            return members ? Strings.CommunityWhoCanAddChatsAllMembersInfo : Strings.CommunityWhoCanAddChatsOnlyAdminsInfo;
        }

        private string ConvertAdministrators(CommunityFullInfo fullInfo)
        {
            return fullInfo?.AdministratorCount.ToString("N0") ?? string.Empty;
        }

        private string ConvertBanned(CommunityFullInfo fullInfo)
        {
            return fullInfo?.BannedCount.ToString("N0") ?? string.Empty;
        }

        private string ConvertRequests(CommunityFullInfo fullInfo)
        {
            return fullInfo?.AddChatRequestCount.ToString("N0") ?? string.Empty;
        }

        private bool ConvertIsReadOnly(Community community)
        {
            return community == null || !community.CanChangeInfo();
        }

        private Visibility ConvertChangeInfo(Community community)
        {
            return ConvertVisibility(community != null && community.CanChangeInfo());
        }

        private Visibility ConvertDeletePhoto(Community community)
        {
            return ConvertVisibility(community?.Photo != null);
        }

        private Visibility ConvertBanMembers(Community community)
        {
            return ConvertVisibility(community != null && community.CanBanMembers());
        }

        private Visibility ConvertEditChatList(Community community)
        {
            return ConvertVisibility(community != null && community.CanEditChatList());
        }

        private Visibility ConvertAddChat(Community community)
        {
            return ConvertVisibility(community != null && community.CanAddChat());
        }

        private Visibility ConvertDelete(Community community)
        {
            return ConvertVisibility(community?.Status is CommunityMemberStatusCreator);
        }

        private static Visibility ConvertVisibility(bool visible)
        {
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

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
                args.ItemContainer = new TableListViewItem();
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

            if (args.ItemContainer.ContentTemplateRoot is ProfileCell content && args.Item is CommunityChat communityChat && clientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                content.UpdateChat(clientService, chat, 36);
                content.Subtitle = CommunityHelper.GetSubtitle(clientService, chat);
            }

            args.Handled = true;
        }

        private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (ScrollingHost.ItemFromContainer(sender) is not CommunityChat communityChat || !ViewModel.ClientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                return;
            }

            var flyout = new MenuFlyout();

            var type = communityChat.GetCommunityChatType(ViewModel.ClientService);
            if (type is CommunityChatType.Joined or CommunityChatType.CanView)
            {
                flyout.CreateFlyoutItem(ViewModel.Open, communityChat, CommunityHelper.IsBot(chat.Type)
                    ? Strings.CommunityMenuViewBot
                    : CommunityHelper.IsChannel(chat.Type)
                    ? Strings.CommunityMenuViewChannel
                    : Strings.CommunityMenuViewGroup, Icons.ChatEmpty);
            }

            if (ViewModel.CanRemove(communityChat))
            {
                flyout.CreateFlyoutItem(ViewModel.Remove, communityChat, Strings.CommunityMenuRemoveFromCommunity, Icons.Dismiss, destructive: true);
            }

            flyout.ShowAt(sender, args);
        }

        #endregion
    }
}
