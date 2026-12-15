//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Communities
{
    public partial class CommunityAdministratorsViewModel : CommunityViewModelBase
    {
        private int _administratorCount = -1;

        public CommunityAdministratorsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            Administrators = new DiffObservableCollection<CommunityAdministrator>(new CommunityAdministratorDiffHandler());
        }

        public DiffObservableCollection<CommunityAdministrator> Administrators { get; }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            var task = base.OnNavigatedToAsync(parameter, mode, state);

            LoadAdministrators();
            return task;
        }

        // There is no update for the administrators themselves, only for how many they are.
        protected override void OnFullInfoChanged(CommunityFullInfo fullInfo)
        {
            if (_administratorCount >= 0 && _administratorCount != fullInfo.AdministratorCount)
            {
                LoadAdministrators();
            }
        }

        private async void LoadAdministrators()
        {
            if (CommunityId == 0)
            {
                return;
            }

            var response = await ClientService.SendAsync(new GetCommunityAdministrators(CommunityId));
            if (response is CommunityAdministrators administrators)
            {
                _administratorCount = administrators.Administrators.Count;

                Administrators.ReplaceDiff(administrators.Administrators
                    .OrderBy(x => x.Status is CommunityMemberStatusCreator ? 0 : 1)
                    .ToList());
            }
        }

        public async void Add()
        {
            var user = await ChooseChatsPopup.PickUserAsync(ClientService, NavigationService, Strings.ChannelAddAdmin, true);
            if (user == null)
            {
                return;
            }

            var administrator = Administrators.FirstOrDefault(x => x.UserId == user.Id);
            Edit(user, administrator?.Status);
        }

        public void Edit(CommunityAdministrator administrator)
        {
            if (ClientService.TryGetUser(administrator.UserId, out User user))
            {
                Edit(user, administrator.Status);
            }
        }

        private async void Edit(User user, CommunityMemberStatus status)
        {
            var popup = new CommunityEditAdministratorPopup(ClientService, NavigationService, Community, user, status);

            await ShowPopupAsync(popup);

            if (popup.HasChanged)
            {
                LoadAdministrators();
            }
        }

        public async void Dismiss(CommunityAdministrator administrator)
        {
            var index = Administrators.IndexOf(administrator);
            if (index == -1)
            {
                return;
            }

            Administrators.RemoveAt(index);

            var response = await ClientService.SendAsync(new SetCommunityMemberAdministratorRights(CommunityId, administrator.UserId, null));
            if (response is Error error)
            {
                ShowToast(error);
            }

            LoadAdministrators();
        }
    }

    public partial class CommunityAdministratorDiffHandler : IDiffHandler<CommunityAdministrator>
    {
        public bool CompareItems(CommunityAdministrator oldItem, CommunityAdministrator newItem)
        {
            return oldItem?.UserId == newItem?.UserId;
        }

        public void UpdateItem(CommunityAdministrator oldItem, CommunityAdministrator newItem)
        {
            oldItem.Status = newItem.Status;
        }
    }
}
