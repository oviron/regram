//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;

namespace Telegram.Controls
{
    /// <summary>
    /// The community a chat belongs to, in the pages that edit the chat.
    /// </summary>
    public sealed partial class ChatCommunityPanel : HeaderedControl
    {
        private long _communityId;

        public ChatCommunityPanel()
        {
            InitializeComponent();
        }

        public event RoutedEventHandler AddClick;
        public event RoutedEventHandler OpenClick;
        public event RoutedEventHandler RemoveClick;

        public async void UpdateCommunity(IClientService clientService, ChatType type, long communityId)
        {
            _communityId = communityId;

            var bot = CommunityHelper.IsBot(type);
            var channel = CommunityHelper.IsChannel(type);

            if (communityId == 0)
            {
                AddButton.Content = bot
                    ? Strings.CommunityAddBotToCommunity
                    : channel
                    ? Strings.CommunityAddChannelToCommunity
                    : Strings.CommunityAddGroupToCommunity;
                Footer = bot
                    ? Strings.CommunityAddBotToCommunityInfo
                    : channel
                    ? Strings.CommunityAddChannelToCommunityInfo
                    : Strings.CommunityAddGroupToCommunityInfo;

                ShowHideCommunity(false);
                return;
            }

            if (!clientService.TryGetCommunity(communityId, out Community community))
            {
                return;
            }

            Photo.Source = ProfilePictureSource.Community(clientService, community);
            CommunityButton.Content = community.Name;
            RemoveButton.Content = bot
                ? Strings.CommunityRemoveBotFromCommunity
                : channel
                ? Strings.CommunityRemoveChannelFromCommunity
                : Strings.CommunityRemoveGroupFromCommunity;
            Footer = string.Empty;

            ShowHideCommunity(true);

            if (!clientService.TryGetCommunityFull(communityId, out CommunityFullInfo fullInfo) && community.HaveAccess)
            {
                CommunityButton.Badge = string.Empty;

                var response = await clientService.SendAsync(new GetCommunityFullInfo(communityId));
                fullInfo = response as CommunityFullInfo;
            }

            if (_communityId == communityId)
            {
                CommunityButton.Badge = fullInfo != null
                    ? Locale.Declension(Strings.R.Chats, fullInfo.Chats.Count)
                    : string.Empty;
            }
        }

        private void ShowHideCommunity(bool show)
        {
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;

            CommunityButton.Visibility = visibility;
            Cards.Visibility = visibility;
            Photo.Visibility = visibility;
            RemoveButton.Visibility = visibility;
            AddButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            AddClick?.Invoke(this, e);
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            OpenClick?.Invoke(this, e);
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            RemoveClick?.Invoke(this, e);
        }
    }
}
