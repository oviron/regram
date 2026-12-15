//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.Views.Communities;
using Telegram.Views.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Communities
{
    public partial class CommunityRequestsViewModel : ViewModelBase, IIncrementalCollectionOwner
    {
        private const int RequestsLimit = 100;

        private static readonly TimeSpan UndoDuration = TimeSpan.FromSeconds(5);

        private long _communityId;
        private string _nextOffset = string.Empty;

        // The request that was answered last: the answer is held for as long as the toast offers
        // to take it back.
        private CommunityAddChatRequest _pending;
        private int _pendingIndex;
        private bool _pendingApprove;

        private UndoToastPopup _toast;
        private bool _busy;

        public CommunityRequestsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            Items = new IncrementalCollection<CommunityAddChatRequest>(this);
            Items.HasMoreItems = false;
        }

        public IncrementalCollection<CommunityAddChatRequest> Items { get; }

        private Community _community;
        public Community Community
        {
            get => _community;
            private set => Set(ref _community, value);
        }

        private int _totalCount;
        public int TotalCount
        {
            get => _totalCount;
            private set => Set(ref _totalCount, value);
        }

        private bool _isEmpty;
        public bool IsEmpty
        {
            get => _isEmpty;
            private set => Set(ref _isEmpty, value);
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is long communityId && ClientService.TryGetCommunity(communityId, out Community community))
            {
                _communityId = communityId;

                Community = community;

                if (ClientService.TryGetCommunityFull(communityId, out CommunityFullInfo fullInfo))
                {
                    TotalCount = fullInfo.AddChatRequestCount;
                }

                Items.Restart();
            }

            return Task.CompletedTask;
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            Commit();
            HideToast();
        }

        public async Task<IncrementalLoadResult> LoadMoreItemsAsync(uint count)
        {
            if (_communityId == 0)
            {
                return new IncrementalLoadResult(0, false);
            }

            var response = await ClientService.SendAsync(new GetCommunityAddChatRequests(_communityId, _nextOffset, RequestsLimit));
            if (response is CommunityAddChatRequests requests)
            {
                _nextOffset = requests.NextOffset;

                foreach (var request in requests.Requests)
                {
                    Items.Add(request);
                }

                TotalCount = _pending != null
                    ? Math.Max(0, requests.TotalCount - 1)
                    : requests.TotalCount;
                IsEmpty = TotalCount == 0;

                return new IncrementalLoadResult((uint)requests.Requests.Count, _nextOffset.Length > 0);
            }

            return new IncrementalLoadResult(0, false);
        }

        public async void Process(CommunityAddChatRequest request, bool approve)
        {
            var index = Items.IndexOf(request);
            if (index < 0 || _busy || !ClientService.TryGetChat(request.ChatId, out Chat chat))
            {
                return;
            }

            Commit();

            _pending = request;
            _pendingIndex = index;
            _pendingApprove = approve;

            Items.RemoveAt(index);
            UpdateCount(-1);

            var text = ClientEx.ParseMarkdown(string.Format(approve
                ? Strings.CommunityRequestApprovedToast
                : Strings.CommunityRequestDeclinedToast, chat.Title));

            if (_toast != null && _toast.IsOpen)
            {
                _toast.Extend(text);
                return;
            }

            HideToast();

            _toast = UndoToastPopup.Show(XamlRoot, text, null, Strings.Undo, UndoDuration);

            if (_toast == null)
            {
                await CommitAsync();
                return;
            }

            _toast.Committed += OnCommitted;
            _toast.Undone += OnUndone;
        }

        public async void ProcessAll(bool approve)
        {
            if (_busy)
            {
                return;
            }

            var confirm = await ShowPopupAsync(Locale.Declension(approve
                ? Strings.R.CommunityAddAllChatsMessage
                : Strings.R.CommunityDeclineAllMessage, TotalCount), approve
                ? Strings.CommunityAddAllChatsTitle
                : Strings.CommunityDeclineAllTitle, approve
                ? Strings.Add
                : Strings.Decline, Strings.Cancel, destructive: !approve);

            if (confirm != ModalPopupResult.Primary)
            {
                return;
            }

            _busy = true;

            // Or the request that was just answered would get this answer instead of its own.
            HideToast();
            await CommitAsync();

            var response = await ClientService.SendAsync(new ProcessCommunityAddChatRequests(_communityId, approve));

            _busy = false;

            if (response is Error error)
            {
                CommunityHelper.ShowError(ClientService, NavigationService, null, error);
            }
            else
            {
                NavigationService.HidePopup(typeof(CommunityRequestsPopup));
            }
        }

        public async void Open(CommunityAddChatRequest request)
        {
            if (!ClientService.TryGetChat(request.ChatId, out Chat chat))
            {
                return;
            }

            if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup) && !supergroup.IsMember() && !supergroup.HasActiveUsername())
            {
                var confirm = await ShowPopupAsync(supergroup.IsChannel
                    ? Strings.CommunityInviteOnlyChannelInfo
                    : Strings.CommunityInviteOnlyGroupInfo, chat.Title, supergroup.IsChannel
                    ? Strings.CommunityInviteOnlyChannelMessageOwner
                    : Strings.CommunityInviteOnlyGroupMessageOwner, Strings.Cancel);

                if (confirm == ModalPopupResult.Primary)
                {
                    HidePopups();
                    NavigationService.NavigateToUser(request.SenderUserId, true);
                }
            }
            else
            {
                HidePopups();
                NavigationService.NavigateToChat(chat);
            }
        }

        public void OpenSender(CommunityAddChatRequest request)
        {
            HidePopups();
            NavigationService.NavigateToUser(request.SenderUserId, true);
        }

        public void OpenSettings()
        {
            HidePopups();
            NavigationService.Navigate(typeof(CommunityEditPage), _communityId);
        }

        private void HidePopups()
        {
            NavigationService.HidePopup(typeof(CommunityRequestsPopup));
            NavigationService.HidePopup(typeof(CommunityPopup));
        }

        private void OnCommitted(UndoToastPopup sender, object args)
        {
            HideToast();
            Commit();
        }

        private void OnUndone(UndoToastPopup sender, object args)
        {
            HideToast();

            var request = _pending;
            if (request != null)
            {
                _pending = null;
                Restore(request, _pendingIndex);
            }
        }

        private async void Commit()
        {
            await CommitAsync();
        }

        private async Task CommitAsync()
        {
            var request = _pending;
            var index = _pendingIndex;

            if (request == null)
            {
                return;
            }

            _pending = null;

            var response = await ClientService.SendAsync(new ProcessCommunityAddChatRequest(_communityId, request.ChatId, _pendingApprove));
            if (response is Error error)
            {
                ClientService.TryGetChat(request.ChatId, out Chat chat);
                CommunityHelper.ShowError(ClientService, NavigationService, chat, error);

                Restore(request, index);
            }
        }

        private void Restore(CommunityAddChatRequest request, int index)
        {
            Items.Insert(Math.Min(index, Items.Count), request);
            UpdateCount(1);
        }

        private void UpdateCount(int delta)
        {
            TotalCount = Math.Max(0, TotalCount + delta);
            IsEmpty = TotalCount == 0;
        }

        private void HideToast()
        {
            if (_toast != null)
            {
                _toast.Committed -= OnCommitted;
                _toast.Undone -= OnUndone;
                _toast.Close();
                _toast = null;
            }
        }
    }
}
