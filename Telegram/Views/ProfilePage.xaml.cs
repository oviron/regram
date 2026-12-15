//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Microsoft.Graphics.Canvas.Geometry;
using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Delegates;
using Telegram.ViewModels.Profile;
using Telegram.ViewModels.Stories;
using Telegram.Views.Chats;
using Telegram.Views.Popups;
using Telegram.Views.Profile;
using Telegram.Views.Settings;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views
{
    public sealed partial class ProfilePage : HostedPage, IProfileDelegate, INavigablePage
    {
        public ProfileViewModel ViewModel => DataContext as ProfileViewModel;

        private readonly ScrollViewerIncrementalLoader _loader;

        private readonly DispatcherTimer _dateHeaderTimer;
        private Visual _dateHeaderPanel;
        private bool _dateHeaderCollapsed = true;

        private readonly ThemeShadowEx _toolTipShadow;
        private ThemeShadowEx _manageShadow;

        public ProfilePage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;

            _loader = new ScrollViewerIncrementalLoader(ScrollingHost);

            _dateHeaderTimer = new DispatcherTimer();
            _dateHeaderTimer.Interval = TimeSpan.FromMilliseconds(2000);
            _dateHeaderTimer.Tick += (s, args) =>
            {
                _dateHeaderTimer.Stop();
                ShowHideDateHeader(false, true);
            };

            ScrollingHost.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnPointerWheelChanged), true);

            _toolTipShadow = new ThemeShadowEx(ToolTip, 32);

            _contentMargin = ContentRoot.Margin;
            _chromeMargin = ChromeRoot.Margin;
            _toolTipMargin = ToolTip.Margin;
        }

        public override HostedPagePositionBase GetPosition()
        {
            ViewModel.Delegate = null;
            return new HostedPageListViewPosition(DataContext, ScrollingHost.VerticalOffset, string.Empty);
        }

        public override void SetPosition(HostedPagePositionBase position)
        {
            if (position is HostedPageListViewPosition listViewPosition)
            {
                DataContext = listViewPosition.DataContext;
                ViewModel.Delegate = this;

                void handler(object sender, RoutedEventArgs e)
                {
                    _hasBeenScrolled = false;

                    ScrollingHost.Loaded -= handler;
                    ScrollingHost.TryChangeView(null, listViewPosition.ScrollPosition, null, true);
                }

                ScrollingHost.Loaded += handler;
            }
        }

        // The back and edit buttons start to collapse once the profile has scrolled this far, then
        // shrink by a fifth and rise by 16 over StickyHeader.CollapseRange, landing where the back
        // button of every other page does.
        private const float ChromeCollapseStart = 148;
        private const float ChromeShrink = 0.2f;
        private const float ChromeLift = 16;

        // The least height the tabs and the settling are given for the header.
        private const float MinimumHeaderHeight = StickyHeader.CollapsedHeight + 10;

        /// <summary>
        /// Everything that follows the scroll position on the compositor: the tab strip pinning under
        /// the collapsed header, the media clip, the back and edit buttons, and the header's own
        /// collapse. Built once per page, which is once per open: the page is not retained.
        /// </summary>
        private void InitializeScrolling()
        {
            var scroll = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(ScrollingHost);
            var compositor = scroll.Compositor;

            var tabs = ElementComposition.GetElementVisual(HeaderPanel);
            var media = ElementComposition.GetElementVisual(MediaFrame);
            var back = ElementComposition.GetElementVisual(BackButton);
            var edit = ElementComposition.GetElementVisual(EditRoot);

            ElementCompositionPreview.SetIsTranslationEnabled(HeaderPanel, true);
            ElementCompositionPreview.SetIsTranslationEnabled(BackButton, true);
            ElementCompositionPreview.SetIsTranslationEnabled(EditRoot, true);

            // The strip pins once the content has scrolled the header's ActualHeight plus the
            // overlap, which leaves it resting under the collapsed bar the way a StickyHeaderTabs
            // does. Until the header is taller than that bar it has not been measured, and the
            // strip stays at the top. Saved Messages has no header to scroll past.
            var pinned = FormattableString.Invariant($"(_.ActualHeight + {StickyHeaderTabs.HeaderOverlap})");
            var pin = compositor.CreateExpressionAnimation(ViewModel.IsSavedMessages
                ? "-scroll.Translation.Y"
                : $"_.ActualHeight > 16 ? -scroll.Translation.Y > {pinned} ? -scroll.Translation.Y - {pinned} : 0 : -scroll.Translation.Y");
            pin.SetReferenceParameter("scroll", scroll);
            pin.SetReferenceParameter("_", ProfileHeader.Properties);

            tabs.StartAnimation("Translation.Y", pin);

            var clip = compositor.CreateExpressionAnimation("-scroll.Translation.Y + 4");
            clip.SetReferenceParameter("scroll", scroll);

            media.Clip = compositor.CreateInsetClip();
            media.Clip.StartAnimation("TopInset", clip);

            // Shown by ShowHideSubtitle once the header has collapsed.
            ElementComposition.GetElementVisual(MenuRoot).Opacity = 0;

            back.CenterPoint = new Vector3(24, 16, 0);

            if (ProfileHeader.Visibility == Visibility.Visible && !ViewModel.IsSavedMessages)
            {
                var progress = FormattableString.Invariant($"clamp((-scroll.Translation.Y - {ChromeCollapseStart}) / {StickyHeader.CollapseRange}, 0, 1)");
                var factor = FormattableString.Invariant($"(1 - {progress} * {ChromeShrink})");

                var scale = compositor.CreateExpressionAnimation($"vector3({factor}, {factor}, 1)");
                scale.SetReferenceParameter("scroll", scroll);

                var lift = compositor.CreateExpressionAnimation(FormattableString.Invariant($"-{ChromeLift} * {progress}"));
                lift.SetReferenceParameter("scroll", scroll);

                back.StartAnimation("Scale", scale);
                back.StartAnimation("Translation.Y", lift);
                edit.StartAnimation("Translation.Y", lift);
            }
            else
            {
                back.Scale = new Vector3(1 - ChromeShrink);
                back.Properties.InsertVector3("Translation", new Vector3(0, -ChromeLift, 0));
                edit.Properties.InsertVector3("Translation", new Vector3(0, -ChromeLift, 0));
            }

            ProfileHeader.InitializeScrolling(scroll);
        }

        public void OnBackRequested(BackRequestedRoutedEventArgs args)
        {
            if (_searchOpen)
            {
                HideSearch();
                args.Handled = true;
            }
            else if (MediaFrame.Content is INavigablePage tabPage)
            {
                tabPage.OnBackRequested(args);
            }
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            ViewModel.PropertyChanged += OnPropertyChanged;
            _navigatedTo = true;

            if (ViewModel.SelectedItem is ProfileTabItem tab)
            {
                MediaFrame.Navigate(tab.PageType, tab.Parameter, PageTransition.None);
            }

            InitializeScrolling();

            if (ViewModel.IsSavedMessages)
            {
                ProfileHeader.Margin = new Thickness(0, 0, 0, -8);
                ShowHideSubtitle(true);
            }
        }

        protected override void OnNavigatedFrom(NavigatedEventArgs e)
        {
            ViewModel.PropertyChanged -= OnPropertyChanged;
            ViewModel.Delegate = null;
            _navigatedTo = false;

            if (_notifyCollectionChanged != null)
            {
                _notifyCollectionChanged.CollectionChanged -= OnCollectionChanged;
                _notifyCollectionChanged = null;
            }

            if (MediaFrame.Content is IProfileChatPage savedMessagesPage)
            {
                var args = new NavigatingEventArgs
                {
                    NavigationMode = e.NavigationMode,
                    SourcePageType = ViewModel.NavigationService.CurrentPageType,
                    Parameter = ViewModel.NavigationService.CurrentPageParam,
                    Suspending = false,
                    TargetPageType = e.SourcePageType,
                    TargetPageParameter = e.Parameter
                };

                savedMessagesPage.ViewModel.NavigatingFrom(args);
                savedMessagesPage.ViewModel.NavigatedFrom(null, false);
                savedMessagesPage.Deactivate(true);
            }
            else if (MediaFrame.Content is ProfileTabPage tabPage)
            {
                tabPage.ScrollingHost.UnregisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, ref _itemsSourceToken);
                tabPage.ScrollingHost.UnregisterPropertyChangedCallback(ListViewBase.SelectionModeProperty, ref _selectionModeToken);
            }
        }

        private void OnPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName.Equals("SharedCount") && ViewModel.SelectedItem is ProfileTabItem tab)
            {
                MediaFrame.Navigate(tab.PageType, null, PageTransition.None);
            }
        }

        #region Date visibility

        private void ShowHideDateHeader(bool show, bool animate)
        {
            if (_dateHeaderCollapsed != show)
            {
                return;
            }

            _dateHeaderCollapsed = !show;
            DateHeader.Visibility = show || animate ? Visibility.Visible : Visibility.Collapsed;

            _dateHeaderPanel ??= ElementComposition.GetElementVisual(DateHeader);

            if (!animate)
            {
                _dateHeaderPanel.Opacity = show ? 1 : 0;
                return;
            }

            var batch = _dateHeaderPanel.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (s, args) =>
            {
                DateHeader.Visibility = _dateHeaderCollapsed
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            };

            var opacity = _dateHeaderPanel.Compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, show ? 0 : 1);
            opacity.InsertKeyFrame(1, show ? 1 : 0);

            _dateHeaderPanel.StartAnimation("Opacity", opacity);

            batch.End();
        }

        #endregion

        private void UpdateBackButton()
        {
            // The header can be laid out before navigation hands the page its view model.
            // UpdateChat calls this again once there is one.
            if (ViewModel == null)
            {
                return;
            }

            BackButton.RequestedTheme = ScrollingHost.VerticalOffset >= ProfileHeader.OccludedHeight
                ? ElementTheme.Default
                : ProfileHeader.HeaderTheme;
            EditRoot.RequestedTheme = ScrollingHost.VerticalOffset >= ProfileHeader.OccludedHeight
                ? ElementTheme.Default
                : ProfileHeader.HeaderTheme;
        }

        #region Delegate

        public void UpdateChat(Chat chat)
        {
            ProfileHeader.UpdateChat(chat);

            UpdateBackButton();

            if (ViewModel.MyProfile && ViewModel.ClientService.IsSavedMessages(chat))
            {
                EditRoot.Visibility = Visibility.Visible;
            }
            else
            {
                EditRoot.Visibility = Visibility.Collapsed;
            }
        }

        public void UpdateChatTitle(Chat chat)
        {
            ProfileHeader.UpdateChatTitle(chat);
        }

        public void UpdateChatPhoto(Chat chat)
        {
            ProfileHeader.UpdateChatPhoto(chat);
        }

        public void UpdateChatLastMessage(Chat chat)
        {
            ProfileHeader.UpdateChatLastMessage(chat);
        }

        public void UpdateChatEmojiStatus(Chat chat)
        {
            ProfileHeader.UpdateChatEmojiStatus(chat);
        }

        public void UpdateChatActionBar(Chat chat)
        {
            ProfileHeader.UpdateChatActionBar(chat);
        }

        public void UpdateChatAccentColors(Chat chat)
        {
            ProfileHeader.UpdateChatAccentColors(chat);

            UpdateBackButton();
        }

        public void UpdateChatGifts(Chat chat)
        {
            ProfileHeader.UpdateChatGifts(chat);

            // TODO: this should be optimized, not the best approach at all
            var item = ViewModel?.Items.FirstOrDefault(x => x.PageType == typeof(ProfileGiftsTabPage));
            if (item != null)
            {
                var container = Navigation.ContainerFromItem(item) as SelectorItem;

                var grid = container?.Content as Grid;
                if (grid == null)
                {
                    return;
                }

                UpdateChatGifts(chat, grid);

                container.Content = grid;
                container.ContentTemplate = null;
            }
        }

        private void UpdateChatGifts(Chat chat, Grid grid)
        {
            if (grid.Children.Count == 4)
            {
                return;
            }

            for (int i = 0; i < Math.Min(3, ViewModel.GiftsTab.Items.Count); i++)
            {
                var gift = ViewModel.GiftsTab.Items[i] as ReceivedGift;
                var animated = new AnimatedImage
                {
                    Source = DelayedFileSource.FromSticker(ViewModel.ClientService, gift.GetSticker()),
                    Width = 20,
                    Height = 20,
                    FrameSize = new Windows.Foundation.Size(20, 20),
                    DecodeFrameType = DecodePixelType.Logical,
                    IsViewportAware = true,
                    LoopCount = 3,
                    Margin = new Thickness(4, 0, 0, 0),
                };

                Grid.SetColumn(animated, grid.Children.Count);
                grid.Children.Add(animated);
            }
        }

        public void UpdateChatActiveStories(Chat chat)
        {
            ProfileHeader.UpdateChatActiveStories(chat);
        }

        public void UpdateChatCommunity(Chat chat)
        {
            ProfileHeader.UpdateChatCommunity(chat);
        }

        public void UpdateChatNotificationSettings(Chat chat)
        {
            ProfileHeader.UpdateChatNotificationSettings(chat);
        }

        public void UpdateUser(Chat chat, User user, UserFullInfo fullInfo, bool secret, bool accessToken)
        {
            ProfileHeader.UpdateUserFullInfo(chat, user, fullInfo, secret, accessToken);
        }

        public void UpdateUserStatus(Chat chat, User user)
        {
            ProfileHeader.UpdateUserStatus(chat, user);
        }



        public void UpdateSecretChat(Chat chat, SecretChat secretChat)
        {
            ProfileHeader.UpdateSecretChat(chat, secretChat);
        }



        public void UpdateBasicGroup(Chat chat, BasicGroup group, BasicGroupFullInfo fullInfo)
        {
            ProfileHeader.UpdateBasicGroupFullInfo(chat, group, fullInfo);

            if (fullInfo != null)
            {
                ViewModel.Members = new SortedObservableCollection<ChatMember>(fullInfo.Members, new ChatMemberComparer(ViewModel.ClientService, true));
            }
        }



        public void UpdateSupergroup(Chat chat, Supergroup group, SupergroupFullInfo fullInfo)
        {
            ProfileHeader.UpdateSupergroupFullInfo(chat, group, fullInfo);

            if (!group.IsChannel && (ViewModel.Members == null || group.MemberCount < 200 && group.MemberCount != ViewModel.Members.Count))
            {
                ViewModel.Members = ViewModel.CreateMembers(group.Id);
            }
        }

        #endregion

        private long _itemsSourceToken;
        private long _selectionModeToken;

        private bool _backgroundUpdated;

        private void OnNavigating(object sender, NavigatingEventArgs e)
        {
            if (_notifyCollectionChanged != null)
            {
                _notifyCollectionChanged.CollectionChanged -= OnCollectionChanged;
                _notifyCollectionChanged = null;
            }

            if (MediaFrame.Content is IProfileChatPage savedMessagesPage)
            {
                var args = new NavigatingEventArgs
                {
                    NavigationMode = e.NavigationMode,
                    SourcePageType = ViewModel.NavigationService.CurrentPageType,
                    Parameter = ViewModel.NavigationService.CurrentPageParam,
                    Suspending = false,
                    TargetPageType = e.SourcePageType,
                    TargetPageParameter = e.Parameter
                };

                // Torn down once released, so the history stays on screen while the tab slides out.
                savedMessagesPage.ViewModel.NavigatingFrom(args);
                savedMessagesPage.ViewModel.NavigatedFrom(null, false);
            }
            else if (MediaFrame.Content is ProfileTabPage tabPage)
            {
                tabPage.ScrollingHost.UnregisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, ref _itemsSourceToken);
                tabPage.ScrollingHost.UnregisterPropertyChangedCallback(ListViewBase.SelectionModeProperty, ref _selectionModeToken);
            }
        }

        private void OnMediaReleased(object sender, NavigationPageReleasedEventArgs e)
        {
            if (e.Page is IProfileChatPage savedMessagesPage)
            {
                savedMessagesPage.Deactivate(e.Navigation);
            }
        }

        private void OnNavigated(object sender, NavigatedEventArgs e)
        {
            UpdateSearch(e.Content);

            if (e.Content is IProfileChatPage savedMessagesPage)
            {
                if (!_backgroundUpdated)
                {
                    _backgroundUpdated = true;
                    BackgroundRoot.Update(ViewModel.ClientService);
                }

                BackgroundRoot.Visibility = Visibility.Visible;

                savedMessagesPage.Activate(ViewModel.NavigationService);
                savedMessagesPage.HeaderHeight = Math.Max(Header.ActualHeight, MinimumHeaderHeight);
                savedMessagesPage.ViewModel.Dispatcher = ViewModel.Dispatcher;
                savedMessagesPage.ViewModel.NavigationService = ViewModel.NavigationService;
                _ = savedMessagesPage.ViewModel.NavigatedToAsync(e.Parameter, e.NavigationMode, new Telegram.Navigation.Services.NavigationState());
                return;
            }
            else if (_backgroundUpdated)
            {
                BackgroundRoot.Visibility = Visibility.Collapsed;
            }

            if (e.Content is not ProfileTabPage tabPage)
            {
                return;
            }

            tabPage.HeaderHeight = Math.Max(Header.ActualHeight, MinimumHeaderHeight);

            if (e.Content is ProfileSavedChatsTabPage or ProfileMediaTabPage or ProfileGiftsTabPage)
            {
                Menu.Visibility = Visibility.Visible;
            }
            else
            {
                Menu.Visibility = Visibility.Collapsed;
            }

            if (e.Content is ProfileStoriesTabPage)
            {
                if (e.Parameter is ChatStoriesType type)
                {
                    tabPage.DataContext = type == ChatStoriesType.Pinned
                        ? ViewModel.PinnedStoriesTab
                        : ViewModel.ArchivedStoriesTab;
                }
                else
                {
                    tabPage.DataContext = ViewModel.PinnedStoriesTab;
                }
            }
            else if (e.Content is ProfileGiftsTabPage)
            {
                tabPage.DataContext = ViewModel.GiftsTab;
            }

            _loader.ItemsSource = tabPage.ScrollingHost.ItemsSource;
            tabPage.ScrollingHost.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, OnItemsSourceChanged, ref _itemsSourceToken);

            if (e.Content is not ProfileStoriesTabPage)
            {
                tabPage.ScrollingHost.RegisterPropertyChangedCallback(ListViewBase.SelectionModeProperty, OnSelectionModeChanged, ref _selectionModeToken);
            }
        }

        private INotifyCollectionChanged _notifyCollectionChanged;

        private void OnItemsSourceChanged(DependencyObject sender, DependencyProperty dp)
        {
            if (MediaFrame.Content is not ProfileTabPage tabPage || tabPage.ScrollingHost is not ListViewBase scrollingHost)
            {
                return;
            }

            if (_notifyCollectionChanged != null)
            {
                _notifyCollectionChanged.CollectionChanged -= OnCollectionChanged;
            }

            _notifyCollectionChanged = scrollingHost.ItemsSource as INotifyCollectionChanged;

            if (_notifyCollectionChanged != null)
            {
                _notifyCollectionChanged.CollectionChanged += OnCollectionChanged;
            }

            _hasBeenScrolled = false;

            _loader.ItemsSource = scrollingHost.ItemsSource;
        }

        private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                if (_hasBeenScrolled)
                {
                    ScrollToContent(true);
                }

                if (MediaFrame.Content is not ProfileTabPage tabPage || tabPage.ScrollingHost is not ListViewBase scrollingHost)
                {
                    return;
                }

                _loader.ItemsSource = scrollingHost.ItemsSource;
            }
        }

        private void ProfileHeader_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateBackButton();

            MediaFrame.MinHeight = ScrollingHost.ActualHeight + e.NewSize.Height - 80;
        }

        // Where each rests without a banner, which pushes all of them down.
        private readonly Thickness _contentMargin;
        private readonly Thickness _chromeMargin;
        private readonly Thickness _toolTipMargin;

        private static Thickness Below(Thickness margin, double banner)
        {
            return new Thickness(margin.Left, margin.Top + banner, margin.Right, margin.Bottom);
        }

        protected override void OnBannerHeightChanged()
        {
            var banner = BannerHeight;

            ContentRoot.Margin = Below(_contentMargin, banner);
            ChromeRoot.Margin = Below(_chromeMargin, banner);
            ToolTip.Margin = Below(_toolTipMargin, banner);

            ProfileHeader.BannerHeight = banner;

            // The page keeps its height when the banner comes or goes, so no SizeChanged follows.
            if (BackgroundRoot.ActualSize.X > 0)
            {
                UpdateBackgroundClip();
            }
        }

        // Before the tab is measured: a list laid out under a header shorter than the real one
        // realizes the rows the header then covers.
        private void OnHeaderMeasured(object sender, EventArgs e)
        {
            if (MediaFrame.Content is ProfileTabPage tabPage)
            {
                tabPage.HeaderHeight = Math.Max(Header.DesiredSize.Height, MinimumHeaderHeight);
            }
        }

        private Thumb _scrollBarThumb;
        private Border _scrollBarPanningThumb;

        private void UpdateBackgroundClip()
        {
            var material = ElementComposition.GetElementVisual(BackgroundRoot);
            var properties = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(ScrollingHost);
            var width = Math.Min(24 + 1000 + 24, BackgroundRoot.ActualSize.X) - 24 - 24;
            var x = (BackgroundRoot.ActualSize.X - width) / 2;

            using var elli1 = CanvasGeometry.CreateRoundedRectangle(null, x, 0, width, BackgroundRoot.ActualSize.Y, 4, 4);
            var ellipse = material.Compositor.CreatePathGeometry(new CompositionPath(elli1));
            var clip = material.Compositor.CreateGeometricClip(ellipse);

            var animation = material.Compositor.CreateExpressionAnimation("max(4, _.Translation.Y + HeaderHeight + 4)");
            animation.SetReferenceParameter("_", properties);
            animation.SetScalarParameter("HeaderHeight", Math.Max(Header.ActualSize.Y, MinimumHeaderHeight) + (float)BannerHeight);

            material.Clip = clip;
            clip.StartAnimation("Offset.Y", animation);
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            MediaFrame.MinHeight = Header.ActualHeight + e.NewSize.Height - 80;

            UpdateBackgroundClip();

            var scrollBar = ScrollingHost.GetLastChild<ScrollBar>(x => x.Orientation == Orientation.Vertical);
            if (scrollBar != null && _scrollBarThumb == null)
            {
                var rootGrid = scrollBar.GetChild<Grid>();
                if (rootGrid != null)
                {
                    var visualStateGroups = VisualStateManager.GetVisualStateGroups(rootGrid);
                    if (visualStateGroups != null)
                    {
                        foreach (var group in visualStateGroups)
                        {
                            group.CurrentStateChanged += ScrollingIndicatorStates_CurrentStateChanged;
                        }
                    }
                }

                _scrollBarThumb = scrollBar.GetChild<Thumb>(x => x.Name == "VerticalThumb");
                _scrollBarPanningThumb = scrollBar.GetChild<Border>(x => x.Name == "VerticalPanningThumb");
            }
        }

        private bool _scrollBarIndicatorVisible;
        private bool _scrollBarIndicatorEnabled;

        private void ScrollingIndicatorStates_CurrentStateChanged(object sender, VisualStateChangedEventArgs e)
        {
            switch (e.NewState.Name)
            {
                case "MouseIndicator":
                    BindToolTipToThumb(_scrollBarThumb);

                    _scrollBarIndicatorVisible = true;
                    ToolTip.Visibility = _scrollBarIndicatorEnabled && !_subtitleCollapsed
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
                case "TouchIndicator":
                    BindToolTipToThumb(_scrollBarPanningThumb);

                    _scrollBarIndicatorVisible = true;
                    ToolTip.Visibility = _scrollBarIndicatorEnabled && !_subtitleCollapsed
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
                case "NoIndicator":
                    _scrollBarIndicatorVisible = false;
                    ToolTip.Visibility = Visibility.Collapsed;
                    break;

                // This part is needed to fix the visual state (that is still broken all across the app)
                case "Collapsed":
                    if (e.OldState.Name == "Expanded")
                    {
                        VisualStateManager.GoToState(ScrollingHost, "NoIndicator", true);
                    }
                    break;
            }
        }

        private void BindToolTipToThumb(UIElement element)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(ToolTip, true);

            var target = ElementComposition.GetElementVisual(element);

            if (element is not Thumb)
            {
                element = VisualTreeHelper.GetParent(element) as UIElement;
            }

            if (element is not null)
            {
                var visual = ElementComposition.GetElementVisual(ToolTip);
                var thumb = ElementComposition.GetElementVisual(element);

                var animation = visual.Compositor.CreateExpressionAnimation("thumb.Offset.Y + (target.Size.Y - this.Target.Size.Y) / 2");
                animation.SetReferenceParameter("thumb", thumb);
                animation.SetReferenceParameter("target", target);

                visual.StartAnimation("Translation.Y", animation);
            }
        }

        private bool _hasBeenScrolled;

        // Set by the user's own scrolling and spent by the view it comes to rest on, so that a view
        // the page moves to itself - a restored position, a date picked in the calendar - is left
        // where it was put.
        private bool _settle;
        private double _resting;

        private void OnDirectManipulationStarted(object sender, object e)
        {
            _hasBeenScrolled = true;
            _settle = true;
        }

        private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            _hasBeenScrolled = true;
            _settle = true;
        }

        /// <summary>
        /// Carries a scroll that comes to rest mid-transition - the header half collapsed, the tabs
        /// part way to pinning - on to the edge it was heading for, the way <see cref="StickyHeader"/>
        /// settles its own.
        /// </summary>
        private void Settle()
        {
            var offset = ScrollingHost.VerticalOffset;
            var forward = offset >= _resting;

            _resting = offset;

            if (!_settle)
            {
                return;
            }

            _settle = false;

            if (ViewModel.IsSavedMessages || ProfileHeader.Visibility != Visibility.Visible)
            {
                return;
            }

            var scrollable = ScrollingHost.ScrollableHeight;

            // The header collapses over the first band and the tabs pin at the end of the second.
            // With nothing in the header below its collapsing part the two bands meet, and a header
            // collapsed over tabs that have not pinned yet is not a place to rest.
            var collapsed = ProfileHeader.HeaderHeight - StickyHeader.CollapsedHeight;
            var approach = ProfileHeader.ActualSize.Y - StickyHeader.CollapsedHeight;
            var content = Math.Max(ProfileHeader.ActualSize.Y - 24, MinimumHeaderHeight);

            bool settle;
            double target;

            if (approach <= collapsed)
            {
                settle = StickyHeader.Settle(offset, 0, content, forward, scrollable, out target);
            }
            else
            {
                settle = StickyHeader.Settle(offset, 0, collapsed, forward, scrollable, out target)
                    || StickyHeader.Settle(offset, approach, content, forward, scrollable, out target);
            }

            if (settle)
            {
                ScrollingHost.TryChangeView(null, target, null, false);
            }
        }

        private void OnViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (!e.IsIntermediate)
            {
                Settle();
            }

            if (ScrollingHost.VerticalOffset == 0 && !e.IsIntermediate && !_hasBeenScrolled)
            {
                ScrollToContent(true);
                return;
            }

            UpdateBackButton();

            if (ProfileHeader.Visibility == Visibility.Visible && !ViewModel.IsSavedMessages)
            {
                ProfileHeader.ViewChanged(ScrollingHost, (float)ScrollingHost.VerticalOffset);
                ShowHideSubtitle(ScrollingHost.VerticalOffset >= ProfileHeader.ActualHeight - 48);
            }

            if (MediaFrame.Content is not ProfileTabPage tabPage || tabPage.ScrollingHost is not ListViewBase scrollingHost)
            {
                _scrollBarIndicatorEnabled = false;
                ToolTip.Visibility = Visibility.Collapsed;
                return;
            }

            var index = scrollingHost.ItemsPanelRoot switch
            {
                ItemsStackPanel stackPanel => stackPanel.FirstVisibleIndex,
                ItemsWrapGrid wrapGrid => wrapGrid.FirstVisibleIndex,
                _ => -1
            };

            if (scrollingHost.ItemsSource is MediaDataSource dataSource)
            {
                int date = -1;
                if (index >= 0 && scrollingHost.Items[index] is MessageWithOwner message)
                {
                    date = message.Date;
                }
                else
                {
                    var diff = ScrollingHost.VerticalOffset - (ProfileHeader.ActualSize.Y - 48);

                    var offset = diff / ScrollingHost.ScrollableHeight;
                    if (offset >= 0)
                    {
                        date = dataSource.GetDateByOffset(offset);
                    }
                }

                if (date >= 0 && dataSource.HasPositions)
                {
                    ToolTipContent.Text = Formatter.Date(date, Strings.formatterMonthYear);

                    _scrollBarIndicatorEnabled = true;
                    ToolTip.Visibility = _scrollBarIndicatorVisible && !_subtitleCollapsed
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
                else
                {
                    _scrollBarIndicatorEnabled = false;
                    ToolTip.Visibility = Visibility.Collapsed;
                }

                _dateHeaderTimer.Stop();
                ShowHideDateHeader(false, false);
            }
            else if (index >= 0 && index < scrollingHost.Items.Count)
            {
                _scrollBarIndicatorEnabled = false;
                ToolTip.Visibility = Visibility.Collapsed;

                var container = scrollingHost.Items[index];
                if (container is MessageWithOwner message)
                {
                    DateHeaderLabel.Text = Formatter.Date(message.Date, Strings.formatterMonthYear);
                }
                else if (container is StoryViewModel story)
                {
                    DateHeaderLabel.Text = Formatter.Date(story.Date, Strings.formatterMonthYear);
                }
                else
                {
                    return;
                }

                _dateHeaderTimer.Stop();
                _dateHeaderTimer.Start();
                ShowHideDateHeader(ScrollingHost.VerticalOffset > ProfileHeader.ActualHeight, true);
            }
        }

        private bool _subtitleCollapsed = true;

        private void ShowHideSubtitle(bool show)
        {
            if (_subtitleCollapsed != show)
            {
                return;
            }

            _subtitleCollapsed = !show;

            var cardBackground = ElementComposition.GetElementVisual(CardBackground);
            var menu = ElementComposition.GetElementVisual(MenuRoot);

            var opacityOut = cardBackground.Compositor.CreateScalarKeyFrameAnimation();
            opacityOut.InsertKeyFrame(0, show ? 1 : 0);
            opacityOut.InsertKeyFrame(1, show ? 0 : 1);

            var opacityIn = cardBackground.Compositor.CreateScalarKeyFrameAnimation();
            opacityIn.InsertKeyFrame(0, show ? 0 : 1);
            opacityIn.InsertKeyFrame(1, show ? 1 : 0);

            cardBackground.StartAnimation("Opacity", opacityOut);
            menu.StartAnimation("Opacity", opacityIn);

            ScrollingHost.SetVerticalPadding(show ? 88 : 0, 0);

            ToolTip.Visibility = _scrollBarIndicatorEnabled && _scrollBarIndicatorVisible && !_subtitleCollapsed
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void Navigation_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (Navigation.SelectedItem == e.ClickedItem)
            {
                ScrollToContent(false);
            }
        }

        private void ScrollToContent(bool disableAnimation)
        {
            _hasBeenScrolled = false;

            Logger.Info(disableAnimation + ", " + ScrollingHost.ScrollableHeight);
            ScrollingHost.TryChangeView(null, ContentOffset, null, disableAnimation);
        }

        private double ContentOffset => ViewModel.IsSavedMessages ? 0 : Math.Round(ProfileHeader.ActualSize.Y - 24);

        #region Search

        private bool _searchOpen;
        private string _searchQuery = string.Empty;

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            ShowSearch();

            // Results belong under the pinned strip, but a search opened deep in the list stays where it is.
            if (ScrollingHost.VerticalOffset < ContentOffset)
            {
                ScrollToContent(false);
            }
        }

        private void SearchClose_Click(object sender, RoutedEventArgs e)
        {
            HideSearch();
        }

        private void SearchField_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Raised asynchronously, so it can arrive after the search has closed.
            if (_searchOpen)
            {
                _searchQuery = SearchField.Text;
                SetSearchQuery(MediaFrame.Content, _searchQuery);
            }
        }

        // Disabled rather than collapsed on the tabs that have no search, so switching tabs never resizes the pill.
        // Never reopened from a tab's query: the view model clears them all whenever the profile is navigated to.
        private void UpdateSearch(object content)
        {
            var searchable = content is ProfileMembersTabPage or ProfileFilesTabPage or ProfileLinksTabPage or ProfileMusicTabPage or ProfileVoiceTabPage;
            if (!searchable)
            {
                HideSearch();
            }

            // GlyphButton's template has no disabled look of its own.
            SearchButton.IsEnabled = searchable;
            SearchButton.Opacity = searchable ? 1 : 0.4;
        }

        private void ShowSearch()
        {
            FindName(nameof(SearchRoot));

            _searchOpen = true;
            _searchQuery = string.Empty;

            SearchField.PlaceholderText = MediaFrame.Content is ProfileMembersTabPage
                ? Strings.SearchMembers
                : Strings.Search;

            // The pill keeps the width the tabs gave it rather than shrinking to the field's own.
            TabsPanel.MinWidth = TabsPanel.ActualWidth;

            Navigation.Visibility = Visibility.Collapsed;
            SearchSlot.Visibility = Visibility.Collapsed;
            SearchRoot.Visibility = Visibility.Visible;

            SearchField.Focus(FocusState.Programmatic);
        }

        private void HideSearch()
        {
            if (!_searchOpen)
            {
                return;
            }

            if (_searchQuery.Length > 0)
            {
                SetSearchQuery(MediaFrame.Content, string.Empty);
            }

            var focused = SearchField.FocusState != FocusState.Unfocused;

            _searchOpen = false;
            _searchQuery = string.Empty;

            SearchField.Text = string.Empty;
            SearchRoot.Visibility = Visibility.Collapsed;

            Navigation.Visibility = Visibility.Visible;
            SearchSlot.Visibility = Visibility.Visible;
            TabsPanel.MinWidth = 0;

            if (focused)
            {
                SearchButton.Focus(FocusState.Programmatic);
            }
        }

        private void SetSearchQuery(object page, string query)
        {
            switch (page)
            {
                case ProfileMembersTabPage:
                    ViewModel.MembersTab.Members.Query = query;
                    break;
                case ProfileFilesTabPage:
                    ViewModel.Files.Query = query;
                    break;
                case ProfileLinksTabPage:
                    ViewModel.Links.Query = query;
                    break;
                case ProfileMusicTabPage:
                    ViewModel.Music.Query = query;
                    break;
                case ProfileVoiceTabPage:
                    ViewModel.Voice.Query = query;
                    break;
            }
        }

        #endregion

        private int _prevSelectedIndex = -1;

        // The tabs arrive after awaits, so the binding can select one after the page has been
        // navigated from. A chat tab opened then is activated with nothing left to deactivate it,
        // and outlives its views subscribed to the chat. OnNavigatedTo opens the selected tab.
        private bool _navigatedTo;

        private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_navigatedTo && Navigation.SelectedItem is ProfileTabItem page && (page.Parameter != null || page.PageType != MediaFrame.Content?.GetType()))
            {
                Logger.Info(page.PageType);

                var transition = _prevSelectedIndex == -1
                    ? PageTransition.None
                    : _prevSelectedIndex < Navigation.SelectedIndex
                    ? PageTransition.Forward
                    : PageTransition.Backward;

                _hasBeenScrolled = false;

                _prevSelectedIndex = Navigation.SelectedIndex;
                MediaFrame.Navigate(page.PageType, page.Parameter, transition);
            }
        }

        private void Menu_ContextRequested(object sender, RoutedEventArgs e)
        {
            var flyout = new MenuFlyout();

            var chat = ViewModel.Chat;
            if (chat == null)
            {
                return;
            }

            if (MediaFrame.Content is ProfileSavedChatsTabPage)
            {
                flyout.CreateFlyoutItem(ViewModel.SendMessage, Strings.SavedViewAsMessages, Icons.ChatEmpty);
            }
            else if (MediaFrame.Content is ProfileMediaTabPage)
            {
                var zoomIn = new MenuFlyoutItem
                {
                    Text = Strings.MediaZoomIn,
                    Icon = MenuFlyoutHelper.CreateIcon(Icons.ZoomIn)
                };

                var zoomOut = new MenuFlyoutItem
                {
                    Text = Strings.MediaZoomOut,
                    Icon = MenuFlyoutHelper.CreateIcon(Icons.ZoomOut)
                };

                var calendar = new MenuFlyoutItem
                {
                    Text = Strings.Calendar,
                    Icon = MenuFlyoutHelper.CreateIcon(Icons.Calendar)
                };

                var photos = new MenuFlyoutItem
                {
                    Text = Strings.MediaShowPhotos,
                    Icon = ViewModel.Media.Filter is SearchMessagesFilterPhoto or SearchMessagesFilterPhotoAndVideo ? MenuFlyoutHelper.CreateIcon(Icons.Checkmark) : null
                };

                var videos = new MenuFlyoutItem
                {
                    Text = Strings.MediaShowVideos,
                    Icon = ViewModel.Media.Filter is SearchMessagesFilterVideo or SearchMessagesFilterPhotoAndVideo ? MenuFlyoutHelper.CreateIcon(Icons.Checkmark) : null
                };

                zoomIn.Click += MediaZoomIn_Click;
                zoomOut.Click += MediaZoomOut_Click;
                calendar.Click += MediaCalendar_Click;

                photos.Click += MediaShowPhotos_Click;
                videos.Click += MediaShowVideos_Click;

                //if (AppSettings.Diagnostics.SparseMessagesDebug)
                //{
                //    flyout.Items.Add(zoomIn);
                //    flyout.Items.Add(zoomOut);
                //}

                if (ViewModel.Media.UseDataSource && ViewModel.Media.DataSource.HasPositions)
                {
                    flyout.Items.Add(calendar);
                    flyout.CreateFlyoutSeparator();
                }

                flyout.Items.Add(photos);
                flyout.Items.Add(videos);
            }
            else if (MediaFrame.Content is ProfileGiftsTabPage)
            {
                // The item names the order it switches to.
                var sort = new MenuFlyoutItem
                {
                    Text = ViewModel.GiftsTab.SortByPrice
                        ? Strings.Gift2FilterSortByDate
                        : Strings.Gift2FilterSortByValue,
                    Icon = MenuFlyoutHelper.CreateIcon(ViewModel.GiftsTab.SortByPrice ? Icons.CalendarArrowUp : Icons.DollarArrowUp)
                };

                var unlimited = new MenuFlyoutItem
                {
                    Text = Strings.Gift2FilterUnlimited,
                    Icon = ViewModel.GiftsTab.ExcludeUnlimited ? null : MenuFlyoutHelper.CreateIcon(Icons.Checkmark)
                };

                var limited = new MenuFlyoutItem
                {
                    Text = Strings.Gift2FilterLimited,
                    Icon = ViewModel.GiftsTab.ExcludeNonUpgradable ? null : MenuFlyoutHelper.CreateIcon(Icons.Checkmark)
                };

                var upgradable = new MenuFlyoutItem
                {
                    Text = Strings.Gift2FilterUpgradable,
                    Icon = ViewModel.GiftsTab.ExcludeUpgradable ? null : MenuFlyoutHelper.CreateIcon(Icons.Checkmark)
                };

                var unique = new MenuFlyoutItem
                {
                    Text = Strings.Gift2FilterUnique,
                    Icon = ViewModel.GiftsTab.ExcludeUpgraded ? null : MenuFlyoutHelper.CreateIcon(Icons.Checkmark)
                };

                void UpdateFilters(Action action)
                {
                    _hasBeenScrolled = false;

                    action();
                }

                sort.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.SortByPrice = !ViewModel.GiftsTab.SortByPrice);
                unlimited.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.ExcludeUnlimited = !ViewModel.GiftsTab.ExcludeUnlimited);
                limited.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.ExcludeNonUpgradable = !ViewModel.GiftsTab.ExcludeNonUpgradable);
                upgradable.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.ExcludeUpgradable = !ViewModel.GiftsTab.ExcludeUpgradable);
                unique.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.ExcludeUpgraded = !ViewModel.GiftsTab.ExcludeUpgraded);

                var gifts = ViewModel.GiftsTab;

                // A collection keeps the order its owner gave it.
                if (gifts.SelectedCollection?.Id is null or 0)
                {
                    flyout.Items.Add(sort);
                }

                // The first collection is All gifts, which is not one of the user's.
                if (gifts.IsOwned && gifts.Collections.Count - 1 < gifts.ClientService.Options.GiftCollectionCountMax)
                {
                    flyout.CreateFlyoutItem(gifts.CreateCollection, (ReceivedGift)null, Strings.Gift2NewCollection, Icons.FolderAdd);
                }

                if (flyout.Items.Count > 0)
                {
                    flyout.CreateFlyoutSeparator();
                }

                flyout.Items.Add(unlimited);
                flyout.Items.Add(limited);
                flyout.Items.Add(upgradable);
                flyout.Items.Add(unique);

                if (ViewModel.GiftsTab.IsOwned)
                {
                    var displayed = new MenuFlyoutItem
                    {
                        Text = Strings.Gift2FilterDisplayed,
                        Icon = ViewModel.GiftsTab.ExcludeSaved ? null : MenuFlyoutHelper.CreateIcon(Icons.Checkmark)
                    };

                    var hidden = new MenuFlyoutItem
                    {
                        Text = Strings.Gift2FilterHidden,
                        Icon = ViewModel.GiftsTab.ExcludeUnsaved ? null : MenuFlyoutHelper.CreateIcon(Icons.Checkmark)
                    };

                    displayed.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.ExcludeSaved = !ViewModel.GiftsTab.ExcludeSaved);
                    hidden.Click += (s, args) => UpdateFilters(() => ViewModel.GiftsTab.ExcludeUnsaved = !ViewModel.GiftsTab.ExcludeUnsaved);

                    flyout.CreateFlyoutSeparator();
                    flyout.Items.Add(displayed);
                    flyout.Items.Add(hidden);
                }
            }

            flyout.ShowAt(sender as Button, FlyoutPlacementMode.BottomEdgeAlignedRight);
        }

        private void MediaZoomIn_Click(object sender, RoutedEventArgs e)
        {
            if (MediaFrame.Content is ProfileMediaTabPage media)
            {
                media.Zoom(-1);
            }
        }

        private void MediaZoomOut_Click(object sender, RoutedEventArgs e)
        {
            if (MediaFrame.Content is ProfileMediaTabPage media)
            {
                media.Zoom(1);
            }
        }

        private async void MediaCalendar_Click(object sender, RoutedEventArgs e)
        {
            if (MediaFrame.Content is ProfileMediaTabPage media && ViewModel.Media.UseDataSource)
            {
                var popup = new CalendarPopup(ViewModel.ClientService, ViewModel.Chat.Id, ViewModel.Topic);
                popup.MaxDate = DateTimeOffset.Now.Date;

                var confirm = await ViewModel.ShowPopupAsync(popup);
                if (confirm == ModalPopupResult.Primary && popup.SelectedDates.Count > 0)
                {
                    var first = popup.SelectedDates.FirstOrDefault();
                    var offset = first.Date.ToUnixTimeSeconds();

                    var closest = ViewModel.Media.DataSource.GetIndexByDate(offset);
                    if (closest < 0 || media.ScrollingHost.ItemsPanelRoot is not ItemsWrapGrid panel)
                    {
                        return;
                    }

                    int x = closest % panel.MaximumRowsOrColumns;
                    int y = closest / panel.MaximumRowsOrColumns;

                    _hasBeenScrolled = false;

                    ScrollingHost.TryChangeView(null, (ViewModel.IsSavedMessages ? ProfileHeader.ActualHeight - 48 + 24 : 0) + (y * panel.ItemHeight), null, false);
                }
            }
        }

        private void MediaShowPhotos_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Media.Filter is SearchMessagesFilterPhotoAndVideo)
            {
                ViewModel.Media.Filter = new SearchMessagesFilterVideo();
            }
            else if (ViewModel.Media.Filter is SearchMessagesFilterVideo)
            {
                ViewModel.Media.Filter = new SearchMessagesFilterPhotoAndVideo();
            }
        }

        private void MediaShowVideos_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Media.Filter is SearchMessagesFilterPhotoAndVideo)
            {
                ViewModel.Media.Filter = new SearchMessagesFilterPhoto();
            }
            else if (ViewModel.Media.Filter is SearchMessagesFilterPhoto)
            {
                ViewModel.Media.Filter = new SearchMessagesFilterPhotoAndVideo();
            }
        }

        #region Selection

        private string ConvertSelection(int count)
        {
            return Locale.Declension(Strings.R.messages, count);
        }

        private void OnSelectionModeChanged(DependencyObject sender, DependencyProperty dp)
        {
            if (sender is ListViewBase selector)
            {
                ShowHideManagePanel(selector.SelectionMode == ListViewSelectionMode.Multiple);
            }
        }

        private bool _manageCollapsed = true;

        private void ShowHideManagePanel(bool show)
        {
            if (_manageCollapsed != show)
            {
                return;
            }

            _manageCollapsed = !show;

            if (ManagePanel == null)
            {
                FindName(nameof(ManagePanel));
                _manageShadow = new ThemeShadowEx(ManageCard, Constants.BubbleElevation);
            }

            ManagePanel.Visibility = Visibility.Visible;

            var manage = ElementComposition.GetElementVisual(ManagePanel);
            ElementCompositionPreview.SetIsTranslationEnabled(ManagePanel, true);
            manage.Opacity = show ? 0 : 1;

            var batch = manage.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            batch.Completed += (s, args) =>
            {
                ManagePanel.Visibility = _manageCollapsed
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            };

            var offset1 = manage.Compositor.CreateVector3KeyFrameAnimation();
            offset1.InsertKeyFrame(show ? 0 : 1, new Vector3(0, 48, 0));
            offset1.InsertKeyFrame(show ? 1 : 0, new Vector3(0, 0, 0));

            var opacity1 = manage.Compositor.CreateScalarKeyFrameAnimation();
            opacity1.InsertKeyFrame(show ? 0 : 1, 0);
            opacity1.InsertKeyFrame(show ? 1 : 0, 1);

            manage.StartAnimation("Translation", offset1);
            manage.StartAnimation("Opacity", opacity1);

            batch.End();
        }

        #endregion

        private void Navigation_PrepareContainerForItem(SelectorItem sender, object args)
        {
            if (args is ProfileTabItem item && item.PageType == typeof(ProfileGiftsTabPage))
            {
                var textBlock = new TextBlock
                {
                    Text = item.Text,
                    Margin = new Thickness(0, 0, 4, 0)
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(1, GridUnitType.Auto);
                grid.ColumnDefinitions.Add(1, GridUnitType.Auto);
                grid.ColumnDefinitions.Add(1, GridUnitType.Auto);
                grid.ColumnDefinitions.Add(1, GridUnitType.Auto);
                grid.Children.Add(textBlock);

                UpdateChatGifts(ViewModel.Chat, grid);

                sender.Content = grid;
                sender.ContentTemplate = null;
            }
        }

        private void Navigation_ItemContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            var tabItem = Navigation.ItemFromContainer(sender) as ProfileTabItem;
            if (tabItem.CanSetAsMain && (ViewModel.MyProfile || (ViewModel.Chat.Type is ChatTypeSupergroup { IsChannel: true } && ViewModel.Chat.CanChangeInfo(ViewModel.ClientService))))
            {
                var flyout = new MenuFlyout();

                // TODO: icon is missing
                flyout.CreateFlyoutItem(ViewModel.SetMainTab, tabItem.Type, Strings.ProfileTabSetAsMain);
                flyout.ShowAt(sender, args);
            }
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.NavigationService.Navigate(typeof(SettingsProfilePage));
        }
    }
}
