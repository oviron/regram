//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Controls.Messages.Service
{
    public sealed partial class MessageChatAddedToCommunityContent : MessageService
    {
        public MessageChatAddedToCommunityContent()
        {
            DefaultStyleKey = typeof(MessageChatAddedToCommunityContent);
            Click += Service_Click;
        }

        #region InitializeComponent

        private ProfilePicture Photo;
        private Border Placeholder;

        protected override void OnApplyTemplate()
        {
            Photo = GetTemplateChild(nameof(Photo)) as ProfilePicture;
            Placeholder = GetTemplateChild(nameof(Placeholder)) as Border;

            base.OnApplyTemplate();
        }

        #endregion

        protected override void UpdateContent(MessageViewModel message)
        {
            if (message.Content is not MessageChatAddedToCommunity chatAddedToCommunity)
            {
                return;
            }

            // Without a photo the card shows the community glyph, not the initials a profile picture would.
            if (message.ClientService.TryGetCommunity(chatAddedToCommunity.CommunityId, out Community community) && community.Photo != null)
            {
                Photo.Source = ProfilePictureSource.Community(message.ClientService, community);
                Photo.Visibility = Visibility.Visible;
                Placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                Photo.Source = null;
                Photo.Visibility = Visibility.Collapsed;
                Placeholder.Visibility = Visibility.Visible;
            }
        }

        private void Service_Click(object sender, RoutedEventArgs e)
        {
            if (Message?.Delegate != null)
            {
                Message.Delegate.ExecuteServiceMessage(Message);
            }
        }
    }
}
