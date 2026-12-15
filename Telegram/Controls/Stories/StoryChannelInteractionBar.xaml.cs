//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls.Messages;
using Telegram.Converters;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Streams;
using Telegram.Td.Api;
using Telegram.ViewModels.Stories;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace Telegram.Controls.Stories
{
    public sealed partial class StoryChannelInteractionBar : UserControl
    {
        private StoryViewModel _viewModel;
        public StoryViewModel ViewModel => _viewModel;

        public StoryReactionButton ReactionButton => ReactButton;

        public StoryChannelInteractionBar()
        {
            InitializeComponent();
        }

        public event RoutedEventHandler ShareClick
        {
            add => ShareButton.Click += value;
            remove => ShareButton.Click -= value;
        }

        public void Update(StoryViewModel story)
        {
            _viewModel = story;

            if (story.ClientService.TryGetUser(story.PosterChatId, out User user) && user.Type is UserTypeBot)
            {
                Visibility = Visibility.Collapsed;
            }
            else
            {
                Visibility = Visibility.Visible;
            }

            ShareButton.Visibility = story.CanBeForwarded
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (story.Chat.Type is ChatTypeSupergroup)
            {
                ReplyDisabled.Visibility = Visibility.Collapsed;

                // Never 0: whoever is looking at it has seen it.
                ViewersCount.Text = Formatter.ShortNumber(Math.Max(1, story.InteractionInfo?.ViewCount ?? 0));
                ViewersIcon.Visibility =
                    ViewersCount.Visibility = Visibility.Visible;
            }
            else
            {
                ReplyDisabled.Visibility = Visibility.Visible;

                ViewersIcon.Visibility =
                    ViewersCount.Visibility = Visibility.Collapsed;
            }

            ReactButton.Visibility = Visibility.Visible;
            ReactButton.SetReaction(story);
        }
    }
}
