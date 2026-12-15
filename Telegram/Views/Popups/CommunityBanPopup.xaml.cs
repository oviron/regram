//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Linq;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Popups
{
    public enum CommunityBanMode
    {
        /// <summary>
        /// Only lists the chats the member is removed from.
        /// </summary>
        Joined,
        /// <summary>
        /// Lists the chats the member is removed from, and asks whether to.
        /// </summary>
        ConfirmJoined,
        /// <summary>
        /// Lists the chats that leave the community with the member, their owner, and asks whether to.
        /// </summary>
        ConfirmOwned
    }

    public sealed partial class CommunityBanPopup : ModalPopup
    {
        private readonly IClientService _clientService;

        public CommunityBanPopup(IClientService clientService, MessageSender memberId, IReadOnlyList<long> chatIds, CommunityBanMode mode)
        {
            _clientService = clientService;

            Items = clientService.GetChats(chatIds).ToList();

            InitializeComponent();

            var owned = mode == CommunityBanMode.ConfirmOwned;
            var message = Locale.Declension(owned
                ? Strings.R.CommunityBanWarningMessage
                : Strings.R.CommunityBanWillRemoveFromChats, chatIds.Count, clientService.GetTitle(memberId, true));

            Title = owned ? Strings.CommunityBanWarningTitle : Strings.CommunityBanUserTitle;
            TextBlockHelper.SetMarkdown(MessageLabel, message);

            if (mode == CommunityBanMode.Joined)
            {
                PrimaryButtonText = Strings.OK;
            }
            else
            {
                DefaultButton = ModalPopupButton.None;
                PrimaryButtonStyle = BootStrapper.Current.Resources["DangerButtonStyle"] as Style;
                PrimaryButtonText = Strings.Ban;
                SecondaryButtonText = Strings.Cancel;
            }
        }

        public IList<Chat> Items { get; }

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
