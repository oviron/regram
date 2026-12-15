//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.Foundation;
using Windows.UI.Text;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;

namespace Telegram.Controls.Chats
{
    public partial class UsernameCollection : IncrementalCollection<object>, IAutocompleteCollection, ISupportIncrementalLoading
    {
        private readonly IClientService _clientService;
        private readonly long _chatId;
        private readonly MessageTopic _topicId;
        private readonly string _query;

        private readonly bool _bots;
        private readonly bool _guestBots;
        private readonly bool _members;
        private readonly bool _self;

        public UsernameCollection(IClientService clientService, long chatId, MessageTopic topicId, string query, bool bots, bool guestBots, bool members, bool self)
        {
            _clientService = clientService;
            _chatId = chatId;
            _topicId = topicId;
            _query = query;

            _bots = bots;
            _guestBots = guestBots;
            _members = members;
            _self = self;
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            var totalCount = 0u;
            var userIds = new HashSet<long>();

            if (_bots)
            {
                var response = await _clientService.SendAsync(new GetTopChats(new TopChatCategoryInlineBots(), 10));
                if (response is Telegram.Td.Api.Chats chats)
                {
                    foreach (var chat in _clientService.GetChats(chats.ChatIds))
                    {
                        var user = _clientService.GetUser(chat);
                        if (user != null && !userIds.Contains(user.Id) && (user.HasActiveUsername(_query, out _) || ClientEx.SearchByPrefix(user.FullName(), _query)))
                        {
                            userIds.Add(user.Id);

                            Add(user);
                            totalCount++;
                        }
                    }
                }
            }

            if (_guestBots)
            {
                var response = await _clientService.SendAsync(new GetTopChats(new TopChatCategoryGuestBots(), 10));
                if (response is Telegram.Td.Api.Chats chats)
                {
                    foreach (var chat in _clientService.GetChats(chats.ChatIds))
                    {
                        var user = _clientService.GetUser(chat);
                        if (user != null && !userIds.Contains(user.Id) && (user.HasActiveUsername(_query, out _) || ClientEx.SearchByPrefix(user.FullName(), _query)))
                        {
                            userIds.Add(user.Id);

                            Add(user);
                            totalCount++;
                        }
                    }
                }
            }

            if (_members)
            {
                if (_self && string.IsNullOrEmpty(_query) && _clientService.TryGetUser(_clientService.Options.MyId, out Td.Api.User self))
                {
                    Add(self);
                    totalCount++;
                }

                var response = await _clientService.SendAsync(new SearchChatMembers(_chatId, _query, 20, new ChatMembersFilterMention(_topicId)));
                if (response is ChatMembers members)
                {
                    foreach (var member in members.Members)
                    {
                        if (_clientService.TryGetUser(member.MemberId, out Td.Api.User user))
                        {
                            if (user.Id == _clientService.Options.MyId || userIds.Contains(user.Id))
                            {
                                continue;
                            }

                            Add(user);
                            totalCount++;
                        }
                    }
                }
            }

            return new IncrementalLoadResult(totalCount, false);
        }

        public string Query => _query;

        public Orientation Orientation => Orientation.Vertical;

        public bool InsertOnKeyDown => true;
    }

    public partial class EmojiCollection : RangeObservableCollection<object>, IAutocompleteCollection, ISupportIncrementalLoading
    {
        private readonly IClientService _clientService;
        private readonly RecentEmojiSettings _recent;
        private readonly string _query;
        private readonly string _inputLanguage;
        private readonly long _chatId;
        private readonly bool _customEmoji;

        private bool _hasMore = true;

        private string _emoji;

        public EmojiCollection(IClientService clientService, RecentEmojiSettings recent, string query, long chatId, bool customEmoji = true)
        {
            _clientService = clientService;
            _recent = recent;
            _query = query.Replace('_', ' ');
            _inputLanguage = NativeUtils.GetKeyboardCulture();
            _chatId = chatId;
            _customEmoji = customEmoji;
        }

