//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls.Cells
{
    public sealed partial class ForumTopicShareCell : Grid
    {
        public ForumTopicShareCell()
        {
            InitializeComponent();
        }

        public void UpdateCell(IClientService clientService, ForumTopic topic)
        {
            Icon.SetTopic(clientService, topic.Info);

            TitleLabel.Text = topic.Info.Name;
        }

        public void UpdateCell(IClientService clientService, DirectMessagesChatTopic topic)
        {
            Icon.Clear();

            TitleLabel.Text = clientService.GetTitle(topic.SenderId);
            Photo.Source = ProfilePictureSource.MessageSender(clientService, topic.SenderId);
        }
    }
}
