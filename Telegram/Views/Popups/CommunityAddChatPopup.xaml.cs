//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Popups
{
    public sealed partial class CommunityAddChatPopup : ModalPopup
    {
        private readonly IClientService _clientService;
        private readonly INavigationService _navigationService;
        private readonly Community _community;
        private readonly IList<Chat> _chats;

        private bool _busy;

        public CommunityAddChatPopup(IClientService clientService, INavigationService navigationService, Community community, IList<Chat> chats)
        {
            _clientService = clientService;
            _navigationService = navigationService;
            _community = community;
            _chats = chats;

            Items = new RangeObservableCollection<Chat>();
            Items.ReplaceWith(chats);

            InitializeComponent();

            Title = Strings.CommunityAddAChatToCommunityHeader;
        }

        public RangeObservableCollection<Chat> Items { get; }

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            var query = SearchField.Text.Trim();
            var found = new List<Chat>();

            foreach (var chat in _chats)
            {
                if (chat.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                {
                    found.Add(chat);
                }
            }

            Items.ReplaceWith(found);
        }

        private async void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (_busy || e.ClickedItem is not Chat chat)
            {
                return;
            }

            _busy = true;

            var result = await CommunityHelper.AddAsync(_clientService, _navigationService, _community, chat);

            _busy = false;

            if (result != CommunityAddResult.None)
            {
                Hide();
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
            else if (args.ItemContainer.ContentTemplateRoot is ProfileCell content && args.Item is Chat chat)
            {
                content.UpdateChat(_clientService, chat, 36);
                content.Subtitle = CommunityHelper.GetSubtitle(_clientService, chat);
            }

            args.Handled = true;
        }
    }
}
