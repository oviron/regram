//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Communities
{
    public partial class CommunityBannedViewModel : CommunityViewModelBase
    {
        private int _bannedCount = -1;

        public CommunityBannedViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            Members = new SearchCollection<CommunityBannedMember, CommunityBannedMemberCollection>(SetItems, new CommunityBannedMemberDiffHandler());
        }

        public SearchCollection<CommunityBannedMember, CommunityBannedMemberCollection> Members { get; }

        private CommunityBannedMemberCollection SetItems(object sender, string query)
        {
            return new CommunityBannedMemberCollection(ClientService, CommunityId, query);
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            var task = base.OnNavigatedToAsync(parameter, mode, state);

            if (CommunityId != 0)
            {
                Members.UpdateQuery(string.Empty);
            }

            return task;
        }

        // There is no update for the members themselves, only for how many they are.
        protected override void OnFullInfoChanged(CommunityFullInfo fullInfo)
        {
            if (_bannedCount >= 0 && _bannedCount != fullInfo.BannedCount)
            {
                Members.Reload();
            }

            _bannedCount = fullInfo.BannedCount;
        }

        public async void Add()
        {
            var user = await ChooseChatsPopup.PickUserAsync(ClientService, NavigationService, Strings.ChannelBlockUser, true);
            if (user == null)
            {
                return;
            }

            await CommunityHelper.BanAsync(ClientService, NavigationService, CommunityId, new MessageSenderUser(user.Id));
        }

        public void Open(CommunityBannedMember member)
        {
            NavigationService.NavigateToSender(member.MemberId);
        }

        public async void Unban(CommunityBannedMember member)
        {
            var source = Members.Source;
            if (source == null)
            {
                return;
            }

            var index = source.IndexOf(member);
            if (index == -1)
            {
                return;
            }

            source.RemoveAt(index);

            var response = await ClientService.SendAsync(new ToggleCommunityMemberIsBanned(CommunityId, member.MemberId, false));
            if (response is Error error)
            {
                if (index <= source.Count)
                {
                    source.Insert(index, member);
                }

                ShowToast(error);
            }
        }
    }

    public partial class CommunityBannedMemberCollection : IncrementalCollection<CommunityBannedMember>
    {
        private const int Limit = 200;

        private readonly IClientService _clientService;
        private readonly long _communityId;
        private readonly string _query;

        public CommunityBannedMemberCollection(IClientService clientService, long communityId, string query)
        {
            _clientService = clientService;
            _communityId = communityId;
            _query = query;
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            // Read before the await: it is the offset this page continues from.
            var offset = Count;

            var response = await _clientService.SendAsync(new GetCommunityBannedMembers(_communityId, _query, offset, Limit));
            if (response is not CommunityBannedMembers members)
            {
                return default;
            }

            // One at a time, not AddRange: a ListView wants a notification per item.
            foreach (var member in members.Members)
            {
                Add(member);
            }

            return new IncrementalLoadResult((uint)members.Members.Count, members.Members.Count > 0 && Count < members.TotalCount);
        }
    }

    public partial class CommunityBannedMemberDiffHandler : IDiffHandler<CommunityBannedMember>
    {
        public bool CompareItems(CommunityBannedMember oldItem, CommunityBannedMember newItem)
        {
            return oldItem != null && newItem != null && oldItem.MemberId.AreTheSame(newItem.MemberId);
        }

        public void UpdateItem(CommunityBannedMember oldItem, CommunityBannedMember newItem) { }
    }
}
