//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Gallery;
using Windows.UI.Xaml;

namespace Telegram.ViewModels.Chats
{
    public partial class ChatGalleryViewModel : GalleryViewModelBase
    {
        // One more than a page, so that the anchor the window is centred on is included and can
        // be told apart from the messages that follow it.
        private const int LoadLimit = 21;

        // The largest page, and how many of them to go through for a position in a thread.
        private const int CountLimit = 100;
        private const int CountPages = 10;

        private readonly long _chatId;
        private readonly long _upgradedFromChatId;
        private readonly MessageTopic _topic;

        // The match count of each chat, last as reported by a search in it.
        private int _chatTotal;
        private int _upgradedFromTotal;

        private readonly SearchMessagesFilter _filter;

        private readonly bool _isMirrored;

        // What a thread starts from, limited to what the filter matches; null when nothing does.
        // For a channel post sent as an album it's every item of it, but only the first belongs to
        // the thread, so a search in the thread doesn't find the others.
        private readonly Message[] _threadMessages;

        // How many of them the search has returned, and so includes in its total.
        private int _threadFound;
        private bool _threadReached;

        public ChatGalleryViewModel(IClientService clientService, IStorageService storageService, IEventAggregator aggregator, long chatId, MessageTopic topic, MessageWithOwner selected, MessageProperties properties, bool mirrored = false, SearchMessagesFilter filter = null, long upgradedFromChatId = 0, MessageThreadInfo thread = null)
            : base(clientService, storageService, aggregator)
        {
            _isMirrored = mirrored;

            _chatId = chatId;
            _upgradedFromChatId = upgradedFromChatId;
            _topic = topic;

            if (topic is MessageTopicThread)
            {
                _offset = null;
            }

            if (filter != null)
            {
                _filter = filter;
            }
            else if (selected.Content is MessageAnimation)
            {
                _filter = new SearchMessagesFilterAnimation();
            }
            else if (selected.Content is MessageVideoNote)
            {
                _filter = new SearchMessagesFilterVideoNote();
            }
            else if (selected.Content is MessageDocument)
            {
                _filter = new SearchMessagesFilterDocument();
            }
            else
            {
                _filter = new SearchMessagesFilterPhotoAndVideo();
            }

            if (thread != null)
            {
                var threadMessages = thread.Messages.Where(x => IsMatch(_filter, x.Content)).ToArray();
                if (threadMessages.Length > 0)
                {
                    _threadMessages = threadMessages;
                }
            }

            Items = new RangeObservableCollection<GalleryMedia> { new GalleryMessage(clientService, selected, properties) };
            SelectedItem = Items[0];
            FirstItem = Items[0];

            Initialize(selected.ChatId, selected.Id);
        }

        protected override MessageTopic Topic => _topic;

        #region Paging

        private async void Initialize(long chatId, long fromMessageId)
        {
            IsLoading = true;

            try
            {
                const int limit = 20;

                var messages = await SearchAsync(chatId, fromMessageId, -limit / 2, limit);
                if (messages == null)
                {
                    return;
                }

                if (_upgradedFromChatId != 0)
                {
                    var otherChatId = chatId == _upgradedFromChatId ? _chatId : _upgradedFromChatId;
                    if (await ClientService.SendAsync(new GetChatMessageCount(otherChatId, _topic, _filter, false)) is Count count)
                    {
                        SetTotal(otherChatId, count.CountValue);
                    }
                }

                var properties = await GetPropertiesAsync(messages);

                SetTotal(chatId, messages.TotalCount);

                Merge(messages, properties, fromMessageId, true);
                Merge(messages, properties, fromMessageId, false);

                // Nothing pages until the selection moves, so a message opened at the edge of its
                // chat would show none of the other chat's media until then. The offset below is
                // taken from the opened message's index, so it counts whatever this prepends.
                if (_upgradedFromChatId != 0 && !HasMessagesBeyond(messages, fromMessageId, chatId == _upgradedFromChatId))
                {
                    var ascending = chatId == _upgradedFromChatId;
                    await LoadOtherChatAsync(ascending, ascending == _isMirrored);
                }

                if (_firstItem is GalleryMessage first)
                {
                    int? position;

                    if (_topic is MessageTopicThread)
                    {
                        position = await GetThreadPositionAsync(messages, first.Id);
                    }
                    else
                    {
                        // getChatMessagePosition counts from the newest match, which is the order
                        // Items are in when mirrored and the reverse of it otherwise.
                        var response = await ClientService.SendAsync(new GetChatMessagePosition(first.ChatId, _topic, _filter, first.Id));
                        position = response is Count count ? count.CountValue - 1 : 0;
                    }

                    var index = Items.IndexOf(first);

                    // The basic group's media follows all of the chat's.
                    if (first.ChatId == _upgradedFromChatId)
                    {
                        position += _chatTotal;
                    }

                    _offset = _isMirrored
                        ? position - index
                        : TotalItems - position - index - 1;
                }

                OnSelectedItemChanged(_selectedItem);
            }
            finally
            {
                IsLoading = false;
            }
        }