        public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        {
            return IncrementalLoading.Run(async token =>
            {
                count = 0;

                if (_emoji == null)
                {
                    var response = await _clientService.SendAsync(new SearchEmojis(_query, new[] { _inputLanguage }));
                    if (response is EmojiKeywords emojis)
                    {
                        var results = new List<string>();
                        var recent = new Dictionary<int, string>();

                        var distinct = emojis.EmojiKeywordsValue
                            .DistinctBy(x => x.Emoji)
                            .Select(x => x.Emoji);

                        foreach (var emoji in distinct)
                        {
                            var index = _recent.Items.IndexOf(emoji);
                            if (index >= 0)
                            {
                                recent[index] = emoji;
                            }
                            else
                            {
                                results.Add(emoji);
                            }
                        }

                        foreach (var emoji in recent.OrderByDescending(x => x.Key))
                        {
                            results.Insert(0, emoji.Value);
                        }

                        _emoji = string.Join(" ", results);

                        foreach (var emoji in results)
                        {
                            Add(new EmojiData(emoji));
                            count++;
                        }

                        return new LoadMoreItemsResult { Count = count };
                    }
                }

                if (_customEmoji && _emoji?.Length > 0)
                {
                    var response = await _clientService.SendAsync(new GetStickers(new StickerTypeCustomEmoji(), _emoji, 50, _chatId));
                    if (response is Stickers stickers)
                    {
                        foreach (var sticker in stickers.StickersValue)
                        {
                            Add(sticker);
                            count++;
                        }
                    }
                }

                _hasMore = false;
                return new LoadMoreItemsResult { Count = count };
            });
        }

        public bool HasMoreItems => _hasMore;

        public string Query => _query;

        public Orientation Orientation => Orientation.Horizontal;

        public bool InsertOnKeyDown => true;
    }

    public partial class SearchHashtagsCollection : RangeObservableCollection<object>, IAutocompleteCollection, ISupportIncrementalLoading
    {
        private readonly IClientService _clientService;
        private readonly string _query;

        private bool _hasMore = true;

        public SearchHashtagsCollection(IClientService clientService, string query)
        {
            _clientService = clientService;
            _query = query;
        }

        public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        {
            return IncrementalLoading.Run(async token =>
            {
                count = 0;
                _hasMore = false;

                var response = await _clientService.SendAsync(new SearchHashtags(_query, 20));
                if (response is Hashtags hashtags)
                {
                    foreach (var value in hashtags.HashtagsValue)
                    {
                        Add("#" + value);
                        count++;
                    }
                }

                return new LoadMoreItemsResult
                {
                    Count = count
                };
            });
        }

        public bool HasMoreItems => _hasMore;

        public string Query => _query;

        public Orientation Orientation => Orientation.Vertical;

        public bool InsertOnKeyDown => true;
    }

    public interface IAutocompleteCollection : ICollection, IEnumerable<object>
    {
        public string Query { get; }

        public Orientation Orientation { get; }

        public bool InsertOnKeyDown { get; }
    }

    public partial class AutocompleteList : List<object>, IAutocompleteCollection
    {
        public string Query { get; }

        public Orientation Orientation { get; set; } = Orientation.Vertical;

        public bool InsertOnKeyDown { get; } = true;

        public AutocompleteList(string query, IEnumerable<object> collection)
            : base(collection)
        {
            Query = query;
        }
    }

    public partial class AutocompleteDiffHandler : IDiffHandler<object>
    {
        public bool CompareItems(object oldItem, object newItem)
        {
            if (oldItem is EmojiData oldEmoji && newItem is EmojiData newEmoji)
            {
                return oldEmoji.Value == newEmoji.Value;
            }
            else if (oldItem is Sticker oldSticker && newItem is Sticker newSticker)
            {
                return oldSticker.Id == newSticker.Id && oldSticker.SetId == newSticker.SetId;
            }
            else if (oldItem is User oldUser && newItem is User newUser)
            {
                return oldUser.Id == newUser.Id;
            }

            return false;
        }

        public void UpdateItem(object oldItem, object newItem)
        {

        }
    }

