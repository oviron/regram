//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls.Cells;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Streams;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Telegram.Views;
using Telegram.Views.Popups;
using Telegram.Views.Settings;
using Windows.UI.Composition;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Controls
{
    /// <summary>
    /// The tips shown in the detail pane while no chat is open: one card at a time, stepped through
    /// with the buttons under it, each carrying the setting it talks about. Nothing here is a tab
    /// stop, the button that toggles the tips included: they are in the way of screen reader users.
    /// </summary>
    public sealed partial class LandingTips : UserControl
    {
        private enum ChatsFilter
        {
            Popular,
            Searched,
            Closed
        }

        // Two rows of four.
        private const int ChatsLimit = 8;
        private const int StickerSetsLimit = 3;

        // How far a card that is not showing sits to the side.
        private const float Slide = 50;

        private static readonly TimeSpan StepDuration = TimeSpan.FromMilliseconds(300);

        private readonly Grid[] _cards;
        private readonly TextBlock[] _titles;
        private int _index;

        private INavigationService _navigationService;
        private IClientService _clientService;
        private IShortcutsService _shortcutsService;

        private SettingsAppearanceViewModel _appearance;
        private bool _syncingTheme;

        private ChatsFilter _chatsFilter;
        private IList<Chat> _popular = Array.Empty<Chat>();
        private IList<Chat> _searched = Array.Empty<Chat>();
        private IList<Chat> _closed = Array.Empty<Chat>();

        private bool _isActive;

        public LandingTips()
        {
            InitializeComponent();

            _cards = new[] { AppearanceCard, StickersCard, ChatsCard };
            _titles = new[] { AppearanceTitle, StickersTitle, ChatsTitle };

            var index = AppSettings.LandingTipsIndex;
            _index = index >= 0 && index < _cards.Length ? index : 0;

            for (int i = 0; i < _cards.Length; i++)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(_cards[i], true);
                _cards[i].Visibility = i == _index ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public void Initialize(INavigationService navigationService)
        {
            _navigationService = navigationService;
            _clientService = navigationService.Session.Resolve<IClientService>();
            _shortcutsService = navigationService.Session.Resolve<IShortcutsService>();

            CreateLink(AppearanceInfo, Strings.LandingTipsAppearanceInfo).Click += AppearanceInfo_Click;
            CreateLink(StickersInfo, Strings.LandingTipsStickersInfo).Click += StickersInfo_Click;

            UpdateThemeOptions();
            UpdateSuggestOptions();
            UpdateChatsInfo();
        }

        public Task LoadAsync()
        {
            return Task.WhenAll(LoadThemesAsync(), LoadStickerSetsAsync(), LoadChatsAsync());
        }

        /// <summary>
        /// Reads again what can have changed while a chat was open: the chats just closed, and
        /// settings changed somewhere else.
        /// </summary>
        public void Refresh()
        {
            UpdateThemeOptions();
            UpdateSuggestOptions();
            UpdateChatsInfo();

            _ = LoadChatsAsync();
        }

        /// <summary>
        /// Whether the tips are on screen: the stickers on the cards only play while they are.
        /// </summary>
        public void SetActive(bool active)
        {
            _isActive = active;
            UpdateStickersPlayback();
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            _appearance?.UpdateActualTheme(true);

            SyncSelectedTheme();
            UpdateThemeOptions();
        }

        #region Cards

        private void Previous_Click(object sender, RoutedEventArgs e)
        {
            Step(-1);
            Announce(sender as UIElement);
        }

        private void Next_Click(object sender, RoutedEventArgs e)
        {
            Step(1);
            Announce(sender as UIElement);
        }

        // Nothing else tells a screen reader that the card changed.
        private void Announce(UIElement source)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(source);
            peer?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                AutomationNotificationProcessing.MostRecent, _titles[_index].Text, "LandingTips");
        }

        // Cyclic: with three cards and two buttons, wrapping around beats dead ends. The card left
        // behind leaves toward the side it now waits on, and the one arriving comes from the other.
        private void Step(int direction)
        {
            var previous = _cards[_index];

            _index = (_index + direction + _cards.Length) % _cards.Length;
            AppSettings.LandingTipsIndex = _index;

            var next = _cards[_index];
            var appearing = next.Visibility == Visibility.Collapsed;

            next.Visibility = Visibility.Visible;
            next.IsHitTestVisible = true;
            previous.IsHitTestVisible = false;

            var previousVisual = ElementComposition.GetElementVisual(previous);
            var nextVisual = ElementComposition.GetElementVisual(next);

            if (appearing)
            {
                nextVisual.Opacity = 0;
                nextVisual.Properties.InsertVector3("Translation", new Vector3(Slide * direction, 0, 0));
            }

            var compositor = previousVisual.Compositor;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            previousVisual.StartAnimation("Opacity", CreateScalar(compositor, 0));
            previousVisual.StartAnimation("Translation.X", CreateScalar(compositor, -Slide * direction));

            nextVisual.StartAnimation("Opacity", CreateScalar(compositor, 1));
            nextVisual.StartAnimation("Translation.X", CreateScalar(compositor, 0));

            batch.End();
            batch.Completed += StepBatch_Completed;

            UpdateStickersPlayback();
        }

        private static ScalarKeyFrameAnimation CreateScalar(Compositor compositor, float value)
        {
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(1, value);
            animation.Duration = StepDuration;

            return animation;
        }

        // A card that is not showing is collapsed once it has faded: out of reach of a screen
        // reader, and its stickers out of the viewport.
        private void StepBatch_Completed(object sender, CompositionBatchCompletedEventArgs args)
        {
            if (sender is CompositionScopedBatch batch)
            {
                batch.Completed -= StepBatch_Completed;
            }

            for (int i = 0; i < _cards.Length; i++)
            {
                if (i != _index)
                {
                    _cards[i].Visibility = Visibility.Collapsed;
                }
            }
        }

        private static Hyperlink CreateLink(TextBlock block, string markdown)
        {
            var hyperlink = new Hyperlink
            {
                UnderlineStyle = UnderlineStyle.None,
                IsTabStop = false
            };

            block.Inlines.Clear();

            var start = markdown.IndexOf("**");
            var end = start < 0 ? -1 : markdown.IndexOf("**", start + 2);

            if (end < 0)
            {
                block.Inlines.Add(new Run { Text = markdown });
                return hyperlink;
            }

            hyperlink.Inlines.Add(new Run { Text = markdown.Substring(start + 2, end - start - 2) });

            block.Inlines.Add(new Run { Text = markdown.Substring(0, start) });
            block.Inlines.Add(hyperlink);
            block.Inlines.Add(new Run { Text = markdown.Substring(end + 2) });

            return hyperlink;
        }

        #endregion

        #region Appearance

        private async Task LoadThemesAsync()
        {
            _appearance = _navigationService.Session.Resolve<SettingsAppearanceViewModel>();
            _appearance.NavigationService = _navigationService;

            await _appearance.NavigatedToAsync(null, NavigationMode.New, new NavigationState());

            Themes.ItemsSource = _appearance.ChatThemes;
            SyncSelectedTheme();
        }

        private void SyncSelectedTheme()
        {
            if (_appearance == null)
            {
                return;
            }

            _syncingTheme = true;
            Themes.SelectedItem = _appearance.SelectedChatTheme;
            _syncingTheme = false;

            if (Themes.SelectedItem != null)
            {
                Themes.ScrollIntoView(Themes.SelectedItem);
            }
        }

        private void Themes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingTheme || _appearance == null)
            {
                return;
            }

            if (Themes.SelectedItem is ChatThemeViewModel theme)
            {
                _appearance.SelectedChatTheme = theme;
            }
        }

        private void Themes_ChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new MultipleListViewItem(sender);
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
            }

            args.IsContainerPrepared = true;
        }

        private void Themes_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not ChatThemeCell content)
            {
                return;
            }

            if (args.Item is ChatThemeViewModel theme)
            {
                content.Update(theme);
                AutomationProperties.SetName(args.ItemContainer, theme.ToName());
                args.Handled = true;
            }
        }

        // System wins outright; otherwise it is whatever the app is showing.
        private void UpdateThemeOptions()
        {
            var system = AppSettings.Appearance.NightMode == NightMode.System;
            var dark = NightModeService.Current.IsDarkTheme();

            ThemeSystem.IsChecked = system;
            ThemeDark.IsChecked = !system && dark;
            ThemeLight.IsChecked = !system && !dark;
        }

        private void ThemeSystem_Click(object sender, RoutedEventArgs e)
        {
            if (AppSettings.Appearance.NightMode != NightMode.System)
            {
                AppSettings.Appearance.ForceNightMode = false;
                AppSettings.Appearance.RequestedTheme = TelegramTheme.Light;
                AppSettings.Appearance.NightMode = NightMode.System;

                NightModeService.Current.Update();
            }

            UpdateThemeOptions();
        }

        private void ThemeDark_Click(object sender, RoutedEventArgs e)
        {
            Switch(TelegramTheme.Dark);
        }

        private void ThemeLight_Click(object sender, RoutedEventArgs e)
        {
            Switch(TelegramTheme.Light);
        }

        private void Switch(TelegramTheme requested)
        {
            var dark = NightModeService.Current.IsDarkTheme();
            var system = AppSettings.Appearance.NightMode == NightMode.System;

            if (system || dark != (requested == TelegramTheme.Dark))
            {
                NightModeService.Current.Switch(requested, XamlRoot);
            }

            UpdateThemeOptions();
        }

        private void AppearanceInfo_Click(Hyperlink sender, HyperlinkClickEventArgs args)
        {
            _navigationService?.Navigate(typeof(SettingsAppearancePage));
        }

        #endregion

        #region Stickers

        private async Task LoadStickerSetsAsync()
        {
            var response = await _clientService.SendAsync(new GetTrendingStickerSets(new StickerTypeRegular(), 0, StickerSetsLimit));
            if (response is TrendingStickerSets trending)
            {
                var sets = new List<StickerSetInfo>(StickerSetsLimit);

                foreach (var set in trending.Sets)
                {
                    if (sets.Count == StickerSetsLimit)
                    {
                        break;
                    }

                    sets.Add(set);
                }

                StickerSets.ItemsSource = sets;
            }
        }

        private void UpdateSuggestOptions()
        {
            var mode = AppSettings.Stickers.SuggestionMode;

            SuggestNone.IsChecked = mode == StickersSuggestionMode.None;
            SuggestInstalled.IsChecked = mode == StickersSuggestionMode.Installed;
            SuggestAll.IsChecked = mode == StickersSuggestionMode.All;
        }

        private void SuggestNone_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Stickers.SuggestionMode = StickersSuggestionMode.None;
        }

        private void SuggestInstalled_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Stickers.SuggestionMode = StickersSuggestionMode.Installed;
        }

        private void SuggestAll_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Stickers.SuggestionMode = StickersSuggestionMode.All;
        }

        private void StickerSets_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not StackPanel content || args.Item is not StickerSetInfo set)
            {
                return;
            }

            var animated = content.Children[0] as AnimatedImage;
            var title = content.Children[1] as TextBlock;

            animated.Source = set.Covers.Count > 0
                ? new DelayedFileSource(_clientService, set.Covers[0])
                : null;

            title.Text = set.Title;
            AutomationProperties.SetName(args.ItemContainer, set.Title);

            if (_isActive && _cards[_index] == StickersCard)
            {
                animated.Play();
            }
            else
            {
                animated.Pause();
            }

            args.Handled = true;
        }

        private void StickerSets_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is StickerSetInfo set)
            {
                _ = StickersPopup.ShowAsync(_navigationService, set.Id);
            }
        }

        // A card that is not showing is only faded until it collapses, and the stickers on it
        // would keep looping unseen.
        private void UpdateStickersPlayback()
        {
            var play = _isActive && _cards[_index] == StickersCard;

            for (int i = 0; i < StickerSets.Items.Count; i++)
            {
                if (StickerSets.ContainerFromIndex(i) is ListViewItem container && container.ContentTemplateRoot is StackPanel content && content.Children[0] is AnimatedImage animated)
                {
                    if (play)
                    {
                        animated.Play();
                    }
                    else
                    {
                        animated.Pause();
                    }
                }
            }
        }

        private void StickersInfo_Click(Hyperlink sender, HyperlinkClickEventArgs args)
        {
            _navigationService?.Navigate(typeof(SettingsStickersPage), (int)StickersType.Trending);
        }

        #endregion

        #region Chats

        private async Task LoadChatsAsync()
        {
            var popular = _clientService.SendAsync(new GetTopChats(new TopChatCategoryUsers(), ChatsLimit));
            var searched = _clientService.SendAsync(new SearchRecentlyFoundChats(string.Empty, null, ChatsLimit));

            var closed = _clientService.GetRecentlyOpenedChats();
            if (closed.Count > ChatsLimit)
            {
                closed = new List<Chat>(closed).GetRange(0, ChatsLimit);
            }

            _closed = closed;

            var popularResponse = await popular;
            _popular = GetChats(popularResponse);

            var searchedResponse = await searched;
            _searched = GetChats(searchedResponse);

            UpdateChats();
        }

        private IList<Chat> GetChats(Td.Api.Object response)
        {
            if (response is not Td.Api.Chats chats)
            {
                return Array.Empty<Chat>();
            }

            var result = new List<Chat>(Math.Min(chats.ChatIds.Count, ChatsLimit));

            foreach (var chatId in chats.ChatIds)
            {
                if (result.Count == ChatsLimit)
                {
                    break;
                }

                if (_clientService.TryGetChat(chatId, out Chat chat))
                {
                    result.Add(chat);
                }
            }

            return result;
        }

        private IList<Chat> GetChats(ChatsFilter filter)
        {
            return filter switch
            {
                ChatsFilter.Searched => _searched,
                ChatsFilter.Closed => _closed,
                _ => _popular
            };
        }

        // Only a filter with something behind it is offered, and an emptied one moves to the next.
        private void UpdateChats()
        {
            if (GetChats(_chatsFilter).Count == 0)
            {
                _chatsFilter = _popular.Count > 0
                    ? ChatsFilter.Popular
                    : _searched.Count > 0
                    ? ChatsFilter.Searched
                    : _closed.Count > 0
                    ? ChatsFilter.Closed
                    : _chatsFilter;
            }

            ChatsFilters.ColumnDefinitions.Clear();

            var column = 0;
            UpdateFilter(ChatsPopular, ChatsFilter.Popular, _popular, ref column);
            UpdateFilter(ChatsSearched, ChatsFilter.Searched, _searched, ref column);
            UpdateFilter(ChatsClosed, ChatsFilter.Closed, _closed, ref column);

            var chats = GetChats(_chatsFilter);

            Chats.ItemsSource = chats;
            Chats.Visibility = chats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ChatsEmpty.Visibility = chats.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateFilter(RadioButton button, ChatsFilter filter, IList<Chat> chats, ref int column)
        {
            if (chats.Count == 0)
            {
                button.Visibility = Visibility.Collapsed;
                return;
            }

            ChatsFilters.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(button, column++);

            button.Visibility = Visibility.Visible;
            button.IsChecked = filter == _chatsFilter;
        }

        private void ChatsPopular_Click(object sender, RoutedEventArgs e)
        {
            _chatsFilter = ChatsFilter.Popular;
            UpdateChats();
        }

        private void ChatsSearched_Click(object sender, RoutedEventArgs e)
        {
            _chatsFilter = ChatsFilter.Searched;
            UpdateChats();
        }

        private void ChatsClosed_Click(object sender, RoutedEventArgs e)
        {
            _chatsFilter = ChatsFilter.Closed;
            UpdateChats();
        }

        private void Chats_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not StackPanel content || args.Item is not Chat chat)
            {
                return;
            }

            var photo = content.Children[0] as ProfilePicture;
            var title = content.Children[1] as TextBlock;

            photo.Source = ProfilePictureSource.Chat(_clientService, chat);
            title.Text = _clientService.GetTitle(chat, true);
            AutomationProperties.SetName(args.ItemContainer, title.Text);

            args.Handled = true;
        }

        private void Chats_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is Chat chat)
            {
                _navigationService?.NavigateToChat(chat);
            }
        }

        // The shortcut is the user's to rebind, so the line says whichever one is set, and goes
        // away when there is none.
        private void UpdateChatsInfo()
        {
            var shortcut = _shortcutsService?.GetShortcut(ShortcutCommand.Search)
                ?? _shortcutsService?.GetShortcut(ShortcutCommand.SearchChats);

            if (shortcut == null)
            {
                ChatsInfo.Visibility = Visibility.Collapsed;
                return;
            }

            ChatsInfo.Visibility = Visibility.Visible;
            CreateLink(ChatsInfo, string.Format(Strings.LandingTipsChatsInfo, shortcut)).Click += ChatsInfo_Click;
        }

        private void ChatsInfo_Click(Hyperlink sender, HyperlinkClickEventArgs args)
        {
            this.GetParent<MainPage>()?.SearchChats();
        }

        #endregion
    }

    /// <summary>
    /// A row of options that a screen reader treats as one named group: a plain panel has no
    /// automation peer, so moving onto an option would say its label and nothing about what it sets.
    /// </summary>
    public partial class LandingTipsOptions : Grid
    {
        protected override AutomationPeer OnCreateAutomationPeer()
        {
            return new LandingTipsOptionsAutomationPeer(this);
        }
    }

    public partial class LandingTipsOptionsAutomationPeer : FrameworkElementAutomationPeer
    {
        public LandingTipsOptionsAutomationPeer(LandingTipsOptions owner)
            : base(owner)
        {
        }

        protected override AutomationControlType GetAutomationControlTypeCore()
        {
            return AutomationControlType.Group;
        }
    }
}
