//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Linq;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Communities;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Communities
{
    /// <summary>
    /// What the overview of a community and its settings have in common: keeping up with the
    /// community, and what can be done with its chats.
    /// </summary>
    public abstract partial class CommunityViewModelBase : ViewModelBase, IHandle
    {
        public CommunityViewModelBase(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public long CommunityId { get; private set; }

        private Community _community;
        public Community Community
        {
            get => _community;
            private set => Set(ref _community, value);
        }

        private CommunityFullInfo _fullInfo;
        public CommunityFullInfo FullInfo
        {
            get => _fullInfo;
            private set => Set(ref _fullInfo, value);
        }

        protected virtual void OnCommunityChanged(Community community)
        {

        }

        protected virtual void OnFullInfoChanged(CommunityFullInfo fullInfo)
        {

        }

        protected override async Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is not long communityId || !ClientService.TryGetCommunity(communityId, out Community community))
            {
                return;
            }

            CommunityId = communityId;

            UpdateCommunity(community);

            if (ClientService.TryGetCommunityFull(communityId, out CommunityFullInfo cached))
            {
                UpdateFullInfo(cached);
            }

            if (community.HaveAccess)
            {
                var response = await ClientService.SendAsync(new GetCommunityFullInfo(communityId));
                if (response is CommunityFullInfo fullInfo)
                {
                    UpdateFullInfo(fullInfo);
                }
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateCommunity>(this, Handle)
                .Subscribe<UpdateCommunityFullInfo>(Handle);
        }

        public void Handle(UpdateCommunity update)
        {
            if (update.Community.Id == CommunityId)
            {
                BeginOnUIThread(() => UpdateCommunity(update.Community));
            }
        }

        public void Handle(UpdateCommunityFullInfo update)
        {
            if (update.CommunityId == CommunityId)
            {
                BeginOnUIThread(() => UpdateFullInfo(update.CommunityFullInfo));
            }
        }

        private void UpdateCommunity(Community community)
        {
            Community = community;
            OnCommunityChanged(community);
        }

        private void UpdateFullInfo(CommunityFullInfo fullInfo)
        {
            FullInfo = fullInfo;
            OnFullInfoChanged(fullInfo);
        }

        public void OpenSettings()
        {
            NavigationService.HidePopup(typeof(CommunityPopup));
            NavigationService.Navigate(typeof(CommunityEditPage), CommunityId);
        }

        public void OpenNotifications()
        {
            ShowPopup(new ChatNotificationsPopup(), Community);
        }

        public void OpenRequests()
        {
            ShowPopup(new CommunityRequestsPopup(), CommunityId);
        }

        public bool IsChannel(CommunityChat communityChat)
        {
            return ClientService.TryGetChat(communityChat.ChatId, out Chat chat)
                && CommunityHelper.IsChannel(chat.Type);
        }

        public async void Open(CommunityChat communityChat)
        {
            if (!ClientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                return;
            }

            var type = communityChat.GetCommunityChatType(ClientService);
            if (type == CommunityChatType.Hidden)
            {
                ShowToast(IsChannel(communityChat)
                    ? Strings.CommunityHiddenChannelUnavailable
                    : Strings.CommunityHiddenGroupUnavailable);
            }
            else if (type == CommunityChatType.CanSendJoinRequest)
            {
                var channel = IsChannel(communityChat);

                var confirm = await ShowPopupAsync(channel
                    ? Strings.RequestToJoinChannelDescription
                    : Strings.RequestToJoinGroupDescription, chat.Title, channel
                    ? Strings.RequestToJoinChannel
                    : Strings.RequestToJoinGroup, Strings.Cancel);

                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                var response = await ClientService.SendAsync(new JoinChat(chat.Id));
                if (response is ChatJoinResultSuccess && FullInfo != null)
                {
                    OnFullInfoChanged(FullInfo);
                }

                MessageHelper.HandleChatJoinResult(ClientService, NavigationService, chat.Id, channel, response);
            }
            else
            {
                NavigationService.HidePopup(typeof(CommunityPopup));
                NavigationService.NavigateToChat(chat);
            }
        }

        public async void AddChat()
        {
            var response = await ClientService.SendAsync(new GetSuitableCommunityChats());
            if (response is Error error)
            {
                ShowToast(error);
            }
            else if (response is Td.Api.Chats chats)
            {
                var suitable = ClientService.GetChats(chats.ChatIds).ToList();
                if (suitable.Count > 0)
                {
                    ShowPopup(new CommunityAddChatPopup(ClientService, NavigationService, Community, suitable));
                }
                else
                {
                    ShowToast(Strings.CommunityNoChatsToAdd, ToastPopupIcon.Info);
                }
            }
        }

        public bool CanRemove(CommunityChat communityChat)
        {
            if (Community == null || !ClientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                return false;
            }
            else if (Community.CanEditChatList())
            {
                return true;
            }
            else if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                return supergroup.Status is ChatMemberStatusCreator;
            }
            else if (ClientService.TryGetUser(chat, out User user))
            {
                return user.Type is UserTypeBot { CanBeEdited: true };
            }

            return false;
        }

        public async void Remove(CommunityChat communityChat)
        {
            if (ClientService.TryGetChat(communityChat.ChatId, out Chat chat))
            {
                await CommunityHelper.RemoveAsync(ClientService, NavigationService, CommunityId, chat);
            }
        }
    }
}
