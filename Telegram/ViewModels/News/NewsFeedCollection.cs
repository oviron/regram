//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.ViewModels.News
{
    public enum NewsFeedState
    {
        Loading,
        Loaded,
        Ended,
        Empty,
        Failed
    }

    public abstract partial class NewsFeedCollection : IncrementalCollection<NewsFeedEntry>
    {
        protected const int PageSize = 30;

        protected readonly IClientService _clientService;

        // Bumped on Restart. A load compares it after its await: rows it would add belong to the
        // list that was restarted away.
        private int _generation;

        protected NewsFeedCollection(IClientService clientService)
        {
            _clientService = clientService;
        }

        public int Generation => _generation;

        /// <summary>
        /// Raised before rows go in above the top one or the top one is replaced, while the list
        /// can still pick how to keep what is on screen in place.
        /// </summary>
        public event EventHandler InsertingAtTop;

        protected void OnInsertingAtTop()
        {
            InsertingAtTop?.Invoke(this, EventArgs.Empty);
        }

        private NewsFeedState _state;
        public NewsFeedState State
        {
            get => _state;
            private set
            {
                Set(ref _state, value);
            }
        }

        /// <summary>
        /// Raised when the list starts over, taking the ads placed in it along.
        /// </summary>
        public event EventHandler Restarted;

        public override void Restart()
        {
            _generation++;
            State = NewsFeedState.Loading;
            base.Restart();

            Restarted?.Invoke(this, EventArgs.Empty);
        }

        // Either end of the list can be an ad, which has no position to page from.
        protected NewsFeedEntry FirstPost
        {
            get
            {
                for (int i = 0; i < Count; i++)
                {
                    if (!this[i].IsSponsored)
                    {
                        return this[i];
                    }
                }

                return null;
            }
        }

        protected int LastPostIndex
        {
            get
            {
                for (int i = Count - 1; i >= 0; i--)
                {
                    if (!this[i].IsSponsored)
                    {
                        return i;
                    }
                }

                return -1;
            }
        }

        protected IncrementalLoadResult Loaded(uint added, bool hasMoreItems)
        {
            State = Count == 0
                ? NewsFeedState.Empty
                : hasMoreItems ? NewsFeedState.Loaded : NewsFeedState.Ended;

            return new IncrementalLoadResult(added, hasMoreItems);
        }

        // A page still in flight was asked for before what changed: it is dropped, and the list
        // pages on from the rows that are left.
        protected void ResumePaging()
        {
            _generation++;

            HasMoreItems = false;
            HasMoreItems = true;

            State = Count == 0
                ? NewsFeedState.Loading
                : NewsFeedState.Loaded;
        }

        // A failed later page keeps the rows there are, and the list just stops.
        protected IncrementalLoadResult Failed()
        {
            State = Count == 0
                ? NewsFeedState.Failed
                : NewsFeedState.Ended;

            return new IncrementalLoadResult(0, false);
        }

        // Null for an item already in listed, or one with no row.
        protected static NewsFeedEntry CreateEntry(long recommendationId, NewsfeedItem item, HashSet<MessageKey> listed)
        {
            if (item is NewsfeedItemMessage message)
            {
                if (listed.Add(new MessageKey(message.Message.ChatId, message.Message.Id)))
                {
                    return new NewsFeedEntry(message, new NewsfeedRecommendation(recommendationId, message.RecommendationRank));
                }
            }
            else if (item is NewsfeedItemMessageAlbum album && album.Messages.Count > 0)
            {
                if (listed.Add(new MessageKey(album.Messages[0].ChatId, album.Messages[0].Id)))
                {
                    return new NewsFeedEntry(album, new NewsfeedRecommendation(recommendationId, album.FirstRecommendationRank));
                }
            }

            return null;
        }

        protected readonly record struct MessageKey(long ChatId, long MessageId);

        /// <summary>
        /// Gives the message its new content and replaces its row, which renders it again.
        /// </summary>
        public void UpdateContent(long chatId, long messageId, MessageContent content)
        {
            for (int i = 0; i < Count; i++)
            {
                var message = this[i].Find(chatId, messageId);
                if (message != null)
                {
                    message.Content = content;
                    this[i] = this[i].Rebuild();
                    return;
                }
            }
        }

        /// <summary>
        /// Returns the row holding the message, for the list to refresh its counters, or null.
        /// </summary>
        public NewsFeedEntry UpdateInteractionInfo(long chatId, long messageId, MessageInteractionInfo interactionInfo)
        {
            for (int i = 0; i < Count; i++)
            {
                var entry = this[i];

                var message = entry.Find(chatId, messageId);
                if (message != null)
                {
                    message.InteractionInfo = interactionInfo;

                    if (entry.ViewModel != null && entry.Message == message)
                    {
                        entry.ViewModel.InteractionInfo = interactionInfo;
                    }

                    return entry;
                }
            }

            return null;
        }

        public void Delete(long chatId, ISet<long> messageIds)
        {
            for (int i = Count - 1; i >= 0; i--)
            {
                var entry = this[i];

                var left = entry.Without(chatId, messageIds);
                if (left == null)
                {
                    RemoveAt(i);
                }
                else if (left != entry)
                {
                    this[i] = left;
                }
            }
        }
    }

    /// <summary>
    /// For you: pages of recommendations. Every request hands out new ones, so a page is just the next
    /// request, deduplicated against what is listed.
    /// </summary>
    public partial class NewsForYouCollection : NewsFeedCollection
    {
        private readonly HashSet<MessageKey> _listed = new();

        private bool _refresh;

        // The list holds at most one interests block, and none once interests were saved.
        private NewsFeedEntry _interests;
        private bool _interestsSaved;

        public NewsForYouCollection(IClientService clientService)
            : base(clientService)
        {
        }

        /// <summary>
        /// Starts the list over. <paramref name="refresh"/> tells the server the user asked for it.
        /// </summary>
        public void Reload(bool refresh)
        {
            _refresh = refresh;
            Restart();
        }

        private bool _hasNewPosts;

        /// <summary>
        /// Whether the list offers to start over, its rows having been left long enough ago.
        /// </summary>
        public bool HasNewPosts
        {
            get => _hasNewPosts;
            set => Set(ref _hasNewPosts, value);
        }

        public bool HasInterests => _interests != null;

        public NewsFeedEntry Interests => _interests;

        /// <summary>
        /// Raised when the interests block is added or removed, and when a first page has none.
        /// </summary>
        public event EventHandler InterestsChanged;

        /// <summary>
        /// Takes the interests block out once interests are saved, and keeps it out of the pages
        /// that follow.
        /// </summary>
        public void RemoveInterests()
        {
            _interestsSaved = true;

            if (_interests != null)
            {
                Remove(_interests);
                _interests = null;
            }

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        public override void Restart()
        {
            _listed.Clear();
            _interests = null;
            HasNewPosts = false;
            base.Restart();
        }

        /// <summary>
        /// Takes out the rows below the last one seen, which were picked before the server learned
        /// what the user just told it, and pages on from there. Ads among them go back to the queue.
        /// </summary>
        public void DropUnseen(NewsSponsoredQueue ads)
        {
            if (Count == 0)
            {
                return;
            }

            var interests = false;

            for (int i = Count - 1; i >= 0; i--)
            {
                var entry = this[i];
                if (entry.IsSeen)
                {
                    break;
                }

                RemoveAt(i);

                if (entry.IsSponsored)
                {
                    ads.Unplace(entry);
                }
                else if (entry.IsInterests)
                {
                    _interests = null;
                    interests = true;
                }
                else
                {
                    // Free to come again in a later page.
                    var first = entry.Messages[0];
                    _listed.Remove(new MessageKey(first.ChatId, first.Id));
                }
            }

            ResumePaging();

            if (interests)
            {
                InterestsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private NewsFeedEntry CreateInterests(NewsfeedItem item)
        {
            if (item is NewsfeedItemInterestCategories interests && _interests == null && !_interestsSaved)
            {
                return _interests = new NewsFeedEntry(interests);
            }

            return null;
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            var refresh = _refresh;
            _refresh = false;

            var initial = Count == 0;
            var generation = Generation;

            var response = await _clientService.SendAsync(new GetRecommendedNewsfeed(PageSize, refresh));
            if (generation != Generation)
            {
                return new IncrementalLoadResult(0, false);
            }

            if (response is not NewsfeedRecommendations recommendations)
            {
                return Failed();
            }

            var added = 0u;

            var interests = false;

            foreach (var item in recommendations.Items)
            {
                var entry = CreateEntry(recommendations.RecommendationId, item, _listed) ?? CreateInterests(item);
                if (entry != null)
                {
                    interests |= entry.IsInterests;

                    Add(entry);
                    added++;
                }
            }

            if (interests || initial)
            {
                InterestsChanged?.Invoke(this, EventArgs.Empty);
            }

            return Loaded(added, recommendations.Items.Count > 0);
        }
    }

    /// <summary>
    /// Recommendations relevant to a query, from either tab. One page: the search is not paged.
    /// </summary>
    public partial class NewsSearchCollection : NewsFeedCollection
    {
        private const int SearchLimit = 50;

        private readonly HashSet<MessageKey> _listed = new();

        private string _query;

        public NewsSearchCollection(IClientService clientService)
            : base(clientService)
        {
        }

        public string Query => _query;

        public void Search(string query)
        {
            _query = query;
            Restart();
        }

        public override void Restart()
        {
            _listed.Clear();
            base.Restart();
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            if (string.IsNullOrEmpty(_query))
            {
                return new IncrementalLoadResult(0, false);
            }

            var generation = Generation;

            var response = await _clientService.SendAsync(new SearchRecommendedNewsfeed(_query, SearchLimit));
            if (generation != Generation)
            {
                return new IncrementalLoadResult(0, false);
            }

            if (response is not NewsfeedRecommendations recommendations)
            {
                return Failed();
            }

            var added = 0u;

            foreach (var item in recommendations.Items)
            {
                var entry = CreateEntry(recommendations.RecommendationId, item, _listed);
                if (entry != null)
                {
                    Add(entry);
                    added++;
                }
            }

            return Loaded(added, false);
        }
    }

    /// <summary>
    /// Added: the channels' posts newest first, opened at the read position and paged both ways
    /// from there. Older pages come through incremental loading, newer ones through
    /// <see cref="LoadNewerAsync"/> as the list nears its top.
    /// </summary>
    public partial class NewsAddedCollection : NewsFeedCollection
    {
        private readonly int _chatFolderId;

        private bool _hasNewer;
        private bool _loadingNewer;

        // The next first page starts from the newest post rather than the read one.
        private bool _fromNewest;

        public NewsAddedCollection(IClientService clientService, int chatFolderId)
            : base(clientService)
        {
            _chatFolderId = chatFolderId;
        }

        public int ChatFolderId => _chatFolderId;

        /// <summary>
        /// Whether there are posts newer than the top row that the list does not hold yet.
        /// </summary>
        public bool HasNewer => _hasNewer;

        /// <summary>
        /// Raised with the entry at the read position once the first page holds it.
        /// </summary>
        public event EventHandler<NewsFeedEntry> ReadPositionLoaded;

        /// <summary>
        /// Loads the list again from the newest post, which <see cref="ReadPositionLoaded"/> then
        /// reports as the one to show.
        /// </summary>
        public void ShowNewest()
        {
            _fromNewest = true;
            Restart();
        }

        public override void Restart()
        {
            _hasNewer = false;
            _loadingNewer = false;
            base.Restart();
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            var last = LastPostIndex;
            var initial = last < 0;
            var generation = Generation;

            // The first page starts at the read post, which offset 0 includes, so the read post is
            // its first row; the newer ones above it come through LoadNewerAsync. Every later page
            // continues from the oldest post held, which the response repeats.
            var fromNewest = initial && _fromNewest;

            Td.Api.Object response;
            if (initial)
            {
                _fromNewest = false;
                response = await _clientService.SendAsync(new GetNewsfeed(_chatFolderId, null, !fromNewest, 0, PageSize));
            }
            else
            {
                response = await _clientService.SendAsync(new GetNewsfeed(_chatFolderId, this[last].OldestPosition, false, 0, PageSize));
            }

            if (generation != Generation)
            {
                return new IncrementalLoadResult(0, false);
            }

            if (response is not Td.Api.Messages messages)
            {
                return Failed();
            }

            last = LastPostIndex;

            var oldest = last < 0 ? null : this[last].OldestPosition;
            var older = new List<Message>(messages.MessagesValue.Count);

            foreach (var message in messages.MessagesValue)
            {
                if (message != null && (oldest == null || Compare(message, oldest) > 0))
                {
                    older.Add(message);
                }
            }

            var groups = Group(older);
            var added = 0u;

            foreach (var group in groups)
            {
                last = LastPostIndex;

                if (last >= 0 && TryMerge(last, group))
                {
                    continue;
                }

                Add(CreateEntry(group));
                added++;
            }

            if (initial && FirstPost is NewsFeedEntry first)
            {
                _hasNewer = !fromNewest;
                ReadPositionLoaded?.Invoke(this, first);
            }

            return Loaded(added, older.Count > 0);
        }

        public async Task LoadNewerAsync()
        {
            var first = FirstPost;
            if (!_hasNewer || _loadingNewer || first == null)
            {
                return;
            }

            _loadingNewer = true;

            var generation = Generation;
            var newest = first.NewestPosition;

            // A negative offset asks for that many posts newer than the position, ahead of the
            // position itself; anything not newer than the newest held is dropped below.
            var response = await _clientService.SendAsync(new GetNewsfeed(_chatFolderId, newest, false, -PageSize, PageSize));

            // Restarted while this was in flight: the list it was loading for is gone.
            if (generation != Generation)
            {
                return;
            }

            _loadingNewer = false;

            if (response is not Td.Api.Messages messages)
            {
                _hasNewer = false;
                return;
            }

            _hasNewer = InsertNewer(messages.MessagesValue, FirstPost?.NewestPosition ?? newest) > 0;
        }

        /// <summary>
        /// Asks for the newest posts and puts the ones the list lacks above the rows on screen, which
        /// stay where they are. A full page that doesn't reach the top row only marks that there are
        /// newer posts: inserting it would leave a hole below it.
        /// </summary>
        public async Task RefreshTopAsync()
        {
            var first = FirstPost;
            if (_loadingNewer || first == null)
            {
                return;
            }

            _loadingNewer = true;

            var generation = Generation;
            var newest = first.NewestPosition;

            var response = await _clientService.SendAsync(new GetNewsfeed(_chatFolderId, null, false, 0, PageSize));

            if (generation != Generation)
            {
                return;
            }

            _loadingNewer = false;

            if (response is not Td.Api.Messages messages || Count == 0)
            {
                return;
            }

            var reached = false;

            foreach (var message in messages.MessagesValue)
            {
                if (message != null && Compare(message, newest) >= 0)
                {
                    reached = true;
                    break;
                }
            }

            if (reached || messages.MessagesValue.Count < PageSize)
            {
                InsertNewer(messages.MessagesValue, FirstPost?.NewestPosition ?? newest);
                _hasNewer = false;
            }
            else
            {
                _hasNewer = true;
            }
        }

        /// <summary>
        /// A post that has just arrived. It goes on top only when the list holds everything newer than
        /// its top row; otherwise loading the newer pages brings it.
        /// </summary>
        public void InsertNew(Message message)
        {
            var first = FirstPost;
            if (_hasNewer || _loadingNewer || first == null || Compare(message, first.NewestPosition) >= 0)
            {
                return;
            }

            var group = new List<Message>(1) { message };

            OnInsertingAtTop();

            if (TryMerge(0, group) is false)
            {
                Insert(0, CreateEntry(group));
            }
        }

        /// <summary>
        /// Removes the posts of a channel the user left.
        /// </summary>
        public void RemoveSupergroup(long supergroupId)
        {
            for (int i = Count - 1; i >= 0; i--)
            {
                if (_clientService.TryGetChat(this[i].Message.ChatId, out Chat chat) && chat.Type is ChatTypeSupergroup supergroup && supergroup.SupergroupId == supergroupId)
                {
                    RemoveAt(i);
                }
            }
        }

        // Returns how many of the messages were newer than the position.
        private int InsertNewer(IReadOnlyList<Message> messages, NewsfeedPosition newest)
        {
            var newer = new List<Message>(messages.Count);

            foreach (var message in messages)
            {
                if (message != null && Compare(message, newest) < 0)
                {
                    newer.Add(message);
                }
            }

            var groups = Group(newer);

            if (groups.Count > 0)
            {
                OnInsertingAtTop();
            }

            // Inserted from the oldest up, each at the top, one notification per row.
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                if (Count > 0 && TryMerge(0, groups[i]))
                {
                    continue;
                }

                Insert(0, CreateEntry(groups[i]));
            }

            return newer.Count;
        }

        // Consecutive posts of one album become one group. The feed is newest first, so a group
        // collects its album in decreasing identifier order.
        private static List<List<Message>> Group(List<Message> messages)
        {
            var groups = new List<List<Message>>(messages.Count);

            foreach (var message in messages)
            {
                var last = groups.Count > 0 ? groups[^1][0] : null;
                if (last != null && message.MediaAlbumId != 0 && last.MediaAlbumId == message.MediaAlbumId && last.ChatId == message.ChatId)
                {
                    groups[^1].Add(message);
                }
                else
                {
                    groups.Add(new List<Message>(1) { message });
                }
            }

            return groups;
        }

        private static NewsFeedEntry CreateEntry(List<Message> group)
        {
            if (group.Count == 1)
            {
                return new NewsFeedEntry(new NewsfeedItemMessage(group[0], 0), null);
            }

            group.Reverse();
            return new NewsFeedEntry(new NewsfeedItemMessageAlbum(new Vector<Message>(group), 0), null);
        }

        // An album can straddle two pages: its rest joins the entry already holding the other part,
        // which is replaced in place.
        private bool TryMerge(int index, List<Message> group)
        {
            var entry = this[index];
            var first = group[0];

            if (first.MediaAlbumId == 0 || entry.Message.MediaAlbumId != first.MediaAlbumId || entry.Message.ChatId != first.ChatId)
            {
                return false;
            }

            var messages = new List<Message>();

            if (entry.Item is NewsfeedItemMessageAlbum album)
            {
                messages.AddRange(album.Messages);
            }
            else
            {
                messages.Add(entry.Message);
            }

            foreach (var message in group)
            {
                messages.Add(message);
            }

            messages.Sort(CompareIds);

            this[index] = new NewsFeedEntry(new NewsfeedItemMessageAlbum(new Vector<Message>(messages), 0), null);
            return true;
        }

        private static int CompareIds(Message x, Message y)
        {
            return x.Id.CompareTo(y.Id);
        }

        // Negative when the message comes before the position in the feed, i.e. is newer.
        private static int Compare(Message message, NewsfeedPosition position)
        {
            if (message.Date != position.Date)
            {
                return position.Date.CompareTo(message.Date);
            }
            else if (message.ChatId != position.ChatId)
            {
                return position.ChatId.CompareTo(message.ChatId);
            }

            return position.MessageId.CompareTo(message.Id);
        }
    }
}
