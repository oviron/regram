//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Threading.Tasks;
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Communities;
using Telegram.Views.Popups;

namespace Telegram.Common
{
    public enum CommunityAddResult
    {
        None,
        Requested,
        Added
    }

    public static class CommunityHelper
    {
        private const int NameMaxLength = 128;

        /// <summary>
        /// Shows the settings of the community to its administrators, and its chats to the others.
        /// </summary>
        public static void Open(INavigationService navigationService, Community community)
        {
            if (community.IsAdministrator())
            {
                navigationService.Navigate(typeof(CommunityEditPage), community.Id);
            }
            else
            {
                navigationService.ShowPopup(new CommunityPopup(), community.Id);
            }
        }

        /// <summary>
        /// Full info that isn't there yet is requested, and comes as an update.
        /// </summary>
        public static bool TryGetFullInfo(IClientService clientService, Community community, out CommunityFullInfo fullInfo)
        {
            if (clientService.TryGetCommunityFull(community.Id, out fullInfo))
            {
                return true;
            }

            if (community.HaveAccess)
            {
                clientService.Send(new GetCommunityFullInfo(community.Id));
            }

            return false;
        }

        /// <summary>
        /// Whether the chat is hidden from the members of its community, which only the
        /// administrators of the community are told.
        /// </summary>
        public static bool IsHidden(IClientService clientService, Community community, Chat chat)
        {
            if (community.IsAdministrator() && TryGetFullInfo(clientService, community, out CommunityFullInfo fullInfo))
            {
                foreach (var communityChat in fullInfo.Chats)
                {
                    if (communityChat.ChatId == chat.Id)
                    {
                        return communityChat.IsHidden;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Creates a community for the chat, after asking for its name and whether the chat is
        /// visible in it.
        /// </summary>
        public static async Task<CommunityAddResult> CreateAsync(IClientService clientService, INavigationService navigationService, Chat chat)
        {
            var input = new InputPopup
            {
                Title = Strings.CommunityNewCommunityTitle,
                PlaceholderText = Strings.CommunityNewCommunityNameHint,
                PrimaryButtonText = Strings.Create,
                SecondaryButtonText = Strings.Cancel,
                MaxLength = NameMaxLength
            };

            var confirm = await navigationService.ShowPopupAsync(input);
            if (confirm != ModalPopupResult.Primary)
            {
                return CommunityAddResult.None;
            }

            var options = new CommunityAddOptionsPopup(clientService, chat, Strings.CommunityCreateCommunity);

            confirm = await navigationService.ShowPopupAsync(options);
            if (confirm != ModalPopupResult.Primary)
            {
                return CommunityAddResult.None;
            }

            var response = await clientService.SendAsync(new CreateCommunity(input.Text.Trim(), chat.Id, options.IsHidden));
            if (response is Error error)
            {
                ShowError(clientService, navigationService, chat, error);
                return CommunityAddResult.None;
            }

            navigationService.ShowToast(Strings.CommunityCommunityCreated, ToastPopupIcon.Success);
            return CommunityAddResult.Added;
        }

        /// <summary>
        /// Adds the chat to the community, or asks its administrators to, after asking whether the
        /// chat is visible in it.
        /// </summary>
        public static async Task<CommunityAddResult> AddAsync(IClientService clientService, INavigationService navigationService, Community community, Chat chat)
        {
            var canAddChat = community.CanAddChat();

            var options = new CommunityAddOptionsPopup(clientService, chat, canAddChat
                ? Strings.CommunityAddToCommunityButton
                : Strings.CommunityAddToCommunityRequestButton);

            var confirm = await navigationService.ShowPopupAsync(options);
            if (confirm != ModalPopupResult.Primary)
            {
                return CommunityAddResult.None;
            }

            if (!canAddChat && !options.IsHidden && !IsBot(chat.Type))
            {
                var message = IsChannel(chat.Type)
                    ? Strings.CommunityAddToCommunityChannelMessage
                    : Strings.CommunityAddToCommunityGroupMessage;

                confirm = await navigationService.ShowPopupAsync(message, Strings.CommunityAddToCommunityTitle, Strings.Add, Strings.Cancel);
                if (confirm != ModalPopupResult.Primary)
                {
                    return CommunityAddResult.None;
                }
            }

            var response = await clientService.SendAsync(new AddCommunityChat(community.Id, chat.Id, options.IsHidden));
            if (response is Error error)
            {
                // How the server answers a request that went through.
                if (error.MessageEquals(ErrorType.COMMUNITY_REQUEST_CREATED))
                {
                    navigationService.ShowToast(Strings.CommunityCommunityPending, ToastPopupIcon.JoinRequested);
                    return CommunityAddResult.Requested;
                }

                ShowError(clientService, navigationService, chat, error);
                return CommunityAddResult.None;
            }

            var joined = IsBot(chat.Type)
                ? Strings.CommunityCommunityJoinedBot
                : IsChannel(chat.Type)
                ? Strings.CommunityCommunityJoinedChannel
                : Strings.CommunityCommunityJoinedGroup;

            navigationService.ShowToast(joined, ToastPopupIcon.Success);
            return CommunityAddResult.Added;
        }

        public static async Task RemoveAsync(IClientService clientService, INavigationService navigationService, long communityId, Chat chat)
        {
            var message = IsBot(chat.Type)
                ? Strings.CommunityMenuRemoveBotFromCommunityConfirm
                : IsChannel(chat.Type)
                ? Strings.CommunityMenuRemoveChannelFromCommunityConfirm
                : Strings.CommunityMenuRemoveGroupFromCommunityConfirm;

            var confirm = await navigationService.ShowPopupAsync(message, Strings.CommunityMenuRemoveFromCommunity, Strings.Remove, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await clientService.SendAsync(new RemoveCommunityChat(communityId, chat.Id));
            if (response is Error error)
            {
                navigationService.ShowToast(error);
            }
        }

        /// <summary>
        /// Bans the member from the community, after asking when they are in any of its chats.
        /// </summary>
        public static async Task BanAsync(IClientService clientService, INavigationService navigationService, long communityId, MessageSender memberId)
        {
            var response = await clientService.SendAsync(new GetCommunityMemberChats(communityId, memberId));
            if (response is CommunityMemberChats chats)
            {
                CommunityBanPopup popup = null;
                if (chats.OwnedChatIds.Count > 0)
                {
                    popup = new CommunityBanPopup(clientService, memberId, chats.OwnedChatIds, CommunityBanMode.ConfirmOwned);
                }
                else if (chats.JoinedChatIds.Count > 0)
                {
                    popup = new CommunityBanPopup(clientService, memberId, chats.JoinedChatIds, CommunityBanMode.ConfirmJoined);
                }

                if (popup != null)
                {
                    var confirm = await navigationService.ShowPopupAsync(popup);
                    if (confirm != ModalPopupResult.Primary)
                    {
                        return;
                    }
                }

                response = await clientService.SendAsync(new ToggleCommunityMemberIsBanned(communityId, memberId, true));
            }

            if (response is Error error)
            {
                navigationService.ShowToast(error);
            }
        }

        /// <param name="chat">The chat that couldn't be added, or null when there were several.</param>
        public static void ShowError(IClientService clientService, INavigationService navigationService, Chat chat, Error error)
        {
            if (error.MessageEquals(ErrorType.COMMUNITY_PEERS_TOO_MUCH))
            {
                var text = IsBot(chat?.Type)
                    ? Locale.Declension(Strings.R.CommunityTooMuchBots, clientService.Options.CommunityBotCountMax)
                    : Locale.Declension(Strings.R.CommunityTooMuchChats, clientService.Options.CommunityChatCountMax);

                navigationService.ShowToast(text, ToastPopupIcon.Error);
            }
            else
            {
                navigationService.ShowToast(error);
            }
        }

        /// <summary>
        /// The only private chats a community takes are the ones with bots.
        /// </summary>
        public static bool IsBot(ChatType type)
        {
            return type is ChatTypePrivate;
        }

        public static bool IsChannel(ChatType type)
        {
            return type is ChatTypeSupergroup { IsChannel: true };
        }

        public static string GetSubtitle(IClientService clientService, Chat chat)
        {
            if (clientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                return Locale.Declension(supergroup.IsChannel ? Strings.R.Subscribers : Strings.R.Members, supergroup.MemberCount);
            }
            else if (clientService.TryGetBasicGroup(chat, out BasicGroup basicGroup))
            {
                return Locale.Declension(Strings.R.Members, basicGroup.MemberCount);
            }
            else if (clientService.TryGetUser(chat, out User user) && user.Type is UserTypeBot typeBot)
            {
                return LastSeenConverter.GetLabel(user, typeBot);
            }

            return string.Empty;
        }
    }
}