        protected override Task<IncrementalLoadResult> LoadPreviousAsync()
        {
            return LoadAsync(true);
        }

        protected override Task<IncrementalLoadResult> LoadNextAsync()
        {
            return LoadAsync(false);
        }

        private async Task<IncrementalLoadResult> LoadAsync(bool prepend)
        {
            if ((prepend ? Items.FirstOrDefault() : Items.LastOrDefault()) is not GalleryMessage anchor)
            {
                return new IncrementalLoadResult(0, false);
            }

            // Newer messages precede the first item when mirrored and follow the last one
            // otherwise, so one flag picks both the side to ask for and the order to read it in.
            // A negative offset starts the window that many messages after the anchor, which is
            // only what the newer side needs.
            var ascending = prepend == _isMirrored;

            var messages = await SearchAsync(anchor.ChatId, anchor.Id, ascending ? -LoadLimit + 1 : 0, LoadLimit);
            if (messages == null)
            {
                return new IncrementalLoadResult(0, false);
            }

            // Only a message past the anchor on this side means more to come. The count can't say:
            // the newer side's request fills the rest of its limit with older messages, and the
            // older side's leaves the anchor out. NextFromMessageId only answers for the older side.
            var hasMoreItems = HasMessagesBeyond(messages, anchor.Id, ascending);

            IncrementalLoadResult result;

            if (!hasMoreItems && _upgradedFromChatId != 0 && (ascending ? anchor.ChatId == _upgradedFromChatId : anchor.ChatId == _chatId))
            {
                result = await LoadOtherChatAsync(ascending, prepend);
            }
            else
            {
                var properties = await GetPropertiesAsync(messages);

                SetTotal(anchor.ChatId, messages.TotalCount);

                var count = Merge(messages, properties, anchor.Id, prepend);
                result = new IncrementalLoadResult((uint)count, hasMoreItems);

                // Either end gives away a position that was too far from both to count.
                if (_offset == null && !hasMoreItems)
                {
                    // LoadMore takes what was prepended off the offset.
                    _offset = prepend ? count : TotalItems - Items.Count;
                }
            }

            OnSelectedItemChanged(_selectedItem);

            return result;
        }

        // Older past the chat's oldest message, newer past the basic group's newest.
        private async Task<IncrementalLoadResult> LoadOtherChatAsync(bool ascending, bool prepend)
        {
            var chatId = ascending ? _chatId : _upgradedFromChatId;

            // The newer side starts from the chat's first message, server id 1.
            var messages = ascending
                ? await SearchAsync(chatId, 1L << 20, -LoadLimit + 1, LoadLimit)
                : await SearchAsync(chatId, 0, 0, LoadLimit);

            if (messages == null)
            {
                return new IncrementalLoadResult(0, false);
            }

            var properties = await GetPropertiesAsync(messages);

            SetTotal(chatId, messages.TotalCount);

            // Every message of the other chat lies on this side, so Merge keeps them all.
            var count = Merge(messages, properties, ascending ? 0 : long.MaxValue, prepend);

            return new IncrementalLoadResult((uint)count, messages.Messages.Count > 0);
        }

