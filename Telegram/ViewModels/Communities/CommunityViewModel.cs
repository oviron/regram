//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;

namespace Telegram.ViewModels.Communities
{
    public partial class CommunityViewModel : CommunityViewModelBase, IIncrementalCollectionOwner
    {
        private const int MessagesLimit = 50;

        private readonly DebouncedProperty<string> _query;
        private string _nextOffset;
        private int _searchVersion;

        public CommunityViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _query = new DebouncedProperty<string>(Constants.TypingTimeout, UpdateQuery);

            Sections = new ObservableCollection<KeyedList<string, object>>();
            SearchResults = new IncrementalCollection<Message>(this);
            SearchResults.HasMoreItems = false;
        }

        public ObservableCollection<KeyedList<string, object>> Sections { get; }

        public IncrementalCollection<Message> SearchResults { get; }

        private bool _isSearching;
        public bool IsSearching
        {
            get => _isSearching;
            private set => Set(ref _isSearching, value);
        }

        public string Query
        {
            get => _query;
            set
            {
                IsSearching = !string.IsNullOrEmpty(value);
                _query.Set(value);
            }
        }

        private void UpdateQuery(string query)
        {
            _searchVersion++;
            _nextOffset = null;

            if (string.IsNullOrEmpty(query))
            {
                SearchResults.HasMoreItems = false;
                SearchResults.Clear();
            }
            else
            {
                SearchResults.Restart();
            }
        }

        public async Task<IncrementalLoadResult> LoadMoreItemsAsync(uint count)
        {
            var query = _query.Value;
            if (string.IsNullOrEmpty(query))
            {
                return new IncrementalLoadResult(0, false);
            }

            var version = _searchVersion;

            var response = await ClientService.SendAsync(new SearchMessages(null, query, _nextOffset ?? string.Empty, MessagesLimit, null, new SearchMessagesChatTypeFilterCommunity(CommunityId), 0, 0));

            // The collection drops a stale result too, but only after these rows were added here.
            if (response is FoundMessages messages && version == _searchVersion)
            {
                _nextOffset = string.IsNullOrEmpty(messages.NextOffset) ? null : messages.NextOffset;
                SearchResults.AddRange(messages.Messages);

                return new IncrementalLoadResult((uint)messages.Messages.Count, _nextOffset != null);
            }

            return new IncrementalLoadResult(0, false);
        }

        public void OpenMessage(Message message)
        {
            NavigationService.HidePopup(typeof(CommunityPopup));
            NavigationService.NavigateToChat(message.ChatId, message: message.Id);
        }

        private bool _areChatsCollapsed;
        public bool AreChatsCollapsed
        {
            get => _areChatsCollapsed;
            set
            {
                if (Set(ref _areChatsCollapsed, value) && Community != null && Community.AreChatsCollapsed != value)
                {
                    ClientService.Send(new ToggleCommunityAreChatsCollapsed(CommunityId, value));
                }
            }
        }

        protected override void OnCommunityChanged(Community community)
        {
            _areChatsCollapsed = community.AreChatsCollapsed;
            RaisePropertyChanged(nameof(AreChatsCollapsed));
        }

        protected override void OnFullInfoChanged(CommunityFullInfo fullInfo)
        {
            var joined = new List<CommunityChat>();
            var canView = new List<CommunityChat>();
            var canSendJoinRequest = new List<CommunityChat>();
            var hidden = new List<CommunityChat>();

            foreach (var communityChat in fullInfo.Chats)
            {
                var list = communityChat.GetCommunityChatType(ClientService) switch
                {
                    CommunityChatType.Joined => joined,
                    CommunityChatType.CanView => canView,
                    CommunityChatType.CanSendJoinRequest => canSendJoinRequest,
                    _ => hidden
                };

                list.Add(communityChat);
            }

            // The sections rarely change while the popup is open, so they are rebuilt whole.
            Sections.Clear();
            AddSection(Strings.CommunitySectionChatsYouAreIn, joined);
            AddSection(Strings.CommunitySectionChatsYouCanView, canView);
            AddSection(Strings.CommunitySectionChatsYouCanRequestToJoin, canSendJoinRequest);
            AddSection(Strings.CommunitySectionHiddenChats, hidden);
        }

        private void AddSection(string title, List<CommunityChat> chats)
        {
            if (chats.Count == 0)
            {
                return;
            }

            // Chats in the chat list come first, in the chat list's order; the rest keep the
            // community's own order, which OrderByDescending preserves because it is stable.
            var main = new ChatListMain();
            var section = new KeyedList<string, object>(title);

            foreach (var chat in chats.OrderByDescending(x => ClientService.GetChat(x.ChatId).GetOrder(main)))
            {
                section.Add(chat);
            }

            Sections.Add(section);
        }
    }
}