    public partial class AutocompleteCollection : DiffObservableCollection<object>, ISupportIncrementalLoading, IAutocompleteCollection
    {
        private CancellationTokenSource _cancellation;

        private IAutocompleteCollection _source;
        private ISupportIncrementalLoading _incrementalSource;

        private bool _initialized;
        private bool _loading;

        public AutocompleteCollection(IAutocompleteCollection collection)
            : base(collection, new AutocompleteDiffHandler())
        {
            _source = collection;
            _incrementalSource = collection as ISupportIncrementalLoading;
            _initialized = collection is not ISupportIncrementalLoading;
        }

        public IAutocompleteCollection Source => _source;

        public CancellationTokenSource Cancel()
        {
            _cancellation?.Cancel();
            _cancellation = new();
            return _cancellation;
        }

        public void Update(IAutocompleteCollection source)
        {
            UpdateImpl(source, false);
        }

        private async void UpdateImpl(IAutocompleteCollection source, bool reentrancy)
        {
            if (source is ISupportIncrementalLoading incremental && incremental.HasMoreItems)
            {
                _source = source;
                _incrementalSource = incremental;

                if (_initialized)
                {
                    _loading = true;

                    var token = Cancel();

                    await incremental.LoadMoreItemsAsync(0);

                    if (token.IsCancellationRequested)
                    {
                        _loading = false;
                        return;
                    }

                    // Same rule as SearchCollection: computing this off-thread raced the two
                    // enumerations, and the positions it reports only hold while nothing else
                    // touches this collection.
                    ReplaceDiff(source);
                    UpdateEmpty();

                    _loading = false;

                    // I'm not sure in what condition this can happen, but it happens
                    if (Count < 1 && incremental.HasMoreItems && !reentrancy)
                    {
                        UpdateImpl(source, true);
                    }
                }
            }
            else
            {
                _source = source;
                _incrementalSource = null;

                if (_initialized)
                {
                    _loading = true;

                    // Same rule as SearchCollection: computing this off-thread raced the two
                    // enumerations, and the positions it reports only hold while nothing else
                    // touches this collection.
                    ReplaceDiff(source);
                    UpdateEmpty();

                    _loading = false;
                }
            }
        }

        public async void Replace(IAutocompleteCollection source)
        {
            if (source is ISupportIncrementalLoading incremental)
            {
                _source = source;
                _incrementalSource = incremental;

                if (_initialized)
                {
                    _loading = true;

                    // Same rule as SearchCollection: computing this off-thread raced the two
                    // enumerations, and the positions it reports only hold while nothing else
                    // touches this collection.
                    ReplaceDiff(source);
                    UpdateEmpty();

                    _loading = false;
                }
            }
        }

        public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        {
            return IncrementalLoading.Run(async _ =>
            {
                if (_loading || _incrementalSource == null || !_incrementalSource.HasMoreItems)
                {
                    return new LoadMoreItemsResult
                    {
                        Count = 0
                    };
                }

                _loading = true;

                var token = Cancel();
                var result = await _incrementalSource?.LoadMoreItemsAsync(count);

                if (result.Count > 0 && !token.IsCancellationRequested)
                {
                    ReplaceDiff(_source);
                    UpdateEmpty();
                }

                _initialized = true;
                _loading = false;

                return result;
            });
        }

        public bool HasMoreItems
        {
            get
            {
                if (_incrementalSource != null)
                {
                    return _incrementalSource.HasMoreItems;
                }

                _initialized = true;
                return false;
            }
        }

        private bool _isEmpty = true;
        public bool IsEmpty
        {
            get => _isEmpty;
            private set
            {
                if (_isEmpty != value)
                {
                    _isEmpty = value;
                    OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsEmpty)));
                }
            }
        }

        public string Query => _source.Query;

        public Orientation Orientation => _source.Orientation;

        public bool InsertOnKeyDown => _source.InsertOnKeyDown;

        private void UpdateEmpty()
        {
            IsEmpty = Count == 0;
        }
    }
}