        private static bool HasMessagesBeyond(FoundChatMessages messages, long fromMessageId, bool ascending)
        {
            foreach (var message in messages.Messages)
            {
                if (message != null && (ascending ? message.Id > fromMessageId : message.Id < fromMessageId))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task<FoundChatMessages> SearchAsync(long chatId, long fromMessageId, int offset, int limit)
        {
            var response = await ClientService.SendAsync(new SearchChatMessages(chatId, _topic, string.Empty, null, fromMessageId, offset, limit, _filter));
            if (response is not FoundChatMessages messages)
            {
                return null;
            }

            if (_threadMessages != null)
            {
                // The anchor takes a place too, so this offset leaves no room for older messages.
                AddThreadMessages(messages, fromMessageId, offset > 1 - limit);
            }

            return messages;
        }

        /// <summary>
        /// The number of matches newer than a message of the thread, or null when it's too far from
        /// both ends. getChatMessagePosition doesn't support threads, so this counts the messages on
        /// each side of the given window, a page at a time, until either side has no more.
        /// </summary>
        private async Task<int?> GetThreadPositionAsync(FoundChatMessages window, long messageId)
        {
            var oldestId = messageId;
            var newestId = messageId;

            var older = CountBeyond(window, false, ref oldestId);
            var newer = CountBeyond(window, true, ref newestId);

            if (_threadMessages != null && !_threadReached)
            {
                // The total is only right once it's known which of these the search returns.
                var start = await SearchAsync(_chatId, _threadMessages[0].Id, -1, 3);
                if (start == null)
                {
                    return null;
                }

                SetTotal(_chatId, start.TotalCount);
            }

            if (newer == 0)
            {
                return 0;
            }
            else if (older == 0)
            {
                return TotalItems - 1;
            }

            for (int i = 0; i < CountPages && older + newer + 1 < TotalItems; i++)
            {
                var ascending = i % 2 == 0;

                var messages = await SearchAsync(_chatId, ascending ? newestId : oldestId, ascending ? -CountLimit + 1 : 0, CountLimit);
                if (messages == null)
                {
                    return null;
                }

                var count = ascending
                    ? CountBeyond(messages, true, ref newestId)
                    : CountBeyond(messages, false, ref oldestId);
                if (count == 0)
                {
                    return ascending ? newer : TotalItems - older - 1;
                }

                if (ascending)
                {
                    newer += count;
                }
                else
                {
                    older += count;
                }
            }

            return older + newer + 1 < TotalItems ? null : newer;
        }

        // Moves the given id to the furthest message counted.
        private static int CountBeyond(FoundChatMessages messages, bool ascending, ref long messageId)
        {
            var fromMessageId = messageId;
            var count = 0;

            foreach (var message in messages.Messages)
            {
                if (message == null || (ascending ? message.Id <= fromMessageId : message.Id >= fromMessageId))
                {
                    continue;
                }

                messageId = ascending ? Math.Max(messageId, message.Id) : Math.Min(messageId, message.Id);
                count++;
            }

            return count;
        }

        /// <summary>
        /// Adds the messages the thread starts from once no comment is left before
        /// <paramref name="fromMessageId"/>. Any earlier they would be merged ahead of comments
        /// that are still to be loaded.
        /// </summary>
        private void AddThreadMessages(FoundChatMessages messages, long fromMessageId, bool includesOlder)
        {
            var result = new MutableVector<Message>(messages.Messages.Count + _threadMessages.Length);
            var found = 0;

            foreach (var message in messages.Messages)
            {
                if (message != null && Array.Exists(_threadMessages, x => x.Id == message.Id))
                {
                    found++;
                    continue;
                }

                result.Add(message);

                if (message != null && message.Id < fromMessageId)
                {
                    includesOlder = false;
                }
            }

            _threadFound = Math.Max(_threadFound, found);

            if (includesOlder)
            {
                _threadReached = true;
                result.AddRange(_threadMessages);
            }

            if (_threadReached)
            {
                messages.TotalCount += _threadMessages.Length - _threadFound;
            }

            messages.Messages = result;
        }

        private static bool IsMatch(SearchMessagesFilter filter, MessageContent content)
        {
            return filter switch
            {
                SearchMessagesFilterPhotoAndVideo => content is MessagePhoto or MessageVideo,
                SearchMessagesFilterDocument => content is MessageDocument,
                SearchMessagesFilterAnimation => content is MessageAnimation,
                _ => false
            };
        }

        private void SetTotal(long chatId, int totalCount)
        {
            if (chatId == _upgradedFromChatId)
            {
                _upgradedFromTotal = totalCount;
            }
            else
            {
                _chatTotal = totalCount;
            }

            TotalItems = _chatTotal + _upgradedFromTotal;
        }

        private Task<IDictionary<MessageId, MessageProperties>> GetPropertiesAsync(FoundChatMessages messages)
        {
            return ClientService.GetMessagePropertiesAsync(messages.Messages.Select(x => new MessageId(x)));
        }

        /// <summary>
        /// Adds the messages that lie on one side of <paramref name="fromMessageId"/>, nearest
        /// first, and returns how many were added. The response is a window centred on the
        /// anchor, so each call keeps only the half it asked for.
        /// </summary>
        private int Merge(FoundChatMessages messages, IDictionary<MessageId, MessageProperties> properties, long fromMessageId, bool prepend)
        {
            var ascending = prepend == _isMirrored;

            var side = ascending
                ? messages.Messages.Where(x => x != null && x.Id > fromMessageId).OrderBy(x => x.Id)
                : messages.Messages.Where(x => x != null && x.Id < fromMessageId).OrderByDescending(x => x.Id);

            var count = 0;

            foreach (var message in side)
            {
                if (message.Content is MessagePhoto or MessageVideo or MessageAnimation or MessageDocument
                    && properties.TryGetValue(new MessageId(message), out MessageProperties props))
                {
                    Items.Put(prepend, new GalleryMessage(ClientService, message, props));
                    count++;
                }
                else
                {
                    TotalItems--;
                }
            }

            return count;
        }

        #endregion

        public override void View()
        {
            FirstItem = null;

            var message = _selectedItem as GalleryMessage;
            if (message == null || !message.CanBeViewed)
            {
                return;
            }

            NavigationService.NavigateToChat(message.ChatId, message.Id, _topic);
        }

        #region Advertisements

        private DispatcherTimer _advertisementsTimer;
        private GalleryMessage _advertisementsSource;

        private bool _advertisementsHidden;

        public override async void PlaybackStarted(GalleryMedia item)
        {
            if (_advertisementsHidden || item is not GalleryMessage { CanGetVideoAdvertisements: true } message)
            {
                return;
            }

            if (_advertisementsSource?.ChatId == message.ChatId && _advertisementsSource?.Id == message.Id)
            {
                return;
            }

            _advertisementsSource = message;

            if (message.Advertisements == null)
            {
                message.Advertisements = new VideoMessageAdvertisements(Array.Empty<VideoMessageAdvertisement>(), -1, -1);

                var response = await ClientService.SendAsync(new GetVideoMessageAdvertisements(message.ChatId, message.Id));
                if (response is VideoMessageAdvertisements advertisements)
                {
                    message.Advertisements = advertisements;
                }

                if (_advertisementsSource != null && (_advertisementsSource?.ChatId != message.ChatId || _advertisementsSource?.Id != message.Id))
                {
                    return;
                }
            }

            if (message.Advertisements.Advertisements.Empty())
            {
                return;
            }

            if (_advertisementsTimer == null)
            {
                _advertisementsTimer = new DispatcherTimer();
                _advertisementsTimer.Tick += AdvertisementsTimer_Tick;
            }
            else
            {
                _advertisementsTimer.Stop();
            }

            message.AdvertisementsSelectedIndex = 0;

            _advertisementsTimer.Interval = TimeSpan.FromSeconds(message.Advertisements.StartDelay);
            _advertisementsTimer.Start();
        }

        private void AdvertisementsTimer_Tick(object sender, object e)
        {
            _advertisementsTimer.Stop();

            if (SelectedItem is not GalleryMessage message)
            {
                return;
            }

            if (_advertisementsSource == null || (_advertisementsSource.ChatId != message.ChatId || _advertisementsSource.Id != message.Id))
            {
                _advertisementsSource = null;
                return;
            }

            Delegate?.UpdateAdvertisement(_advertisementsSource.GetNextAdvertisement());
        }

        public override void PlaybackStopped()
        {
            _advertisementsTimer?.Stop();
            _advertisementsSource = null;

            Delegate?.UpdateAdvertisement(null);
        }

        public override void AdvertisementDisplayed()
        {
            if (SelectedItem is not GalleryMessage message)
            {
                return;
            }

            if (_advertisementsSource == null || (_advertisementsSource.ChatId != message.ChatId || _advertisementsSource.Id != message.Id))
            {
                _advertisementsSource = null;
                return;
            }

            _advertisementsTimer.Interval = TimeSpan.FromSeconds(message.Advertisements.BetweenDelay);
            _advertisementsTimer.Start();
        }

        public override void HideAdvertisement()
        {
            if (IsPremium)
            {
                _advertisementsHidden = true;
                ClientService.Send(new ToggleHasSponsoredMessagesEnabled(false));

                ToastPopup.Show(XamlRoot, Strings.AdHidden, ToastPopupIcon.AntiSpam);
            }
            else if (IsPremiumAvailable)
            {
                NavigationService.ShowPromo(new PremiumSourceFeature(new PremiumFeatureDisabledAds()));
            }
        }

        #endregion
    }
}
