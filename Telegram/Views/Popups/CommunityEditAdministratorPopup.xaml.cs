//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Controls;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;

namespace Telegram.Views.Popups
{
    public sealed partial class CommunityEditAdministratorPopup : ModalPopup
    {
        private readonly IClientService _clientService;
        private readonly INavigationService _navigationService;
        private readonly Community _community;
        private readonly User _user;

        private readonly bool _isNew;

        private bool _busy;

        /// <param name="status">What the user already is in the community, or null when not an administrator.</param>
        public CommunityEditAdministratorPopup(IClientService clientService, INavigationService navigationService, Community community, User user, CommunityMemberStatus status)
        {
            _clientService = clientService;
            _navigationService = navigationService;
            _community = community;
            _user = user;
            _isNew = status == null;

            InitializeComponent();

            Title = Strings.EditAdmin;
            SecondaryButtonText = Strings.Cancel;

            Cell.UpdateUser(clientService, user, 64);
            Cell.Height = double.NaN;

            if (status is CommunityMemberStatusAdministrator administrator)
            {
                CanChangeInfo.IsChecked = administrator.Rights.CanChangeInfo;
                CanEditChatList.IsChecked = administrator.Rights.CanEditChatList;
                CanPromoteMembers.IsChecked = administrator.Rights.CanPromoteMembers;
                CanBanMembers.IsChecked = administrator.Rights.CanBanMembers;
            }
            else
            {
                var creator = status is CommunityMemberStatusCreator;

                CanChangeInfo.IsChecked = creator || community.CanChangeInfo();
                CanEditChatList.IsChecked = creator || community.CanEditChatList();
                CanPromoteMembers.IsChecked = creator;
                CanBanMembers.IsChecked = creator || community.CanBanMembers();
            }

            var canBeEdited = _isNew || status is CommunityMemberStatusAdministrator { CanBeEdited: true };

            CanChangeInfo.IsEnabled = canBeEdited && community.CanChangeInfo();
            CanEditChatList.IsEnabled = canBeEdited && community.CanEditChatList();
            CanPromoteMembers.IsEnabled = canBeEdited && community.CanPromoteMembers();
            CanBanMembers.IsEnabled = canBeEdited && community.CanBanMembers();

            if (canBeEdited)
            {
                PrimaryButtonText = Strings.Done;
                Dismiss.Visibility = _isNew ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                Footer.Visibility = Visibility.Visible;
            }
        }

        public bool HasChanged { get; private set; }

        private void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            args.Cancel = true;
            Save();
        }

        private void Dismiss_Click(object sender, RoutedEventArgs e)
        {
            SetRights(null);
        }

        private async void Save()
        {
            if (_busy)
            {
                return;
            }

            // Being an administrator is a right of its own, and without it turning the others off
            // would demote the user.
            var rights = new CommunityAdministratorRights(true,
                CanChangeInfo.IsChecked == true,
                CanEditChatList.IsChecked == true,
                CanPromoteMembers.IsChecked == true,
                CanBanMembers.IsChecked == true);

            if (_isNew && rights.CanChangeInfo && rights.CanEditChatList)
            {
                _busy = true;

                var message = string.Format(Strings.CommunityMakeAdminMessage, _user.FirstName);
                var confirm = await _navigationService.ShowPopupAsync(message, Strings.CommunityMakeAdminTitle, Strings.CommunityMakeAdminPromote, Strings.Cancel);

                _busy = false;

                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }
            }

            SetRights(rights);
        }

        private async void SetRights(CommunityAdministratorRights rights)
        {
            if (_busy)
            {
                return;
            }

            _busy = true;

            var response = await _clientService.SendAsync(new SetCommunityMemberAdministratorRights(_community.Id, _user.Id, rights));

            _busy = false;

            if (response is Error error)
            {
                if (error.MessageEquals(ErrorType.USER_PRIVACY_RESTRICTED))
                {
                    _navigationService.ShowToast(Strings.InviteToCommunityError, ToastPopupIcon.Error);
                }
                else
                {
                    _navigationService.ShowToast(error);
                }

                return;
            }

            HasChanged = true;
            Hide();
        }
    }
}
