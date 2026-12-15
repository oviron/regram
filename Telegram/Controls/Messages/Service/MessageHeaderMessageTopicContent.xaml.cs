//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace Telegram.Controls.Messages.Service
{
    public sealed partial class MessageHeaderMessageTopicContent : MessageService
    {
        public MessageHeaderMessageTopicContent()
        {
            DefaultStyleKey = typeof(MessageHeaderMessageTopicContent);
            Click += Service_Click;
        }

        #region InitializeComponent

        private ProfilePicture Photo;
        private TopicIcon Icon;
        private TextBlock TitleLabel;

        protected override void OnApplyTemplate()
        {
            Photo = GetTemplateChild(nameof(Photo)) as ProfilePicture;
            Icon = GetTemplateChild(nameof(Icon)) as TopicIcon;
            TitleLabel = GetTemplateChild(nameof(TitleLabel)) as TextBlock;

            base.OnApplyTemplate();
        }

        #endregion

        protected override void UpdateContent(MessageViewModel message)
        {
            UpdateMessageTopic();
        }

        /// <summary>
        /// Refreshes the header from the topic itself, for when the topic is renamed or
        /// its icon changes while the header is on screen.
        /// </summary>
        public void UpdateMessageTopic()
        {
            if (Message is not MessageViewModel message || !IsTemplateApplied)
            {
                return;
            }

            if (message.ClientService.TryGetForumTopic(message.ChatId, message.TopicId, out ForumTopic topic))
            {
                TitleLabel.Text = topic.Info.Name;
                Photo.Source = null;
                Icon.SetTopic(message.ClientService, topic.Info);
            }
            else if (message.ClientService.TryGetDirectMessagesChatTopic(message.ChatId, message.TopicId, out DirectMessagesChatTopic directMessagesChatTopic))
            {
                TitleLabel.Text = message.ClientService.GetTitle(directMessagesChatTopic.SenderId);
                Photo.Source = ProfilePictureSource.MessageSender(message.ClientService, directMessagesChatTopic.SenderId);

                Icon.Clear();
            }

            AutomationProperties.SetName(this, TitleLabel.Text);
        }

        public override void Recycle()
        {
            base.Recycle();

            if (IsTemplateApplied)
            {
                Photo.Source = null;
                Icon.Clear();
            }
        }

        private void Service_Click(object sender, RoutedEventArgs e)
        {
            if (Message?.Delegate != null)
            {
                // force: false, so tapping the header of the topic already being viewed
                // doesn't push a second navigation.
                Message.Delegate.NavigationService.NavigateToChat(Message.Chat, topic: Message.TopicId, force: false);
            }
        }
    }
}
