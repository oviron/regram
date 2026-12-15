//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Td.Api;
using Telegram.Views.Monetization.Popups;
using Telegram.Views.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.News
{
    public enum NewsFeedTab
    {
        ForYou,
        Added
    }

    public partial class NewsViewModel : ViewModelBase, IHandle
    {
        private readonly IStorageService _storageService;

        // The newest post known to be read in Added, and the one still to be sent as read. Reading
        // goes as far as the list is scrolled and is sent once scrolling settles.
        private NewsfeedPosition _readPosition;
        private NewsfeedPosition _pendingRead;

        private DispatcherTimer _readTimer;

        // The query typed, and whether its results are what the list shows: they replace the tab
        // only once the first search is sent, and the tab comes back as soon as the field is empty.
        private string _query = string.Empty;
        private bool _searching;

        private DispatcherTimer _searchTimer;

        // For you, coming back after this long, offers to start over, and after the longer one
        // starts over at once. Counted from when it was left, not from when its rows were loaded.
        private static readonly TimeSpan OfferNewPostsAfter = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan ReloadAfter = TimeSpan.FromHours(1);

        private DateTime _forYouLeft;

        public NewsViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IStorageService storageService)
            : base(clientService, settingsService, aggregator)
        {
            _storageService = storageService;

            ForYou = new NewsForYouCollection(clientService);
            ForYou.InterestsChanged += OnForYouInterestsChanged;
            ForYou.Restarted += OnForYouRestarted;
            Added = new NewsAddedCollection(clientService, 0);
            Added.ReadPositionLoaded += OnReadPositionLoaded;
            Added.Restarted += OnAddedRestarted;

            ForYouAds = new NewsSponsoredQueue(clientService, true);
            ForYouAds.Loaded += OnAdsLoaded;
            AddedAds = new NewsSponsoredQueue(clientService, false);
            AddedAds.Loaded += OnAdsLoaded;
            Search = new NewsSearchCollection(clientService);

            Reads = new NewsReadTracker(clientService);
        }

        public IStorageService StorageService => _storageService;

        public NewsForYouCollection ForYou { get; }

        public NewsAddedCollection Added { get; }

        public NewsSearchCollection Search { get; }

        public NewsFeedCollection Items => _searching ? Search : _selectedTab == NewsFeedTab.Added ? Added : ForYou;

        public bool IsSearching => _searching;

        public NewsReadTracker Reads { get; }

        /// <summary>
        /// Raised with a row whose counters changed, for the list to refresh it in place.
        /// </summary>
        public event EventHandler<NewsFeedEntry> InteractionInfoChanged;

        private NewsFeedTab _selectedTab;
        public NewsFeedTab SelectedTab
        {
            get => _selectedTab;
            set
            {
                if (_selectedTab != value)
                {
                    if (_selectedTab == NewsFeedTab.Added)
                    {
                        SendRead();
                    }
                    else
                    {
                        _forYouLeft = DateTime.UtcNow;
                    }

                    _selectedTab = value;

                    ShowTab();

                    RaisePropertyChanged();
                    RaisePropertyChanged(nameof(Items));
                }
            }
        }

        public NewsLayout Layout
        {
            get => Settings.News.Layout;
            set
            {
                if (Settings.News.Layout != value)
                {
                    Settings.News.Layout = value;
                    RaisePropertyChanged();
                }
            }
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            // A feed TDLib had no ads for is asked again each time it is opened.
            ForYouAds.NewSession();
            AddedAds.NewSession();

            if (!_interestsRequested)
            {
                _interestsRequested = true;
                LoadInterests();
            }

            // The page is cached, so coming back, or opening News again, finds the lists as they
            // were left.
            ShowTab();

            if (_timed is { Media: false, Seen: true })
            {
                EndTimed();
            }

            return Task.CompletedTask;
        }

        // Not the base, which unsubscribes: the page stays cached while a post is open, and what
        // happens meanwhile, a channel joined from it above all, must reach the lists. The aggregator
        // holds subscribers weakly, so this ends with the page leaving the cache.
        public override void NavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            OnNavigatedFrom(suspensionState, suspending);
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            SendRead();

            if (_selectedTab == NewsFeedTab.ForYou)
            {
                _forYouLeft = DateTime.UtcNow;
            }

            // A link or an Instant View opened inside the app replaces this page.
            if (_timed is { Media: false })
            {
                _timed.Seen = true;
            }
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateNewMessage>(this, Handle)
                .Subscribe<UpdateDeleteMessages>(Handle)
                .Subscribe<UpdateMessageContent>(Handle)
                .Subscribe<UpdateMessageInteractionInfo>(Handle)
                .Subscribe<UpdateNewsfeedReadPosition>(Handle)
                .Subscribe<UpdateSupergroupIsMember>(Handle);
        }

        public string Query
        {
            get => _query;
            set
            {
                var query = value?.Trim() ?? string.Empty;
                if (query == _query)
                {
                    return;
                }

                _query = query;
                _searchTimer?.Stop();

                if (query.Length == 0)
                {
                    if (_searching)
                    {
                        _searching = false;
                        RaisePropertyChanged(nameof(Items));
                    }

                    Search.Search(null);
                    return;
                }

                if (_searchTimer == null)
                {
                    _searchTimer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(500)
                    };

                    _searchTimer.Tick += OnSearchTimerTick;
                }

                _searchTimer.Start();
            }
        }

        private void OnSearchTimerTick(object sender, object e)
        {
            _searchTimer.Stop();
            Search.Search(_query);

            if (!_searching)
            {
                _searching = true;
                RaisePropertyChanged(nameof(Items));
            }
        }

        public void Reload()
        {
            if (_searching)
            {
                Search.Search(_query);
            }
            else if (_selectedTab == NewsFeedTab.ForYou)
            {
                ForYou.Reload(true);
                LoadInterests();
            }
            else
            {
                Added.Restart();
            }
        }

        // Added gets what is new on top. For you is kept, offered to start over or started over,
        // by how long ago it was left.
        private void ShowTab()
        {
            if (_selectedTab == NewsFeedTab.Added)
            {
                _ = Added.RefreshTopAsync();
                return;
            }

            var left = _forYouLeft;
            _forYouLeft = default;

            if (left == default || ForYou.Count == 0)
            {
                return;
            }

            var away = DateTime.UtcNow - left;
            if (away >= ReloadAfter)
            {
                ForYou.Reload(false);
            }
            else if (away >= OfferNewPostsAfter)
            {
                ForYou.HasNewPosts = true;
            }
        }

        #region Sponsored

        public NewsSponsoredQueue ForYouAds { get; }

        public NewsSponsoredQueue AddedAds { get; }

        /// <summary>
        /// Raised when a feed's ads arrive, for the list to place them.
        /// </summary>
        public event EventHandler AdsLoaded;

        /// <summary>
        /// The ads of the list: none for a search.
        /// </summary>
        public NewsSponsoredQueue GetAds(NewsFeedCollection items)
        {
            if (items == ForYou)
            {
                return ForYouAds;
            }
            else if (items == Added)
            {
                return AddedAds;
            }

            return null;
        }

        private void OnAdsLoaded(object sender, EventArgs e)
        {
            AdsLoaded?.Invoke(this, EventArgs.Empty);
        }

        // The ads placed go with the posts they stood among; the waiting ones stay.
        private void OnForYouRestarted(object sender, EventArgs e)
        {
            ForYouAds.ClearPlacements();
        }

        private void OnAddedRestarted(object sender, EventArgs e)
        {
            AddedAds.ClearPlacements();
        }

        public void ViewAd(NewsFeedEntry entry)
        {
            if (entry.IsViewed)
            {
                return;
            }

            entry.IsViewed = true;
            ClientService.Send(new ViewNewsfeedSponsoredMessage(entry.Sponsored.MessageId));
        }

        public void OpenAd(NewsFeedEntry entry, bool media)
        {
            var url = entry.Sponsored.Sponsor.Url;
            if (string.IsNullOrEmpty(url))
            {
                return;
            }

            ClientService.Send(new ClickNewsfeedSponsoredMessage(entry.Sponsored.MessageId, media, false));
            MessageHelper.OpenUrl(ClientService, NavigationService, url);
        }

        public void OpenAd(NewsFeedEntry entry)
        {
            OpenAd(entry, false);
        }

        // Its place still counts towards the next ad's distance.
        public void HideAd(NewsFeedEntry entry)
        {
            entry.IsViewed = true;

            ForYou.Remove(entry);
            Added.Remove(entry);
        }

        public void ReportAd(NewsFeedEntry entry)
        {
            ShowPopup(new ReportAdsPopup(this, option => new ReportNewsfeedSponsoredMessage(entry.Sponsored.MessageId, option), () => HideAd(entry), null));
        }

        public void CopyAd(NewsFeedEntry entry)
        {
            var text = entry.Sponsored.Content.GetCaption();
            if (text != null && text.Text.Length > 0)
            {
                MessageHelper.CopyText(XamlRoot, text.Text);
            }
        }

        public void CopyAdInfo(string text)
        {
            MessageHelper.CopyText(XamlRoot, text);
        }

        /// <summary>
        /// Forgets how tall the rows were, as the other layout has them at other heights.
        /// </summary>
        public void ResetHeights()
        {
            foreach (var entry in ForYou)
            {
                entry.Height = 0;
            }

            foreach (var entry in Added)
            {
                entry.Height = 0;
            }
        }

        public void ShowAboutAds()
        {
            ShowPopup(new AboutAdsPopup());
        }

        #endregion

        #region Interests

        // The categories to pick from, the ones picked and the ones last saved: Save is offered
        // while the two sets differ.
        private IReadOnlyList<NewsfeedInterestCategory> _interestCategories = Array.Empty<NewsfeedInterestCategory>();
        private readonly HashSet<int> _selectedInterests = new();
        private readonly HashSet<int> _savedInterests = new();

        private bool _interestsRequested;
        private bool _loadingInterests;
        private bool _savingInterests;
        private bool _interestsFailed;

        /// <summary>
        /// Raised when the categories load or fail, the choice changes, a save starts or ends, or
        /// the interests block comes or goes.
        /// </summary>
        public event EventHandler InterestsChanged;

        public IReadOnlyList<NewsfeedInterestCategory> InterestCategories => _interestCategories;

        public bool HasInterestsFailed => _interestsFailed;

        public bool IsSavingInterests => _savingInterests;

        public int SelectedInterestCount => _selectedInterests.Count;

        public bool IsInterestSelected(int id)
        {
            return _selectedInterests.Contains(id);
        }

        public bool CanSaveInterests => !_searching && _selectedTab == NewsFeedTab.ForYou && (_savingInterests || ForYou.HasInterests && _interestCategories.Count > 0 && _selectedInterests.Count > 0 && !_selectedInterests.SetEquals(_savedInterests));

        public async void LoadInterests()
        {
            if (_loadingInterests)
            {
                return;
            }

            _loadingInterests = true;
            _interestsFailed = false;

            var response = await ClientService.SendAsync(new GetNewsfeedInterestCategories());

            _loadingInterests = false;

            if (response is NewsfeedInterestCategories categories)
            {
                _interestCategories = categories.Categories;

                // Loading again keeps a choice that is not saved yet, or is being saved.
                if (!_savingInterests && _selectedInterests.SetEquals(_savedInterests))
                {
                    _selectedInterests.Clear();
                    _savedInterests.Clear();

                    foreach (var id in categories.SelectedCategoryIds)
                    {
                        _selectedInterests.Add(id);
                        _savedInterests.Add(id);
                    }
                }
            }
            else
            {
                _interestsFailed = true;
            }

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ToggleInterest(int id)
        {
            if (_savingInterests)
            {
                return;
            }

            if (!_selectedInterests.Remove(id))
            {
                _selectedInterests.Add(id);
            }

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        public async void SaveInterests()
        {
            if (_savingInterests || _selectedInterests.Count == 0 || _selectedInterests.SetEquals(_savedInterests))
            {
                return;
            }

            _savingInterests = true;
            InterestsChanged?.Invoke(this, EventArgs.Empty);

            var ids = new int[_selectedInterests.Count];
            _selectedInterests.CopyTo(ids);

            var response = await ClientService.SendAsync(new SetNewsfeedInterestCategories(ids));

            _savingInterests = false;

            if (response is Ok)
            {
                _savedInterests.Clear();
                _savedInterests.UnionWith(ids);

                ForYou.RemoveInterests();
                ShowToast(Strings.NewsInterestsSaved, ToastPopupIcon.Success);
            }
            else
            {
                ShowToast(Strings.NewsInterestsError, ToastPopupIcon.Error);
            }

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnForYouInterestsChanged(object sender, EventArgs e)
        {
            // A feed that comes back without the block drops a choice that was not saved.
            if (!ForYou.HasInterests && !_savingInterests)
            {
                _selectedInterests.Clear();
                _selectedInterests.UnionWith(_savedInterests);
            }

            InterestsChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region Read position

        private void OnReadPositionLoaded(object sender, NewsFeedEntry entry)
        {
            var position = entry.NewestPosition;
            if (_readPosition == null || NewsFeedEntry.Compare(position, _readPosition) < 0)
            {
                _readPosition = position;
            }
        }

        /// <summary>
        /// Called with the top visible row of Added on every view change: a row newer than the read
        /// position moves it there.
        /// </summary>
        public void SetTopEntry(NewsFeedEntry entry)
        {
            if (entry.IsSponsored)
            {
                return;
            }

            var position = entry.NewestPosition;
            if (_readPosition != null && NewsFeedEntry.Compare(position, _readPosition) >= 0)
            {
                return;
            }

            _readPosition = position;
            _pendingRead = position;

            if (_readTimer == null)
            {
                _readTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(500)
                };

                _readTimer.Tick += OnReadTimerTick;
            }

            _readTimer.Stop();
            _readTimer.Start();
        }

        /// <summary>
        /// The rows of Added above <paramref name="firstVisible"/> that are newer than the read
        /// position. The list is newest first, so they are a prefix of it.
        /// </summary>
        public int CountUnseen(int firstVisible)
        {
            if (_readPosition == null)
            {
                return 0;
            }

            var count = Math.Min(firstVisible, Added.Count);
            var unseen = 0;

            // Ads have no position, and are not posts to count.
            for (int i = 0; i < count; i++)
            {
                var entry = Added[i];
                if (entry.IsSponsored)
                {
                    continue;
                }
                else if (NewsFeedEntry.Compare(entry.NewestPosition, _readPosition) >= 0)
                {
                    break;
                }

                unseen++;
            }

            return unseen;
        }

        private void OnReadTimerTick(object sender, object e)
        {
            SendRead();
        }

        private void SendRead()
        {
            _readTimer?.Stop();

            if (_pendingRead != null)
            {
                ClientService.Send(new ReadNewsfeed(Added.ChatFolderId, _pendingRead));
                _pendingRead = null;
            }
        }

        #endregion

        #region Updates

        public void Handle(UpdateNewsfeedReadPosition update)
        {
            if (update.ChatFolderId != Added.ChatFolderId || update.ReadPosition == null)
            {
                return;
            }

            BeginOnUIThread(() =>
            {
                if (_readPosition == null || NewsFeedEntry.Compare(update.ReadPosition, _readPosition) < 0)
                {
                    _readPosition = update.ReadPosition;
                }
            });
        }

        public void Handle(UpdateNewMessage update)
        {
            var message = update.Message;
            if (message.SchedulingState != null || message.SendingState != null || !IsJoinedChannel(message.ChatId))
            {
                return;
            }

            BeginOnUIThread(() => Added.InsertNew(message));
        }

        public void Handle(UpdateDeleteMessages update)
        {
            if (update.FromCache || !update.IsPermanent || !IsChannel(update.ChatId))
            {
                return;
            }

            var messageIds = new HashSet<long>(update.MessageIds);

            BeginOnUIThread(() =>
            {
                ForYou.Delete(update.ChatId, messageIds);
                Added.Delete(update.ChatId, messageIds);
                Search.Delete(update.ChatId, messageIds);
            });
        }

        public void Handle(UpdateMessageContent update)
        {
            if (!IsChannel(update.ChatId))
            {
                return;
            }

            BeginOnUIThread(() =>
            {
                ForYou.UpdateContent(update.ChatId, update.MessageId, update.NewContent);
                Added.UpdateContent(update.ChatId, update.MessageId, update.NewContent);
                Search.UpdateContent(update.ChatId, update.MessageId, update.NewContent);
            });
        }

        public void Handle(UpdateMessageInteractionInfo update)
        {
            if (!IsChannel(update.ChatId))
            {
                return;
            }

            BeginOnUIThread(() =>
            {
                var forYou = ForYou.UpdateInteractionInfo(update.ChatId, update.MessageId, update.InteractionInfo);
                if (forYou != null)
                {
                    InteractionInfoChanged?.Invoke(this, forYou);
                }

                var added = Added.UpdateInteractionInfo(update.ChatId, update.MessageId, update.InteractionInfo);
                if (added != null)
                {
                    InteractionInfoChanged?.Invoke(this, added);
                }

                var search = Search.UpdateInteractionInfo(update.ChatId, update.MessageId, update.InteractionInfo);
                if (search != null)
                {
                    InteractionInfoChanged?.Invoke(this, search);
                }
            });
        }

        public void Handle(UpdateSupergroupIsMember update)
        {
            if (!ClientService.TryGetSupergroup(update.SupergroupId, out Supergroup supergroup) || !supergroup.IsChannel)
            {
                return;
            }

            BeginOnUIThread(() =>
            {
                // Left: its posts go. Joined: they belong all through the feed, not only on top.
                if (update.IsMember)
                {
                    if (Added.Count > 0)
                    {
                        Added.Restart();
                    }
                }
                else
                {
                    Added.RemoveSupergroup(update.SupergroupId);
                }
            });
        }

        private bool IsChannel(long chatId)
        {
            return ClientService.TryGetChat(chatId, out Chat chat)
                && chat.Type is ChatTypeSupergroup { IsChannel: true };
        }

        private bool IsJoinedChannel(long chatId)
        {
            return ClientService.TryGetChat(chatId, out Chat chat)
                && chat.Type is ChatTypeSupergroup { IsChannel: true }
                && ClientService.TryGetSupergroup(chat, out Supergroup supergroup)
                && supergroup.IsMember();
        }

        #endregion

        public void Open(NewsFeedEntry entry)
        {
            var message = entry.Message;

            SendEvent(entry, message.ChatId, message.Id, new NewsfeedActionOpenMessage());

            NavigationService.NavigateToChat(message.ChatId, message: message.Id, state: new NavigationState
            {
                // Read by the chat's footer: joining from there adds the channel to News.
                { "from_news", true },
                { "preview", entry.Messages }
            });
        }

        public void SendEvent(NewsFeedEntry entry, long chatId, long messageId, NewsfeedAction action)
        {
            EndTimed();
            SendEvent(entry, chatId, messageId, action, 0);
        }

        private void SendEvent(NewsFeedEntry entry, long chatId, long messageId, NewsfeedAction action, int duration)
        {
            ClientService.Send(new SendNewsfeedEvent(chatId, messageId, action, duration, new MessageSourceNewsfeed(), entry.Recommendation));
        }

        #region Item actions

        public void MarkInteresting(NewsFeedEntry entry)
        {
            SetInterest(entry, true);
        }

        public void MarkNotInterested(NewsFeedEntry entry)
        {
            SetInterest(entry, false);
        }

        // An album is judged under its lowest message. Not interested takes the post out of the
        // recommendations at once, and there is no undo: the server has been told.
        private async void SetInterest(NewsFeedEntry entry, bool interesting)
        {
            var messages = entry.Messages;
            var first = messages[0];

            EndTimed();

            if (interesting)
            {
                ClientService.Send(new SetNewsfeedMessageInterest(first.ChatId, first.Id, true));
                ShowToast(Strings.NewsInterestingDone, ToastPopupIcon.ThumbUp);
                return;
            }

            var messageIds = new HashSet<long>();

            for (int i = 0; i < messages.Count; i++)
            {
                messageIds.Add(messages[i].Id);
            }

            ForYou.Delete(first.ChatId, messageIds);
            Search.Delete(first.ChatId, messageIds);

            ShowToast(Strings.NewsNotInterestedDone, ToastPopupIcon.ThumbDown);

            // The rows loaded below the screen were picked without it, so once the server has it
            // they go. A list started over meanwhile already has it.
            var generation = ForYou.Generation;
            var response = await ClientService.SendAsync(new SetNewsfeedMessageInterest(first.ChatId, first.Id, false));

            if (response is Ok && generation == ForYou.Generation)
            {
                ForYou.DropUnseen(ForYouAds);
            }
        }

        // A forward is the server's to see, so sharing reports nothing.
        public async void Share(NewsFeedEntry entry)
        {
            var messages = entry.Messages;
            var messageIds = new MessageId[messages.Count];

            for (int i = 0; i < messages.Count; i++)
            {
                messageIds[i] = new MessageId(messages[i]);
            }

            var properties = await ClientService.GetMessagePropertiesAsync(messageIds);
            var messagesToShare = new List<MessageToShare>(messages.Count);

            for (int i = 0; i < messages.Count; i++)
            {
                if (properties.TryGetValue(messageIds[i], out MessageProperties property) && property.CanBeForwarded)
                {
                    messagesToShare.Add(new MessageToShare(messages[i], property));
                }
            }

            if (messagesToShare.Count > 0)
            {
                ShowPopup(new ChooseChatsPopup(), new ChooseChatsConfigurationShareMessages(messagesToShare));
            }
        }

        public async void CopyLink(NewsFeedEntry entry)
        {
            var message = entry.Message;

            var response = await ClientService.SendAsync(new GetMessageLink(message.ChatId, message.Id, 0, 0, string.Empty, entry.Item is NewsfeedItemMessageAlbum, false));
            if (response is MessageLink link)
            {
                SendEvent(entry, message.ChatId, message.Id, new NewsfeedActionCopyMessageLink());
                MessageHelper.CopyLink(XamlRoot, link.Link, link.IsPublic);
            }
        }

        #endregion

        #region Timed actions

        // An action that takes the user away is reported once they are back, with how long they
        // were gone: a link or an Instant View until News is in front again, a picture or a video
        // until its viewer closes. One is pending at a time, and any other action ends it first.
        private sealed class TimedAction
        {
            public NewsFeedEntry Entry;
            public long ChatId;
            public long MessageId;
            public NewsfeedAction Action;
            public string Url;
            public long Started;
            public bool Media;

            // Something covered News since: only then is the time how long the user was away.
            public bool Seen;
        }

        private const long TimedHoldMs = 3_600_000;
        private const long TimedRepeatMs = 1000;

        private TimedAction _timed;
        private WindowContext _timedWindow;

        /// <summary>
        /// Starts timing an action. Media is timed from its viewer opening, so it is seen from the
        /// start and ends through <see cref="EndTimed(NewsfeedAction)"/> as the viewer closes.
        /// </summary>
        public void BeginTimed(NewsFeedEntry entry, long chatId, long messageId, NewsfeedAction action, bool media, string url = null)
        {
            // A double click on a link is one action.
            if (url != null && _timed != null && _timed.Url == url && Elapsed(_timed) < TimedRepeatMs)
            {
                return;
            }

            EndTimed();

            _timed = new TimedAction
            {
                Entry = entry,
                ChatId = chatId,
                MessageId = messageId,
                Action = action,
                Url = url,
                Started = Stopwatch.GetTimestamp(),
                Media = media,
                Seen = media
            };

            if (!media && NavigationService?.Window is WindowContext window)
            {
                _timedWindow = window;
                _timedWindow.Activated += OnTimedWindowActivated;
            }
        }

        /// <summary>
        /// Ends the pending action only if it is still this one, by identity: another may have
        /// replaced it while the viewer was open.
        /// </summary>
        public void EndTimed(NewsfeedAction action)
        {
            if (_timed != null && _timed.Action == action)
            {
                EndTimed();
            }
        }

        /// <summary>
        /// The user clicked on the page. An action that never took them away, a link whose
        /// confirmation was dismissed for one, ends untimed.
        /// </summary>
        public void EndTimedOnInput()
        {
            if (_timed != null && !_timed.Media && Elapsed(_timed) >= TimedRepeatMs)
            {
                EndTimed();
            }
        }

        private void OnTimedWindowActivated(object sender, WindowActivatedEventArgs e)
        {
            if (_timed == null || _timed.Media)
            {
                return;
            }

            if (!e.IsActive)
            {
                _timed.Seen = true;
            }
            else if (_timed.Seen)
            {
                EndTimed();
            }
        }

        private void EndTimed()
        {
            var timed = _timed;
            if (timed == null)
            {
                return;
            }

            _timed = null;

            if (_timedWindow != null)
            {
                _timedWindow.Activated -= OnTimedWindowActivated;
                _timedWindow = null;
            }

            var duration = timed.Seen
                ? (int)Math.Min(Elapsed(timed), TimedHoldMs)
                : 0;

            SendEvent(timed.Entry, timed.ChatId, timed.MessageId, timed.Action, duration);
        }

        private static long Elapsed(TimedAction timed)
        {
            return (Stopwatch.GetTimestamp() - timed.Started) * 1000 / Stopwatch.Frequency;
        }

        #endregion

        /// <summary>
        /// The message an expanded row renders, built the first time the entry is shown expanded and
        /// kept with it. An album becomes one <see cref="MessageAlbum"/> holding its messages, as in
        /// chat history.
        /// </summary>
        public MessageViewModel GetMessage(NewsFeedEntry entry)
        {
            if (entry.ViewModel != null)
            {
                return entry.ViewModel;
            }

            var chat = ClientService.GetChat(entry.Message.ChatId);

            // Held by the entry: a message keeps its delegate only through a weak reference.
            var delegato = new NewsMessageDelegate(this, entry, chat);

            MessageViewModel message;

            if (entry.Item is NewsfeedItemMessageAlbum album)
            {
                var first = album.Messages[0];
                var content = new MessageAlbum(first.Content is MessagePhoto or MessageVideo);

                message = new MessageViewModel(ClientService, delegato, chat, null, null, new Message
                {
                    ChatId = first.ChatId,
                    Content = content,
                    Date = first.Date,
                    SenderId = first.SenderId,
                    ForwardInfo = first.ForwardInfo
                });

                foreach (var child in album.Messages)
                {
                    content.Messages.Add(new MessageViewModel(ClientService, delegato, chat, null, null, child, true));
                }

                content.Invalidate();
                message.UpdateAlbum(content.Messages[0]);
            }
            else
            {
                message = new MessageViewModel(ClientService, delegato, chat, null, null, entry.Message, true);
            }

            entry.Delegate = delegato;
            entry.ViewModel = message;

            return message;
        }
    }
}
