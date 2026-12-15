//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls.Gallery;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.ViewModels.Chats;
using Telegram.ViewModels.Gallery;
using Telegram.Views;
using Windows.UI.Xaml;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// The delegate of one feed entry's message. One per entry rather than per page: the feed mixes
    /// chats, and the base class takes the download rules and link sources from <see cref="Chat"/>,
    /// while every action reports the entry's recommendation along with it.
    /// </summary>
    public partial class NewsMessageDelegate : MessageDelegate
    {
        private readonly NewsViewModel _viewModel;
        private readonly NewsFeedEntry _entry;
        private readonly Chat _chat;

        public NewsMessageDelegate(NewsViewModel viewModel, NewsFeedEntry entry, Chat chat)
            : base(viewModel)
        {
            _viewModel = viewModel;
            _entry = entry;
            _chat = chat;
        }

        public override Chat Chat => _chat;

        // An ad has no chat, without which nothing would play: it is taken for a channel's post.
        public override bool CanBeDownloaded(object content, File file)
        {
            if (_entry.IsSponsored)
            {
                return content is Animation or Video
                    && !ClientService.IsDownloadFileCanceled(file.Id)
                    && Settings.AutoDownload.ShouldDownloadVideo(AutoDownloadChat.Channel, file.Size);
            }

            return base.CanBeDownloaded(content, file);
        }

        // An ad is no post of the newsfeed: it reports its clicks, and no event.
        public void SendEvent(MessageViewModel message, NewsfeedAction action)
        {
            if (!_entry.IsSponsored)
            {
                _viewModel.SendEvent(_entry, message.ChatId, message.Id, action);
            }
        }

        public void BeginTimed(MessageViewModel message, NewsfeedAction action, string url)
        {
            if (!_entry.IsSponsored)
            {
                _viewModel.BeginTimed(_entry, message.ChatId, message.Id, action, false, url);
            }
        }

        public override void OpenWebPage(MessageViewModel message)
        {
            if (_entry.IsSponsored)
            {
                _viewModel.OpenAd(_entry, false);
                return;
            }

            if (message.Content is not MessageText text || text.LinkPreview == null)
            {
                return;
            }

            if (text.LinkPreview.InstantViewVersion != 0)
            {
                BeginTimed(message, new NewsfeedActionOpenInstantView(), text.LinkPreview.Url);
                NavigationService.NavigateToInstant(text.LinkPreview.Url);
            }
            else
            {
                BeginTimed(message, new NewsfeedActionOpenLink(false), text.LinkPreview.Url);
                MessageHelper.OpenUrl(ClientService, NavigationService, text.LinkPreview.Url, !text.LinkPreview.SkipConfirmation, new OpenUrlSourceChat(message.ChatId, message.SenderId));
            }
        }

        public override void OpenChat(long chatId, bool profile = false)
        {
            if (chatId == _chat?.Id)
            {
                _viewModel.SendEvent(_entry, _entry.Message.ChatId, _entry.Message.Id, new NewsfeedActionOpenChat());
            }

            if (profile)
            {
                NavigationService.Navigate(typeof(ProfilePage), chatId);
            }
            else
            {
                NavigationService.NavigateToChat(chatId);
            }
        }

        public override void OpenChat(long chatId, long messageId)
        {
            NavigationService.NavigateToChat(chatId, message: messageId);
        }

        public override void OpenMedia(MessageViewModel message, FrameworkElement target, double timestamp = 0)
        {
            if (_entry.IsSponsored)
            {
                _viewModel.OpenAd(_entry, true);
                return;
            }

            if (message.Content is MessagePhoto or MessageVideo)
            {
                OpenGallery(message, target, timestamp);
                return;
            }

            var fileType = GetFileType(message.Content);
            if (fileType != null)
            {
                SendEvent(message, new NewsfeedActionOpenMedia(fileType));
            }

            if (message.Content is MessageAudio or MessageVoiceNote)
            {
                LifetimeService.Current.Playback.Play(target.XamlRoot, message);
            }
        }

        private async void OpenGallery(MessageViewModel message, FrameworkElement target, double timestamp)
        {
            var response = await ClientService.SendAsync(new GetMessageProperties(message.ChatId, message.Id));
            if (response is not MessageProperties properties)
            {
                return;
            }

            GalleryViewModelBase viewModel;

            // An album browses through the chat's media, as in the chat; a single post opens alone.
            if (_entry.Item is NewsfeedItemMessageAlbum)
            {
                viewModel = new ChatGalleryViewModel(ClientService, _viewModel.StorageService, Aggregator, message.ChatId, null, message, properties);
            }
            else
            {
                viewModel = new StandaloneGalleryViewModel(ClientService, _viewModel.StorageService, Aggregator, new GalleryMessage(ClientService, message, properties));
            }

            // Viewed for as long as the viewer stays open.
            var action = new NewsfeedActionOpenMedia(GetFileType(message.Content));
            _viewModel.BeginTimed(_entry, message.ChatId, message.Id, action, true);

            viewModel.NavigationService = NavigationService;
            await GalleryWindow.ShowAsync(NavigationService.XamlRoot, viewModel, target, timestamp);

            _viewModel.EndTimed(action);
        }

        private static FileType GetFileType(MessageContent content)
        {
            return content switch
            {
                MessagePhoto => new FileTypePhoto(),
                MessageVideo => new FileTypeVideo(),
                MessageAnimation => new FileTypeAnimation(),
                MessageAudio => new FileTypeAudio(),
                MessageVoiceNote => new FileTypeVoiceNote(),
                MessageVideoNote => new FileTypeVideoNote(),
                MessageDocument => new FileTypeDocument(),
                _ => null
            };
        }
    }
}
