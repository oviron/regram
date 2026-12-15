//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.ObjectModel;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Updates;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views.Popups
{
    /// <summary>
    /// Puts a chat the user owns in a community, a new one or one they are already in.
    /// </summary>
    public sealed partial class CommunityAddPopup : ModalPopup
    {
        private readonly IClientService _clientService;
        private readonly INavigationService _navigationService;
        private readonly Chat _chat;

        private bool _busy;

        public CommunityAddPopup(IClientService clientService, INavigationService navigationService, Chat chat)
        {
            _clientService = clientService;
            _navigationService = navigationService;
            _chat = chat;

            InitializeComponent();

            PrimaryButtonText = Strings.CommunityCreateCommunity;

            Photo.Source = ProfilePictureSource.Chat(clientService, chat);
            DescriptionLabel.Text = CommunityHelper.IsBot(chat.Type)
                ? Strings.CommunityDescriptionBot
                : CommunityHelper.IsChannel(chat.Type)
                ? Strings.CommunityDescriptionChannel
                : Strings.CommunityDescriptionGroup;

            LoadCommunities();
        }

        public ObservableCollection<Community> Items { get; } = new();

        private async void LoadCommunities()
        {
            var response = await _clientService.SendAsync(new GetJoinedCommunities());
            if (response is not Td.Api.Communities communities)
            {
                return;
            }

            foreach (var id in communities.CommunityIds)
            {
                if (_clientService.TryGetCommunity(id, out Community community) && community.HaveAccess)
                {
                    Items.Add(community);
                }
            }

            if (Items.Count > 0)
            {
                ExistingLabel.Visibility = Visibility.Visible;
            }

            for (int i = 0; i < Items.Count; i++)
            {
                if (_clientService.TryGetCommunityFull(Items[i].Id, out _))
                {
                    continue;
                }

                await _clientService.SendAsync(new GetCommunityFullInfo(Items[i].Id));

                // A row that isn't realized reads the count when it is.
                if (ScrollingHost.ContainerFromIndex(i) is SelectorItem { ContentTemplateRoot: ProfileCell content })
                {
                    content.Subtitle = GetSubtitle(Items[i]);
                }
            }
        }

        private string GetSubtitle(Community community)
        {
            if (_clientService.TryGetCommunityFull(community.Id, out CommunityFullInfo fullInfo))
            {
                return Locale.Declension(Strings.R.Chats, fullInfo.Chats.Count);
            }

            return Strings.Loading;
        }

        private async void OnPrimaryButtonClick(ModalPopup sender, ModalPopupButtonClickEventArgs args)
        {
            args.Cancel = true;

            if (_busy)
            {
                return;
            }

            _busy = true;

            var result = await CommunityHelper.CreateAsync(_clientService, _navigationService, _chat);
            Complete(result);
        }

        private async void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (_busy || e.ClickedItem is not Community community)
            {
                return;
            }

            _busy = true;

            var result = await CommunityHelper.AddAsync(_clientService, _navigationService, community, _chat);
            Complete(result);
        }

        private void Complete(CommunityAddResult result)
        {
            _busy = false;

            if (result == CommunityAddResult.None)
            {
                return;
            }

            Hide();

            if (result == CommunityAddResult.Added)
            {
                var aggregator = _clientService.Session.Resolve<IEventAggregator>();
                aggregator.Publish(new UpdateConfetti());
            }
        }

        private void OnChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new TextListViewItem();
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
            }

            args.IsContainerPrepared = true;
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }
            else if (args.ItemContainer.ContentTemplateRoot is ProfileCell content && args.Item is Community community)
            {
                content.UpdateCommunity(_clientService, community, GetSubtitle(community), args, OnContainerContentChanging);
            }
        }
    }
}
