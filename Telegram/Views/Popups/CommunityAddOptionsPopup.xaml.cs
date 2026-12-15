//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.Views.Popups
{
    public sealed partial class CommunityAddOptionsPopup : ModalPopup
    {
        public CommunityAddOptionsPopup(IClientService clientService, Chat chat, string primaryButtonText)
        {
            InitializeComponent();

            var bot = CommunityHelper.IsBot(chat.Type);

            Title = bot ? Strings.CommunityAddBotTitle : Strings.CommunityAddChatTitle;
            PrimaryButtonText = primaryButtonText;

            Cell.UpdateChat(clientService, chat, 36);
            Cell.Subtitle = CommunityHelper.GetSubtitle(clientService, chat);

            VisibleInfo.Text = bot
                ? Strings.CommunityChatVisibilityVisibleBotInfo
                : Strings.CommunityChatVisibilityVisibleInfo;
            HiddenInfo.Text = bot
                ? Strings.CommunityChatVisibilityHiddenBotInfo
                : Strings.CommunityChatVisibilityHiddenInfo;
        }

        public bool IsHidden => HiddenCheck.IsChecked == true;
    }
}
