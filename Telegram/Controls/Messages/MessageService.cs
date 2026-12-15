//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Delegates;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Telegram.Controls.Messages
{
    public partial class MessageService : Button, IReactionsDelegate
    {
        private MessageViewModel _message;

        private FormattedTextBlock _text;
        private ReactionsPanel _reactions;
        private bool _templateApplied;

        public MessageService()
        {
            DefaultStyleKey = typeof(MessageService);
        }

        public MessageViewModel Message => _message;

        protected bool IsTemplateApplied => _templateApplied;

        #region ContentOpacity

        public double ContentOpacity
        {
            get { return (double)GetValue(ContentOpacityProperty); }
            set { SetValue(ContentOpacityProperty, value); }
        }

        public static readonly DependencyProperty ContentOpacityProperty =
            DependencyProperty.Register("ContentOpacity", typeof(double), typeof(MessageService), new PropertyMetadata(1d));

        #endregion

        /// <summary>
        /// Subclasses take their own parts first and call this last: it is what renders a
        /// message that arrived before the template.
        /// </summary>
        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            if (_text != null)
            {
                _text.TextEntityClick -= Message_TextEntityClick;
            }

            _text = GetTemplateChild("Text") as FormattedTextBlock;
            _reactions = null;

            if (_text != null)
            {
                _text.TextEntityClick += Message_TextEntityClick;
            }

            _templateApplied = true;

            if (_message != null)
            {
                UpdateMessage(_message);
            }
        }

        private void Message_TextEntityClick(object sender, TextEntityClickEventArgs e)
        {
            if (_message is not MessageViewModel message || message.Delegate == null)
            {
                return;
            }

            if (e.Type is TextEntityTypeMention && e.Text is string username)
            {
                message.Delegate.OpenUsername(username);
            }
            else if (e.Type is TextEntityTypeMentionName mentionName)
            {
                message.Delegate.OpenUser(mentionName.UserId);
            }
            else if (e.Type is TextEntityTypeTextUrl textUrl)
            {
                if (MessageServiceText.TryGetCommunityId(textUrl.Url, out long communityId))
                {
                    message.Delegate.NavigationService.ShowPopup(new CommunityPopup(), communityId);
                }
                else
                {
                    message.Delegate.OpenUrl(textUrl.Url, true, new OpenUrlSourceChat(message.ChatId, message.SenderId));
                }
            }
            else if (e.Type is TextEntityTypeUrl && e.Text is string url)
            {
                message.Delegate.OpenUrl(url, false, new OpenUrlSourceChat(message.ChatId, message.SenderId));
            }
        }

        public void UpdateMessage(MessageViewModel message)
        {
            _message = message;

            if (!_templateApplied)
            {
                return;
            }

            UpdateText(message);
            UpdateContent(message);
            UpdateMessageInteractionInfo(message);
        }

        /// <summary>
        /// Shows the message's service text in the template's Text part, if it has one.
        /// </summary>
        protected virtual void UpdateText(MessageViewModel message)
        {
            if (_text == null)
            {
                return;
            }

            var entities = MessageServiceText.GetEntities(message, true);
            if (entities.Text != null)
            {
                _text.SetText(message.ClientService, entities);
                AutomationProperties.SetName(this, entities.Text);
            }
        }

        /// <summary>
        /// Called when the container goes back on the recycle queue: releases what the
        /// control holds, so a service message off screen doesn't keep its whole view model
        /// (and the inlines its text built) alive.
        ///
        /// Overrides must also reset any template state <see cref="UpdateContent"/> only
        /// sets conditionally — the same container comes back for another message of the
        /// same type, and whatever isn't reset is inherited by it.
        /// </summary>
        public virtual void Recycle()
        {
            _text?.Clear();
            _message = null;
        }

        /// <summary>
        /// Fills in whatever the subclass's own template shows; the base control only
        /// knows how to render the message as text.
        /// </summary>
        protected virtual void UpdateContent(MessageViewModel message)
        {
        }

        public void UpdateMessageInteractionInfo(MessageViewModel message)
        {
            UpdateMessageReactions(message, false);
        }

        public void UpdateMessageReactions(MessageViewModel message, bool animate)
        {
            // The panel is deferred: most service messages never have reactions, and once realized
            // it stays, since the container is reused.
            if (_reactions == null)
            {
                if (!_templateApplied || message?.InteractionInfo?.Reactions?.Reactions.Count is not > 0)
                {
                    return;
                }

                _reactions = GetTemplateChild("Reactions") as ReactionsPanel;
            }

            _reactions?.UpdateMessageReactions(message, animate);
        }
    }

    public partial class DashedLine : XamlPath
    {
        private readonly LineGeometry _geometry;

        public DashedLine()
        {
            _geometry = new LineGeometry();
            Data = _geometry;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var size = base.MeasureOverride(availableSize);
            return new Size(size.Width, 2);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _geometry.StartPoint = new Windows.Foundation.Point(0, 1);
            _geometry.EndPoint = new Windows.Foundation.Point(finalSize.Width, 1);

            var size = base.ArrangeOverride(finalSize);
            return new Size(size.Width, 2);
        }
    }
}
