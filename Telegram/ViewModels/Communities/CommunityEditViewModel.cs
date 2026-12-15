//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Runtime.CompilerServices;
using Telegram.Collections;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.Views.Communities;
using Telegram.Views.Popups;

namespace Telegram.ViewModels.Communities
{
    public partial class CommunityEditViewModel : CommunityViewModelBase
    {
        private readonly IProfilePhotoService _profilePhotoService;

        private string _originalName = string.Empty;
        private bool _originalCanMembersAddChats;

        public CommunityEditViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IProfilePhotoService profilePhotoService)
            : base(clientService, settingsService, aggregator)
        {
            _profilePhotoService = profilePhotoService;

            Chats = new DiffObservableCollection<CommunityChat>(new CommunityChatDiffHandler());
        }

        public DiffObservableCollection<CommunityChat> Chats { get; }

        private string _name = string.Empty;
        public string Name
        {
            get => _name;
            set => Invalidate(ref _name, value);
        }

        private bool _canMembersAddChats;

        public bool CanMembersAddChats
        {
            get => _canMembersAddChats;
            set
            {
                if (value)
                {
                    SetCanMembersAddChats(true);
                }
            }
        }

        public bool CanOnlyAdminsAddChats
        {
            get => !_canMembersAddChats;
            set
            {
                if (value)
                {
                    SetCanMembersAddChats(false);
                }
            }
        }

        private void SetCanMembersAddChats(bool value)
        {
            if (Invalidate(ref _canMembersAddChats, value, nameof(CanMembersAddChats)))
            {
                RaisePropertyChanged(nameof(CanOnlyAdminsAddChats));
            }
        }

        private bool HasNameChanged
        {
            get
            {
                var name = _name.Trim();
                return name.Length > 0 && name != _originalName;
            }
        }

        private bool HasPermissionsChanged => _canMembersAddChats != _originalCanMembersAddChats;

        public bool HasChanged => HasNameChanged || HasPermissionsChanged;

        private bool Invalidate<T>(ref T storage, T value, [CallerMemberName] string propertyName = null)
        {
            if (Set(ref storage, value, propertyName))
            {
                RaisePropertyChanged(nameof(HasChanged));
                return true;
            }

            return false;
        }

        // Anything may update the community while the page is open, the photo being set from here
        // included, and none of it is to undo what wasn't saved yet.
        protected override void OnCommunityChanged(Community community)
        {
            var nameChanged = HasNameChanged;
            var permissionsChanged = HasPermissionsChanged;

            _originalName = community.Name;
            _originalCanMembersAddChats = community.Permissions.CanEditChatList;

            if (!nameChanged)
            {
                Name = _originalName;
            }

            if (!permissionsChanged)
            {
                SetCanMembersAddChats(_originalCanMembersAddChats);
            }

            RaisePropertyChanged(nameof(HasChanged));
        }

        protected override void OnFullInfoChanged(CommunityFullInfo fullInfo)
        {
            Chats.ReplaceDiff(fullInfo.Chats);
        }

        public async void Continue()
        {
            if (HasNameChanged)
            {
                var response = await ClientService.SendAsync(new SetCommunityName(CommunityId, _name.Trim()));
                if (response is Error error)
                {
                    ShowToast(error);
                    return;
                }
            }

            if (HasPermissionsChanged)
            {
                var response = await ClientService.SendAsync(new SetCommunityPermissions(CommunityId, new CommunityPermissions(_canMembersAddChats)));
                if (response is Error error)
                {
                    ShowToast(error);
                    return;
                }
            }

            NavigationService.GoBack();
        }

        public async void SetPhoto()
        {
            var photo = await _profilePhotoService.PreviewSetPhotoAsync(NavigationService);
            if (photo != null)
            {
                UpdatePhoto(photo);
            }
        }

        public async void CreatePhoto()
        {
            var photo = await _profilePhotoService.PreviewCreatePhotoAsync(NavigationService);
            if (photo != null)
            {
                UpdatePhoto(photo);
            }
        }

        public async void DeletePhoto()
        {
            var confirm = await ShowPopupAsync(Strings.AreYouSureDeletePhoto, Strings.AreYouSureDeletePhotoTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                UpdatePhoto(null);
            }
        }

        private async void UpdatePhoto(InputChatPhoto photo)
        {
            var response = await ClientService.SendAsync(new SetCommunityPhoto(CommunityId, photo));
            if (response is Error error)
            {
                ShowToast(error);
            }
        }

        public void OpenAdministrators()
        {
            NavigationService.Navigate(typeof(CommunityAdministratorsPage), CommunityId);
        }

        public void OpenBanned()
        {
            NavigationService.Navigate(typeof(CommunityBannedPage), CommunityId);
        }

        public async void Delete()
        {
            var confirm = await ShowPopupAsync(string.Format(Strings.CommunityDeleteAlert, Community.Name), Strings.CommunityDelete, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            var response = await ClientService.SendAsync(new DeleteCommunity(CommunityId));
            if (response is Error error)
            {
                ShowToast(error);
            }
            else
            {
                NavigationService.GoBack();
            }
        }
    }

    public partial class CommunityChatDiffHandler : IDiffHandler<CommunityChat>
    {
        public bool CompareItems(CommunityChat oldItem, CommunityChat newItem)
        {
            return oldItem?.ChatId == newItem?.ChatId;
        }

        public void UpdateItem(CommunityChat oldItem, CommunityChat newItem)
        {
            oldItem.CanViewHistory = newItem.CanViewHistory;
            oldItem.IsHidden = newItem.IsHidden;
        }
    }
}
