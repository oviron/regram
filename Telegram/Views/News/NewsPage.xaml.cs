//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Microsoft.Graphics.Canvas.Geometry;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Composition;
using Telegram.Controls.Cells;
using Telegram.Controls.Messages;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.ViewModels.News;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Interactions;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;
#if CSWINRT3_0
using WindowsRuntime.InteropServices;
#endif

namespace Telegram.Views.News
{
    public sealed partial class NewsPage : HostedPage, ISearchablePage, IActivablePage
    {
        // How close to the top of Added the list gets before the next newer page is asked for.
        private const double NewerThreshold = 400;

        // A first page's rows rise and fade in one after another, as far as this many.
        private const int RevealRows = 12;

        private static readonly Random _random = new();

        public NewsViewModel ViewModel => DataContext as NewsViewModel;

        private ScrollViewer _scrollViewer;

        // Each tab's scroll position while the other one, or a search, is shown.
        private readonly string[] _positions = new string[2];

        // The list whose state the page shows, and whether that list is the search's.
        private NewsFeedCollection _items;
        private bool _showsSearch;

        // Which caught-up pair is shown, picked again each time a list reaches its end.
        private int _caughtUp;
        private bool _ended;

        // What the New posts button says, and whether it is meant to be on screen: it stays
        // visible while it scales and fades out.
        private string _newPostsText;
        private int _newPostsCount;
        private bool _newPostsShown;
        private CompositionScopedBatch _newPostsBatch;

        // Set from the first row of a list's first page until that page has rendered.
        private bool _wasEmpty = true;
        private bool _reveal;

        // Rows inserted at the top are anchored to the last visible row until the layout pass that
        // places them is done.
        private bool _anchoredToEnd;

        private readonly ThemeShadowEx _newPostsShadow;
        private readonly ThemeShadowEx _saveInterestsShadow;

        public NewsPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = Strings.NewsTitle;

            _newPostsShadow = new ThemeShadowEx(NewPostsShadow, Constants.BubbleElevation);
            _saveInterestsShadow = new ThemeShadowEx(SaveInterestsShadow, Constants.BubbleElevation);

            // Kept while a post is open, so that coming back finds the feed where it was.
            Retention = PageRetention.Cache;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _scrollViewer = ScrollingHost.GetScrollViewer();

            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged += OnViewChanged;
                _scrollViewer.DirectManipulationStarted += OnDirectManipulation;
                _scrollViewer.DirectManipulationCompleted += OnDirectManipulation;
            }

            ViewModel.Added.ReadPositionLoaded += OnReadPositionLoaded;
            ViewModel.InteractionInfoChanged += OnInteractionInfoChanged;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewModel.Added.InsertingAtTop += OnInsertingAtTop;
            ViewModel.InterestsChanged += OnInterestsChanged;
            ViewModel.AdsLoaded += OnAdsLoaded;

            // Handled or not: a click on a row or a link counts as much as one on the background.
            AddHandler(PointerPressedEvent, _pointerPressed ??= new PointerEventHandler(OnPointerPressed), true);
            AddHandler(PointerWheelChangedEvent, _pointerWheelChanged ??= new PointerEventHandler(OnPointerWheelChanged), true);
            AddHandler(KeyDownEvent, _keyDown ??= new KeyEventHandler(OnKeyDown), true);

            AttachPinch();

            _window = ViewModel.NavigationService?.Window;

            if (_window != null)
            {
                _window.Activated += OnWindowActivated;
            }

            _covered = false;
            UpdateReading();

            UpdateIslands();
            UpdateLayoutButton();
            UpdateItems();
        }

        private PointerEventHandler _pointerPressed;

        // Where the press that a click comes from was, null for one made with the keyboard.
        private Point? _pressed;

        private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            _pressed = e.GetCurrentPoint(this).Position;

            ViewModel?.EndTimedOnInput();
            ViewModel?.Reads.OnInput();
        }

        // The setting only changes on another page, so reading it as this one loads is enough.
        private int _islandRadius = -1;

        // The floating buttons take the composer's radius, with their accent fill inset 4 from their
        // edges. New posts is 36 tall, and Save 48.
        private void UpdateIslands()
        {
            var radius = AppSettings.Appearance.CornerRadius;
            if (radius == _islandRadius)
            {
                return;
            }

            _islandRadius = radius;

            var newPosts = Math.Min(radius, 18);

            NewPostsCard.CornerRadius = new CornerRadius(newPosts);
            NewPostsButton.CornerRadius = new CornerRadius(Math.Max(0, newPosts - 4));
            NewPostsShadow.RadiusX = NewPostsShadow.RadiusY = newPosts;
            _newPostsShadow.Invalidate();

            SaveInterestsCard.CornerRadius = new CornerRadius(radius);
            SaveInterestsButton.CornerRadius = new CornerRadius(Math.Max(0, radius - 4));
            SaveInterestsShadow.RadiusX = SaveInterestsShadow.RadiusY = radius;
            _saveInterestsShadow.Invalidate();
        }

        #region Header

        // The same as the chat list's: the rows scroll on under the header, fading into the window's
        // backdrop. Mica cannot be sampled, so the list is clipped at its top and what it renders
        // above is drawn again, faded, around the tabs and the field: they are only a light tint,
        // and the rows would show through.
        private const float HeaderCardRadius = 20;

        private SpriteVisual _scrim;
        private CompositionVisualSurface _scrimSurface;
        private CompositionLinearGradientBrush _scrimMask;
        private CompositionGeometricClip _scrimClip;

        private Vector2 _scrimSize;
        private Vector4 _scrimTabs;
        private Vector4 _scrimSearch;

        private bool _scrimScheduled;

        private void CreateScrim()
        {
            var source = ElementComposition.GetElementVisual(ListRoot);
            var compositor = source.Compositor;

            // On the parent: a clip on the source would be in the copy as well, as its slides and
            // pinches, on its children, have to be.
            ElementComposition.GetElementVisual(ListHost).Clip = compositor.CreateInsetClip();

            _scrimSurface = compositor.CreateVisualSurface();
            _scrimSurface.SourceVisual = source;

            var rows = compositor.CreateSurfaceBrush(_scrimSurface);
            rows.Stretch = CompositionStretch.Fill;

            _scrimMask = compositor.CreateLinearGradientBrush();
            _scrimMask.MappingMode = CompositionMappingMode.Absolute;
            _scrimMask.ColorStops.Add(compositor.CreateColorGradientStop(0, Color.FromArgb(255, 255, 255, 255)));
            _scrimMask.ColorStops.Add(compositor.CreateColorGradientStop(1 / 3f, Color.FromArgb(160, 255, 255, 255)));
            _scrimMask.ColorStops.Add(compositor.CreateColorGradientStop(2 / 3f, Color.FromArgb(49, 255, 255, 255)));
            _scrimMask.ColorStops.Add(compositor.CreateColorGradientStop(1, Color.FromArgb(24, 255, 255, 255)));

            var brush = compositor.CreateMaskBrush();
            brush.Source = rows;
            brush.Mask = _scrimMask;

            _scrimClip = compositor.CreateGeometricClip();

            _scrim = compositor.CreateSpriteVisual();
            _scrim.Brush = brush;

            ElementCompositionPreview.SetElementChildVisual(HeaderScrim, _scrim);
        }

        private void UpdateScrim()
        {
            var size = new Vector2(ListHost.ActualSize.X, ListHost.ActualOffset.Y);
            if (size.X <= 0 || size.Y <= 0)
            {
                return;
            }

            if (_scrim == null)
            {
                CreateScrim();
            }

            if (size != _scrimSize)
            {
                _scrimSize = size;

                _scrim.Size = size;
                _scrimSurface.SourceOffset = new Vector2(0, -size.Y);
                _scrimSurface.SourceSize = size;

                _scrimMask.StartPoint = new Vector2(0, size.Y);
                _scrimMask.EndPoint = Vector2.Zero;
            }

            var tabs = GetScrimHole(NavigationRoot);
            var search = GetScrimHole(SearchRoot);

            if (tabs != _scrimTabs || search != _scrimSearch || _scrim.Clip == null)
            {
                _scrimTabs = tabs;
                _scrimSearch = search;

                // Large enough for any size the copy takes.
                using var outer = CanvasGeometry.CreateRectangle(null, 0, 0, 16384, 16384);
                using var inner = CanvasGeometry.CreateRoundedRectangle(null, tabs.X, tabs.Y, tabs.Z, tabs.W, HeaderCardRadius, HeaderCardRadius);
                using var combined = outer.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                using var inner2 = CanvasGeometry.CreateRoundedRectangle(null, search.X, search.Y, search.Z, search.W, HeaderCardRadius, HeaderCardRadius);
                using var combined2 = combined.CombineWith(inner2, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);

                _scrimClip.Geometry = _scrim.Compositor.CreatePathGeometry(new CompositionPath(combined2));
                _scrim.Clip = _scrimClip;
            }
        }

        // Its position and size, which is none while it is hidden.
        private Vector4 GetScrimHole(FrameworkElement element)
        {
            if (element.Visibility == Visibility.Collapsed)
            {
                return Vector4.Zero;
            }

            var origin = element.TransformToVector2(HeaderScrim);
            var size = element.ActualSize;

            return new Vector4(origin.X, origin.Y, size.X, size.Y);
        }

        private void Header_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateScrim();
        }

        // After the layout pass that brings the field or the tabs back.
        private void ScheduleScrim()
        {
            if (_scrimScheduled)
            {
                return;
            }

            _scrimScheduled = true;
            HeaderContent.LayoutUpdated += OnHeaderLayoutUpdated;
        }

        private void OnHeaderLayoutUpdated(object sender, object e)
        {
            _scrimScheduled = false;
            HeaderContent.LayoutUpdated -= OnHeaderLayoutUpdated;

            // Raised for any layout of the window, the page in it or not.
            if (IsLoaded)
            {
                UpdateScrim();
            }
        }

        #endregion

        #region Search

        // Narrower than this the header has no room for the field beside the tabs: it is a button
        // until it is opened, and then takes the tabs' place.
        private const double SearchMinWidth = 480;
        private const double SearchWidth = 240;

        private bool _searchNarrow;
        private bool _searchOpen;

        private void HeaderContent_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var narrow = e.NewSize.Width < SearchMinWidth;
            if (narrow != _searchNarrow)
            {
                _searchNarrow = narrow;
                _searchOpen = false;

                UpdateSearchField();
            }

            UpdateScrim();
        }

        private void UpdateSearchField()
        {
            var text = SearchField.Text.Length > 0;
            var open = !_searchNarrow || _searchOpen || text;

            SearchRoot.Width = _searchNarrow ? double.NaN : SearchWidth;
            SearchRoot.HorizontalAlignment = _searchNarrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            SearchRoot.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

            var closable = _searchNarrow || text;
            SearchClose.Visibility = closable ? Visibility.Visible : Visibility.Collapsed;
            ReloadButton.Visibility = closable ? Visibility.Collapsed : Visibility.Visible;
            SearchButtons.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            NavigationRoot.Visibility = _searchNarrow && open ? Visibility.Collapsed : Visibility.Visible;

            ScheduleScrim();
        }

        public void Search()
        {
            _searchOpen = _searchNarrow;
            UpdateSearchField();

            SearchField.Focus(FocusState.Keyboard);
        }

        private void CloseSearch()
        {
            SearchField.Text = string.Empty;

            // Before the field goes, which would send the focus anywhere.
            if (_searchNarrow)
            {
                SearchButtons.Visibility = Visibility.Visible;
                SearchButton.Focus(FocusState.Programmatic);
            }
            else
            {
                SearchField.Focus(FocusState.Programmatic);
            }

            _searchOpen = false;
            UpdateSearchField();
        }

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            Search();
        }

        private void SearchClose_Click(object sender, RoutedEventArgs e)
        {
            CloseSearch();
        }

        private void SearchField_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape && SearchClose.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                CloseSearch();
            }
        }

        #endregion

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged -= OnViewChanged;
                _scrollViewer.DirectManipulationStarted -= OnDirectManipulation;
                _scrollViewer.DirectManipulationCompleted -= OnDirectManipulation;
                _scrollViewer = null;
            }

            if (ViewModel != null)
            {
                ViewModel.Added.ReadPositionLoaded -= OnReadPositionLoaded;
                ViewModel.InteractionInfoChanged -= OnInteractionInfoChanged;
                ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
                ViewModel.Added.InsertingAtTop -= OnInsertingAtTop;
                ViewModel.InterestsChanged -= OnInterestsChanged;
                ViewModel.AdsLoaded -= OnAdsLoaded;
            }

            if (_window != null)
            {
                _window.Activated -= OnWindowActivated;
                _window = null;
            }

            UpdateReading();

            if (_readPanel != null)
            {
                _readPanel.SizeChanged -= OnPanelSizeChanged;
                _readPanel = null;
            }

            ReleaseEndAnchor();
            DetachPinch();

            if (EndSwitch() && ViewModel != null)
            {
                UpdateRealizedCells();
            }

            if (_pointerPressed != null)
            {
                RemoveHandler(PointerPressedEvent, _pointerPressed);
                RemoveHandler(PointerWheelChangedEvent, _pointerWheelChanged);
                RemoveHandler(KeyDownEvent, _keyDown);
            }

            if (_items is INotifyPropertyChanged items)
            {
                items.PropertyChanged -= OnItemsPropertyChanged;
            }

            _items = null;
        }

        // The panel keeps the first visible row in place, which at the very top is row 0: rows
        // inserted above it would push what is on screen down. For the batch it keeps the last
        // visible row instead, and goes back once the batch is placed, as a page appended at the end
        // must not move the view either. The mode is read when the panel measures, so it is changed
        // only before the first mutation of a batch and after the pass that consumed it.
        private void OnInsertingAtTop(object sender, EventArgs e)
        {
            if (_anchoredToEnd || sender != _items || ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel)
            {
                return;
            }

            _anchoredToEnd = true;
            panel.ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepLastItemInView;

            ScrollingHost.LayoutUpdated += OnAnchorLayoutUpdated;
        }

        private void OnAnchorLayoutUpdated(object sender, object e)
        {
            ReleaseEndAnchor();
        }

        private void ReleaseEndAnchor()
        {
            if (!_anchoredToEnd)
            {
                return;
            }

            _anchoredToEnd = false;
            ScrollingHost.LayoutUpdated -= OnAnchorLayoutUpdated;

            if (ScrollingHost.ItemsPanelRoot is ItemsStackPanel panel)
            {
                panel.ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepItemsInView;
            }
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(NewsViewModel.Items))
            {
                UpdateItems();
            }
        }

        private void OnItemsPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(NewsFeedCollection.State) or nameof(NewsFeedCollection.Count))
            {
                UpdateState();
                UpdateNewPosts();
                SchedulePlaceAds();
            }
            else if (e.PropertyName == nameof(NewsForYouCollection.HasNewPosts))
            {
                UpdateNewPosts();
            }
        }

        // The binding has already put the new list in place: this follows it with the state, and
        // brings a tab back where it was left when a search ends.
        private void UpdateItems()
        {
            var items = ViewModel.Items;
            if (items != _items)
            {
                if (_items is INotifyPropertyChanged previous)
                {
                    previous.PropertyChanged -= OnItemsPropertyChanged;
                }

                if (items is INotifyPropertyChanged next)
                {
                    next.PropertyChanged += OnItemsPropertyChanged;
                }

                _items = items;

                ViewModel.Reads.EndAll();

                _ended = false;
                _wasEmpty = items.Count == 0;
            }

            var showsSearch = ViewModel.IsSearching;
            if (_showsSearch && !showsSearch)
            {
                RestorePosition(ViewModel.SelectedTab);
            }

            _showsSearch = showsSearch;

            UpdateState();
            UpdateNewPosts();
            UpdateSaveInterests();
            SchedulePlaceAds();
        }

        private void UpdateState()
        {
            var state = _items.State;

            // A list fills while still loading only with its first page.
            var empty = _items.Count == 0;
            if (_wasEmpty && !empty && state == NewsFeedState.Loading && !_reveal)
            {
                _reveal = true;
                VisualUtilities.QueueCallbackForCompositionRendered(EndReveal);
            }

            _wasEmpty = empty;

            var loading = state == NewsFeedState.Loading && _items.Count == 0;
            LoadingRing.IsActive = loading;
            LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;

            var ended = state is NewsFeedState.Ended or NewsFeedState.Empty;
            if (ended && !_ended)
            {
                _caughtUp = _random.Next(3);
            }

            _ended = ended;

            if (state is NewsFeedState.Empty or NewsFeedState.Failed)
            {
                EmptyState.Visibility = Visibility.Visible;
                CaughtUp.Visibility = Visibility.Collapsed;

                if (state == NewsFeedState.Failed)
                {
                    ShowEmpty(Strings.ErrorOccurred, null, false, true);
                }
                else if (_showsSearch)
                {
                    ShowEmpty(Strings.SearchEmptyViewTitle2, Strings.SearchEmptyViewFilteredSubtitle2, true, false);
                }
                else if (ViewModel.SelectedTab == NewsFeedTab.Added)
                {
                    ShowEmpty(Strings.NewsEmpty, Strings.NewsAddedEmpty, false, false);
                }
                else
                {
                    ShowEmpty(CaughtUpTitleText(), CaughtUpSubtitleText(), false, false);
                }
            }
            else
            {
                EmptyState.Visibility = Visibility.Collapsed;

                // Search results are one page, with nothing to be caught up on below them.
                if (state == NewsFeedState.Ended && !_showsSearch)
                {
                    CaughtUpTitle.Text = CaughtUpTitleText();
                    CaughtUpSubtitle.Text = CaughtUpSubtitleText();
                    CaughtUp.Visibility = Visibility.Visible;
                }
                else
                {
                    CaughtUp.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void ShowEmpty(string title, string subtitle, bool image, bool retry)
        {
            if (image)
            {
                FindName(nameof(EmptyImage));
            }

            if (EmptyImage != null)
            {
                EmptyImage.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
            }

            EmptyTitle.Text = title;
            EmptySubtitle.Text = subtitle ?? string.Empty;
            EmptySubtitle.Visibility = subtitle != null ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        }

        private string CaughtUpTitleText()
        {
            return _caughtUp switch
            {
                1 => Strings.NewsCaughtUpTitleScroll,
                2 => Strings.NewsCaughtUpTitleHeadlines,
                _ => Strings.NewsCaughtUpTitle
            };
        }

        private string CaughtUpSubtitleText()
        {
            return _caughtUp switch
            {
                1 => Strings.NewsCaughtUpSubtitleScroll,
                2 => Strings.NewsCaughtUpSubtitleHeadlines,
                _ => Strings.NewsCaughtUpSubtitle
            };
        }

        private void OnViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (ViewModel.SelectedTab == NewsFeedTab.Added && !ViewModel.IsSearching)
            {
                if (ScrollingHost.ItemsPanelRoot is ItemsStackPanel panel && panel.FirstVisibleIndex >= 0 && panel.FirstVisibleIndex < ViewModel.Added.Count)
                {
                    ViewModel.SetTopEntry(ViewModel.Added[panel.FirstVisibleIndex]);
                }

                if (_scrollViewer.VerticalOffset < NewerThreshold)
                {
                    _ = ViewModel.Added.LoadNewerAsync();
                }
            }

            // After the read position, which it counts from.
            UpdateNewPosts();

            ViewAds();
            UpdateReads();

            if (!e.IsIntermediate)
            {
                SchedulePlaceAds();
            }
        }

        // Added: New posts while there are newer posts the list does not hold, otherwise how many
        // rows above the screen are newer than the read position. For you: New posts while it offers
        // to start over, wherever the list is.
        private void UpdateNewPosts()
        {
            var count = 0;

            if (!ViewModel.IsSearching && ScrollingHost.ItemsPanelRoot is ItemsStackPanel panel)
            {
                var first = Math.Max(0, panel.FirstVisibleIndex);

                if (ViewModel.SelectedTab == NewsFeedTab.Added)
                {
                    count = ViewModel.Added.HasNewer && ViewModel.Added.Count > 0
                        ? -1
                        : ViewModel.CountUnseen(first);
                }
                else if (ViewModel.ForYou.HasNewPosts)
                {
                    count = -1;
                }
            }

            if (count != 0 && count != _newPostsCount)
            {
                _newPostsText = count < 0
                    ? Strings.NewsNewPosts
                    : string.Format(Strings.NewsNewPostsCount, count);

                NewPostsButton.Content = _newPostsText;
            }

            _newPostsCount = count;
            ShowHideNewPosts(count != 0);
        }

        private void ShowHideNewPosts(bool show)
        {
            if (_newPostsShown == show)
            {
                return;
            }

            _newPostsShown = show;
            NewPostsIsland.Visibility = Visibility.Visible;
            NewPostsIsland.IsHitTestVisible = show;

            var visual = ElementComposition.GetElementVisual(NewPostsIsland);
            var compositor = visual.Compositor;

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0, show ? new Vector3(0.5f, 0.5f, 1) : Vector3.One);
            scale.InsertKeyFrame(1, show ? Vector3.One : new Vector3(0.5f, 0.5f, 1));
            scale.Duration = Constants.FastAnimation;

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, show ? 0 : 1);
            opacity.InsertKeyFrame(1, show ? 1 : 0);
            opacity.Duration = Constants.FastAnimation;

            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", opacity);

            batch.End();
            batch.Completed += OnNewPostsAnimationCompleted;

            _newPostsBatch = batch;
        }

        private void OnNewPostsAnimationCompleted(object sender, CompositionBatchCompletedEventArgs args)
        {
            if (sender is CompositionScopedBatch batch)
            {
                batch.Completed -= OnNewPostsAnimationCompleted;
            }

            if (sender == _newPostsBatch)
            {
                _newPostsBatch = null;

                if (!_newPostsShown)
                {
                    NewPostsIsland.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void NewPostsIsland_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var visual = ElementComposition.GetElementVisual(NewPostsIsland);
            visual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        }

        // For you starts over, with nothing of the old list to scroll back to.
        private void NewPosts_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel.SelectedTab == NewsFeedTab.ForYou)
            {
                ViewModel.Reload();
            }
            else if (ViewModel.Added.HasNewer)
            {
                ViewModel.Added.ShowNewest();
            }
            else
            {
                ScrollToTop();
            }
        }

        private void ScrollToTop()
        {
            _scrollViewer?.ChangeView(null, 0, null);
        }

        private void OnReadPositionLoaded(object sender, NewsFeedEntry entry)
        {
            ViewModel.SetTopEntry(entry);

            if (ViewModel.Items == ViewModel.Added)
            {
                ScrollingHost.ScrollIntoView(entry, ScrollIntoViewAlignment.Leading);
            }

            // The read post opens at the top, with nothing above it to scroll up into yet.
            _ = ViewModel.Added.LoadNewerAsync();
        }

        private void OnInteractionInfoChanged(object sender, NewsFeedEntry entry)
        {
            if (ScrollingHost.ContainerFromItem(entry) is SelectorItem container && container.ContentTemplateRoot is NewsMessageCell cell)
            {
                cell.UpdateInteractionInfo();
            }
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.ItemContainer.ContentTemplateRoot is NewsInterestsCell interests)
            {
                if (!args.InRecycleQueue)
                {
                    UpdateInterests(args.ItemContainer, interests);

                    if (_reveal && args.ItemIndex < RevealRows)
                    {
                        Reveal(args.ItemContainer, args.ItemIndex);
                    }
                }

                args.Handled = true;
                return;
            }

            if (args.ItemContainer.ContentTemplateRoot is not NewsMessageCell cell)
            {
                return;
            }

            if (args.InRecycleQueue)
            {
                cell.AdLabelClick -= OnAdLabelClick;
                cell.MoreClick -= OnMoreClick;
                cell.Recycle();
                return;
            }

            if (args.Item is NewsFeedEntry entry)
            {
                // In case the container held the interests block, which may have been collapsed.
                if (args.ItemContainer.Visibility == Visibility.Collapsed)
                {
                    args.ItemContainer.Visibility = Visibility.Visible;
                }

                cell.AdLabelClick -= OnAdLabelClick;
                cell.MoreClick -= OnMoreClick;
                cell.MoreClick += OnMoreClick;

                if (entry.IsSponsored)
                {
                    cell.AdLabelClick += OnAdLabelClick;
                }

                cell.UpdateEntry(ViewModel, entry, ViewModel.Layout);

                if (_reveal && args.ItemIndex < RevealRows)
                {
                    Reveal(args.ItemContainer, args.ItemIndex);
                }
            }

            args.Handled = true;
        }

        private void EndReveal()
        {
            _reveal = false;
        }

        private static void Reveal(UIElement container, int index)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(container, true);

            var visual = ElementComposition.GetElementVisual(container);
            var compositor = visual.Compositor;

            var delay = TimeSpan.FromMilliseconds(index * 30);

            var translation = compositor.CreateScalarKeyFrameAnimation();
            translation.InsertKeyFrame(0, 24);
            translation.InsertKeyFrame(1, 0);
            translation.Duration = Constants.SoftAnimation;
            translation.DelayTime = delay;
            translation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, 0);
            opacity.InsertKeyFrame(1, 1);
            opacity.Duration = Constants.SoftAnimation;
            opacity.DelayTime = delay;
            opacity.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Translation.Y", translation);
            visual.StartAnimation("Opacity", opacity);
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not NewsFeedEntry { IsInterests: false } entry)
            {
                return;
            }

            var container = ScrollingHost.ContainerFromItem(entry) as SelectorItem;
            var cell = container?.ContentTemplateRoot as NewsMessageCell;

            if (cell != null && cell.HandleClick())
            {
                return;
            }

            if (entry.IsSponsored)
            {
                ViewModel.OpenAd(entry, false);
            }
            // A cut post shows the rest of itself when its text is clicked, before it opens.
            else if (cell == null || !IsTextPressed(cell) || !ShowMore(container, cell))
            {
                ViewModel.Open(entry);
            }
        }

        private void OnMoreClick(object sender, NewsFeedEntry entry)
        {
            if (sender is NewsMessageCell cell && ScrollingHost.ContainerFromItem(entry) is SelectorItem container)
            {
                ShowMore(container, cell);
            }
        }

        // The row takes its new height at once, and is cropped from the old one to it while the rows
        // below move down along with its bottom, as in a layout switch.
        private bool ShowMore(SelectorItem container, NewsMessageCell cell)
        {
            if (EndSwitch())
            {
                ScrollingHost.UpdateLayout();
            }

            if (ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel || _scrollViewer == null || panel.FirstCacheIndex < 0)
            {
                return cell.ShowMore();
            }

            var index = ScrollingHost.IndexFromContainer(container);
            var height = (double)container.ActualSize.Y;
            var top = container.ActualOffset.Y - _scrollViewer.VerticalOffset;

            if (index < 0 || !cell.ShowMore())
            {
                return false;
            }

            ScrollingHost.UpdateLayout();

            var offset = _scrollViewer.VerticalOffset;
            var viewport = _scrollViewer.ViewportHeight;

            var newTop = container.ActualOffset.Y - offset;
            var newHeight = (double)container.ActualSize.Y;

            var above = top - newTop;
            var below = top + height - newTop - newHeight;

            var batch = ElementComposition.GetElementVisual(panel).Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            cell.AnimateLayout(container, above, height);

            for (int i = panel.FirstCacheIndex; i <= panel.LastCacheIndex; i++)
            {
                if (i == index || ScrollingHost.ContainerFromIndex(i) is not SelectorItem row)
                {
                    continue;
                }

                var shift = i < index ? above : below;
                var rowTop = row.ActualOffset.Y - offset;
                var rowHeight = (double)row.ActualSize.Y;

                if (Math.Abs(shift) < 0.5 || (!IsSwitchVisible(rowTop, rowHeight, viewport) && !IsSwitchVisible(rowTop + shift, rowHeight, viewport)))
                {
                    continue;
                }

                if (row.ContentTemplateRoot is NewsMessageCell other)
                {
                    other.AnimateLayout(row, shift, rowHeight);
                }
                else
                {
                    AnimateMove(row, shift);
                }
            }

            if (CaughtUp.Visibility == Visibility.Visible && Math.Abs(below) >= 0.5)
            {
                AnimateMove(CaughtUp, below);
            }

            _switchBatch = batch;
            _switchBatch.Completed += OnShowMoreCompleted;
            batch.End();

            return true;
        }

        private void OnShowMoreCompleted(object sender, CompositionBatchCompletedEventArgs args)
        {
            EndSwitch();
        }

        private bool IsTextPressed(NewsMessageCell cell)
        {
            return _pressed is not Point point || cell.IsTextAt(this, point);
        }

        private NewsMessageCell GetCell(NewsFeedEntry entry)
        {
            return (ScrollingHost.ContainerFromItem(entry) as SelectorItem)?.ContentTemplateRoot as NewsMessageCell;
        }

        // The one row with text selected, as a selection anywhere clears any other.
        private bool TryCopySelection()
        {
            if (ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstCacheIndex < 0)
            {
                return false;
            }

            for (int i = panel.FirstCacheIndex; i <= panel.LastCacheIndex; i++)
            {
                if (ScrollingHost.ContainerFromIndex(i) is SelectorItem { ContentTemplateRoot: NewsMessageCell { HasSelection: true } cell })
                {
                    cell.CopySelection();
                    return true;
                }
            }

            return false;
        }

        private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            var container = (args.OriginalSource as DependencyObject)?.GetParentOrSelf<SelectorItem>();
            if (container == null || ScrollingHost.ItemFromContainer(container) is not NewsFeedEntry entry || entry.IsInterests)
            {
                return;
            }
            else if (entry.IsSponsored)
            {
                CreateAdMenu(entry).ShowAt(container, args);
                return;
            }

            var flyout = new MenuFlyout();

            if (GetCell(entry) is NewsMessageCell { HasSelection: true } cell)
            {
                flyout.CreateFlyoutItem(cell.CopySelection, Strings.Copy, Icons.Copy, VirtualKey.C, VirtualKeyModifiers.Control);
                flyout.CreateFlyoutSeparator();
            }

            // Only recommendations take feedback: Added is the user's own channels.
            if (entry.Recommendation != null)
            {
                flyout.CreateFlyoutItem(ViewModel.MarkInteresting, entry, Strings.NewsInteresting, Icons.ThumbLike);
                flyout.CreateFlyoutItem(ViewModel.MarkNotInterested, entry, Strings.NewsNotInterested, Icons.ThumbDislike);
                flyout.CreateFlyoutSeparator();
            }

            flyout.CreateFlyoutItem(ViewModel.Share, entry, Strings.ShareFile, Icons.Share);
            flyout.CreateFlyoutItem(ViewModel.CopyLink, entry, Strings.CopyLink, Icons.Link);

            flyout.ShowAt(container, args);
        }

        #region Sponsored

        private bool _placeAdsScheduled;

        // The list's posts and their containers, filled only while ads are placed.
        private readonly List<NewsFeedEntry> _posts = new();
        private readonly List<SelectorItem> _postContainers = new();

        private void OnAdsLoaded(object sender, EventArgs e)
        {
            SchedulePlaceAds();
        }

        // After the list has laid out what changed: it goes by the rows' places.
        private void SchedulePlaceAds()
        {
            if (_placeAdsScheduled)
            {
                return;
            }

            _placeAdsScheduled = true;
            this.PostOnUIThread(OnListUpdated, true);
        }

        private void OnListUpdated()
        {
            _placeAdsScheduled = false;

            PlaceAds();
            UpdateReads();
        }

        /// <summary>
        /// Puts the list's waiting ads among its posts, as many as fit. The first goes after
        /// <see cref="NewsSponsoredQueue.FirstAfter"/> posts, each next one at least
        /// <see cref="NewsSponsoredQueue.Between"/> posts and two screens after the one before it,
        /// and only where it cannot be seen arriving: after a post that goes on below the screen, or
        /// one not laid out yet. A feed that ends before the first ad has it at its end. Out of ads,
        /// more are asked for once the last one is reached.
        /// </summary>
        private void PlaceAds()
        {
            var viewModel = ViewModel;
            if (viewModel == null || viewModel.IsSearching || _scrollViewer == null)
            {
                return;
            }

            var items = viewModel.Items;
            var queue = viewModel.GetAds(items);
            var screen = _scrollViewer.ViewportHeight;

            if (queue == null || items.Count == 0 || items.State == NewsFeedState.Failed || screen <= 0 || ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel)
            {
                return;
            }

            if (queue.Pending.Count > 0 || queue.CanLoad)
            {
                PlaceAds(items, queue, panel, screen);
            }

            ViewAds();
        }

        private void PlaceAds(NewsFeedCollection items, NewsSponsoredQueue queue, ItemsStackPanel panel, double screen)
        {
            var ended = items.State == NewsFeedState.Ended;
            var lastLaidOut = -1;
            var known = 0d;
            var knownCount = 0;

            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                if (entry.IsInterests || entry.IsSponsored)
                {
                    continue;
                }

                SelectorItem container = null;

                // Only these have a container: asking for the others' is a call each.
                if (i >= panel.FirstCacheIndex && i <= panel.LastCacheIndex)
                {
                    container = ScrollingHost.ContainerFromIndex(i) as SelectorItem;

                    if (container != null && container.ActualSize.Y > 0)
                    {
                        entry.Height = container.ActualSize.Y;
                        lastLaidOut = _posts.Count;
                    }
                    else
                    {
                        container = null;
                    }
                }

                if (entry.Height > 0)
                {
                    known += entry.Height;
                    knownCount++;
                }

                _posts.Add(entry);
                _postContainers.Add(container);
            }

            // A post never laid out counts as long as an average one.
            var estimate = knownCount > 0 ? known / knownCount : screen / 4;

            while (queue.Pending.Count > 0)
            {
                var last = queue.LastPlaced;
                var lastIndex = IndexOfPost(last);

                // Its post left the feed: there is nothing to count from.
                if (last != null && lastIndex < 0)
                {
                    break;
                }

                var from = lastIndex + (last == null ? queue.FirstAfter : queue.Between);

                // After the first ad, an ad stands between posts, never at the feed's end.
                var end = last != null && ended ? _posts.Count - 1 : _posts.Count;

                var anchor = -1;
                var gap = 0d;

                for (int k = lastIndex + 1; k < end; k++)
                {
                    var container = _postContainers[k];
                    var below = container == null && k > lastLaidOut;

                    // The distance after an ad is measured, so it waits for its posts' layout.
                    if (below && last != null)
                    {
                        break;
                    }

                    gap += _posts[k].Height > 0 ? _posts[k].Height : estimate;

                    if (k < from || (last != null && gap < 2 * screen))
                    {
                        continue;
                    }

                    // Not where it would be seen arriving, nor behind the user.
                    if (container != null ? GetBottom(container) < screen : !below)
                    {
                        continue;
                    }

                    anchor = k;
                    break;
                }

                if (anchor < 0 && last == null && ended)
                {
                    anchor = Math.Min(from, _posts.Count - 1);
                }

                if (anchor < 0)
                {
                    break;
                }

                var ad = queue.Pending[0];
                queue.Pending.RemoveAt(0);

                ad.After = _posts[anchor];
                queue.Placed.Add(ad);

                items.Insert(items.IndexOf(ad.After) + 1, ad);
            }

            if (queue.CanLoad)
            {
                var last = queue.LastPlaced;
                if (last == null || (IndexOfPost(last) <= lastLaidOut && !ended))
                {
                    queue.Load();
                }
            }

            _posts.Clear();
            _postContainers.Clear();
        }

        // The post an ad stands after, whose row is replaced when the post is edited.
        private int IndexOfPost(NewsFeedEntry ad)
        {
            if (ad == null)
            {
                return -1;
            }

            var after = ad.After;

            for (int i = 0; i < _posts.Count; i++)
            {
                if (_posts[i] == after || _posts[i].Contains(after.Newest.ChatId, after.Newest.Id))
                {
                    ad.After = _posts[i];
                    return i;
                }
            }

            return -1;
        }

        private double GetBottom(UIElement container)
        {
            var point = container.TransformToVisual(_scrollViewer).TransformPoint(new Point(0, container.ActualSize.Y));
            return point.Y;
        }

        // An ad at least half on screen, not counting what shows under the header, is viewed, once.
        private void ViewAds()
        {
            var queue = ViewModel.IsSearching ? null : ViewModel.GetAds(ViewModel.Items);
            if (queue == null)
            {
                return;
            }

            foreach (var entry in queue.Placed)
            {
                if (entry.IsViewed || ScrollingHost.ContainerFromItem(entry) is not SelectorItem container)
                {
                    continue;
                }

                var height = container.ActualSize.Y;
                if (height <= 0)
                {
                    continue;
                }

                var end = GetBottom(container);
                var visible = Math.Min(_scrollViewer.ViewportHeight, end) - Math.Max(0, end - height);

                if (visible * 2 >= height)
                {
                    ViewModel.ViewAd(entry);
                }
            }
        }

        private void OnAdLabelClick(object sender, NewsFeedEntry entry)
        {
            CreateAdMenu(entry).ShowAt(sender as FrameworkElement);
        }

        private MenuFlyout CreateAdMenu(NewsFeedEntry entry)
        {
            var sponsored = entry.Sponsored;
            var flyout = new MenuFlyout();

            var info = new MenuFlyoutSubItem
            {
                Text = Strings.SponsoredMessageSponsorReportable,
                Icon = MenuFlyoutHelper.CreateIcon(Icons.Megaphone)
            };

            if (!string.IsNullOrEmpty(sponsored.Sponsor.Url))
            {
                info.CreateFlyoutItem(ViewModel.OpenAd, entry, GetDisplayUrl(sponsored.Sponsor.Url), Icons.Link);
            }

            if (!string.IsNullOrEmpty(sponsored.Sponsor.Info))
            {
                info.CreateFlyoutItem(ViewModel.CopyAdInfo, sponsored.Sponsor.Info, sponsored.Sponsor.Info, Icons.Megaphone);
            }

            if (!string.IsNullOrEmpty(sponsored.AdditionalInfo))
            {
                info.CreateFlyoutItem(ViewModel.CopyAdInfo, sponsored.AdditionalInfo, sponsored.AdditionalInfo, Icons.Info);
            }

            if (info.Items.Count > 0)
            {
                flyout.Items.Add(info);
                flyout.CreateFlyoutSeparator();
            }

            flyout.CreateFlyoutItem(ViewModel.CopyAd, entry, Strings.Copy, Icons.Copy);
            flyout.CreateFlyoutItem(ViewModel.ShowAboutAds, Strings.AboutRevenueSharingAds, Icons.Info);

            if (sponsored.CanBeReported)
            {
                flyout.CreateFlyoutItem(ViewModel.ReportAd, entry, Strings.ReportAd, Icons.HandRight);
            }

            return flyout;
        }

        // The whole link, without its scheme.
        private static string GetDisplayUrl(string url)
        {
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return url.Substring(8);
            }
            else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                return url.Substring(7);
            }

            return url;
        }

        #endregion

        #region Reads

        private WindowContext _window;
        private ItemsStackPanel _readPanel;

        private PointerEventHandler _pointerWheelChanged;
        private KeyEventHandler _keyDown;

        // By a popup, the viewer or anything else over the whole window.
        private bool _covered;

        public void Activate(INavigationService navigationService)
        {
        }

        public void Deactivate(bool navigating)
        {
        }

        public void PopupOpened()
        {
            _covered = true;
            UpdateReading();
        }

        public void PopupClosed()
        {
            _covered = false;
            UpdateReading();
        }

        private void OnWindowActivated(object sender, WindowActivatedEventArgs e)
        {
            UpdateReading();
        }

        private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            ViewModel?.Reads.OnInput();
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            _pressed = null;

            ViewModel?.Reads.OnInput();

            if (e.Key == VirtualKey.C && WindowContext.KeyModifiers(VirtualKeyModifiers.Control) && TryCopySelection())
            {
                e.Handled = true;
            }
        }

        // Neither a pan of the touchpad nor one that goes on after its press raises pointer events.
        private void OnDirectManipulation(object sender, object e)
        {
            ViewModel?.Reads.OnInput();
        }

        private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateReads();
        }

        // The posts are read while News is loaded and not covered, in the active window.
        private void UpdateReading()
        {
            if (ViewModel == null)
            {
                return;
            }

            ViewModel.Reads.SetActive(_window != null && _window.IsActive && !_covered);
            UpdateReads();
        }

        /// <summary>
        /// Tells what is on screen: as the list scrolls, and as its rows come, go or change height,
        /// all of which resize its panel.
        /// </summary>
        private void UpdateReads()
        {
            if (ViewModel is not NewsViewModel { Reads: { IsActive: true } reads } || _scrollViewer == null || ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel)
            {
                return;
            }

            if (_readPanel != panel)
            {
                if (_readPanel != null)
                {
                    _readPanel.SizeChanged -= OnPanelSizeChanged;
                }

                _readPanel = panel;
                _readPanel.SizeChanged += OnPanelSizeChanged;
            }

            var items = ViewModel.Items;
            var offset = _scrollViewer.VerticalOffset;
            var viewport = _scrollViewer.ViewportHeight;

            reads.BeginUpdate();

            if (panel.FirstVisibleIndex >= 0)
            {
                var last = Math.Min(panel.LastVisibleIndex, items.Count - 1);

                for (int i = panel.FirstVisibleIndex; i <= last; i++)
                {
                    var entry = items[i];
                    entry.IsSeen = true;

                    if (entry.IsInterests || entry.IsSponsored)
                    {
                        continue;
                    }

                    if (ScrollingHost.ContainerFromIndex(i) is not SelectorItem container || container.ContentTemplateRoot is not NewsMessageCell cell)
                    {
                        continue;
                    }

                    var height = container.ActualSize.Y;
                    var start = container.ActualOffset.Y - offset;
                    var top = Math.Max(0, -start);
                    var bottom = Math.Min(height, viewport - start);

                    if (bottom > top)
                    {
                        reads.Show(entry, cell.IsWhole, top, bottom, height, viewport);
                    }
                }
            }

            reads.EndUpdate();
        }

        #endregion

        #region Interests

        // Under the list's last row, and the Save button's height and gap over it while it shows.
        private const double ListSpacing = 16;
        private const double SaveInterestsHeight = 48 + 16;

        private double ListBottom => ListSpacing + (_saveInterestsShown ? SaveInterestsHeight : 0);

        private bool _saveInterestsShown;
        private CompositionScopedBatch _saveInterestsBatch;

        private void OnInterestsChanged(object sender, EventArgs e)
        {
            var entry = ViewModel.ForYou.Interests;
            if (entry != null && ScrollingHost.ContainerFromItem(entry) is SelectorItem { ContentTemplateRoot: NewsInterestsCell cell } container)
            {
                UpdateInterests(container, cell);
            }

            UpdateSaveInterests();
        }

        // The block takes no room until there is something in it: the categories, or Retry.
        private void UpdateInterests(SelectorItem container, NewsInterestsCell cell)
        {
            var viewModel = ViewModel;

            container.Visibility = viewModel.InterestCategories.Count > 0 || viewModel.HasInterestsFailed
                ? Visibility.Visible
                : Visibility.Collapsed;

            cell.UpdateInterests(viewModel);
        }

        private void UpdateSaveInterests()
        {
            var viewModel = ViewModel;
            if (viewModel == null)
            {
                return;
            }

            var saving = viewModel.IsSavingInterests;

            SaveInterestsCount.Text = viewModel.SelectedInterestCount.ToString();
            SaveInterestsContent.Opacity = saving ? 0 : 1;
            SaveInterestsRing.IsActive = saving;
            SaveInterestsRing.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;

            AutomationProperties.SetName(SaveInterestsButton, string.Format("{0}, {1}", Strings.NewsSaveInterests, viewModel.SelectedInterestCount));

            ShowHideSaveInterests(viewModel.CanSaveInterests);
        }

        private void ShowHideSaveInterests(bool show)
        {
            if (_saveInterestsShown == show)
            {
                return;
            }

            _saveInterestsShown = show;
            SaveInterestsIsland.Visibility = Visibility.Visible;
            SaveInterestsIsland.IsHitTestVisible = show;

            var padding = ScrollingHost.Padding;
            ScrollingHost.Padding = new Thickness(padding.Left, padding.Top, padding.Right, ListBottom);

            var visual = ElementComposition.GetElementVisual(SaveInterestsIsland);
            var compositor = visual.Compositor;

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0, show ? new Vector3(0.5f, 0.5f, 1) : Vector3.One);
            scale.InsertKeyFrame(1, show ? Vector3.One : new Vector3(0.5f, 0.5f, 1));
            scale.Duration = Constants.FastAnimation;

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, show ? 0 : 1);
            opacity.InsertKeyFrame(1, show ? 1 : 0);
            opacity.Duration = Constants.FastAnimation;

            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", opacity);

            batch.End();
            batch.Completed += OnSaveInterestsAnimationCompleted;

            _saveInterestsBatch = batch;
        }

        private void OnSaveInterestsAnimationCompleted(object sender, CompositionBatchCompletedEventArgs args)
        {
            if (sender is CompositionScopedBatch batch)
            {
                batch.Completed -= OnSaveInterestsAnimationCompleted;
            }

            if (sender == _saveInterestsBatch)
            {
                _saveInterestsBatch = null;

                if (!_saveInterestsShown)
                {
                    SaveInterestsIsland.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void SaveInterestsIsland_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            var visual = ElementComposition.GetElementVisual(SaveInterestsIsland);
            visual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        }

        private void SaveInterests_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.SaveInterests();
        }

        #endregion

        // Raised before the selection moves, so a click on the open tab still finds it selected.
        private void Navigation_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (ViewModel != null && Navigation.Items.IndexOf(e.ClickedItem) == (int)ViewModel.SelectedTab)
            {
                ScrollToTop();
            }
        }

        private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ViewModel == null || Navigation.SelectedIndex < 0)
            {
                return;
            }

            var tab = (NewsFeedTab)Navigation.SelectedIndex;
            if (tab == ViewModel.SelectedTab)
            {
                return;
            }

            SlideToTab(tab);
        }

        private void SelectTab(NewsFeedTab tab)
        {
            // A search shows the same results from either tab: each tab keeps the position it had
            // when the search began.
            if (ViewModel.IsSearching)
            {
                ViewModel.SelectedTab = tab;
                return;
            }

            SavePosition(ViewModel.SelectedTab);

            // Swaps ItemsSource through the binding before returning.
            ViewModel.SelectedTab = tab;

            RestorePosition(tab);
        }

        #region Slide

        // The gap between the list that leaves and the one that comes in.
        private const float SlideSpacing = 72;

        private SpriteVisual _ghost;
        private CompositionBrush _ghostBrush;
        private CompositionScopedBatch _slideBatch;

        private bool _sliding;

        /// <summary>
        /// Switches tab with the old list, as a frozen copy, and the new one moving sideways
        /// together. The copy is only taken once a frame has been rendered: until then the list
        /// stays as it is.
        /// </summary>
        private void SlideToTab(NewsFeedTab tab)
        {
            // The frame under way brings the tab that is selected by then.
            if (_sliding)
            {
                return;
            }

            var size = ListContent.ActualSize;
            if (size.X < 1 || size.Y < 1 || ViewModel.IsSearching || _scrollViewer == null || !PowerSavingPolicy.AreSmoothTransitionsEnabled)
            {
                SelectTab(tab);
                return;
            }

            // The rows render under the header too.
            var top = ListHost.ActualOffset.Y;

            _sliding = true;
            _ghostBrush = BootStrapper.Current.Compositor.CreateRedirectBrush(ListContent, new Vector2(0, -top), new Vector2(size.X, size.Y + top), true);

            VisualUtilities.QueueCallbackForCompositionRendered(OnGhostRendered);
        }

        private void OnGhostRendered()
        {
            _sliding = false;

            var brush = _ghostBrush;
            _ghostBrush = null;

            var tab = (NewsFeedTab)Navigation.SelectedIndex;
            if (ViewModel == null || tab < 0 || tab == ViewModel.SelectedTab)
            {
                ReleaseGhost(brush);
                return;
            }

            var searching = ViewModel.IsSearching;
            var next = tab > ViewModel.SelectedTab;

            SelectTab(tab);

            if (searching || _scrollViewer == null)
            {
                ReleaseGhost(brush);
                return;
            }

            var size = ListContent.ActualSize;
            var top = ListHost.ActualOffset.Y;

            var visual = ElementComposition.GetElementVisual(ListContent);
            var compositor = visual.Compositor;

            if (_ghost == null)
            {
                _ghost = compositor.CreateSpriteVisual();

                ElementCompositionPreview.SetElementChildVisual(Ghost, _ghost);
                ElementCompositionPreview.SetIsTranslationEnabled(ListContent, true);
            }

            ReleaseGhost(_ghost.Brush);

            _ghost.Brush = brush;
            _ghost.Size = new Vector2(size.X, size.Y + top);

            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            var slideIn = compositor.CreateScalarKeyFrameAnimation();
            slideIn.InsertKeyFrame(0, next ? size.X + SlideSpacing : -size.X - SlideSpacing);
            slideIn.InsertKeyFrame(1, 0);
            slideIn.Duration = Constants.SoftAnimation;

            var slideOut = compositor.CreateVector3KeyFrameAnimation();
            slideOut.InsertKeyFrame(0, new Vector3(0, -top, 0));
            slideOut.InsertKeyFrame(1, new Vector3(next ? -size.X - SlideSpacing : size.X + SlideSpacing, -top, 0));
            slideOut.Duration = Constants.SoftAnimation;

            visual.StartAnimation("Translation.X", slideIn);
            _ghost.StartAnimation("Offset", slideOut);

            batch.End();
            batch.Completed += OnSlideCompleted;

            _slideBatch = batch;
        }

        private void OnSlideCompleted(object sender, CompositionBatchCompletedEventArgs args)
        {
            if (sender is CompositionScopedBatch batch)
            {
                batch.Completed -= OnSlideCompleted;
            }

            if (sender == _slideBatch)
            {
                _slideBatch = null;

                var brush = _ghost.Brush;
                _ghost.Brush = null;

                ReleaseGhost(brush);
            }
        }

        // The copy is a texture as large as the list.
        private static void ReleaseGhost(CompositionBrush brush)
        {
            if (brush is CompositionSurfaceBrush { Surface: CompositionVisualSurface surface })
            {
                surface.Dispose();
            }

            brush?.Dispose();
        }

        #endregion

        private void SearchField_TextChanged(object sender, TextChangedEventArgs e)
        {
            // The tab is still the list shown until the search is sent.
            if (!ViewModel.IsSearching && ViewModel.Query.Length == 0)
            {
                SavePosition(ViewModel.SelectedTab);
            }

            ViewModel.Query = SearchField.Text;
            UpdateSearchField();
        }

        private void SavePosition(NewsFeedTab tab)
        {
            _positions[(int)tab] = ListViewPersistenceHelper.GetRelativeScrollPosition(ScrollingHost, ItemToKey);
        }

        private void RestorePosition(NewsFeedTab tab)
        {
            var position = _positions[(int)tab];
            if (position != null)
            {
                _ = ListViewPersistenceHelper.SetRelativeScrollPositionAsync(ScrollingHost, position, KeyToItem);
            }
        }

        private string ItemToKey(object item)
        {
            var index = ViewModel.Items.IndexOf(item as NewsFeedEntry);
            return index != -1 ? index.ToString() : string.Empty;
        }

        private IAsyncOperation<object> KeyToItem(string key)
        {
            return AsyncInfo.Run(token =>
            {
                object item = null;
                if (int.TryParse(key, out var index) && index < ViewModel.Items.Count)
                {
                    item = ViewModel.Items[index];
                }

                return Task.FromResult(item);
            });
        }

        private void Reload_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.Reload();
        }

        private void Reload_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            args.Handled = true;
            ViewModel.Reload();
        }

        private void Layout_Click(object sender, RoutedEventArgs e)
        {
            SetLayout(ViewModel.Layout == NewsLayout.Compact ? NewsLayout.Expanded : NewsLayout.Compact);
        }

        private void SetLayout(NewsLayout layout)
        {
            if (ViewModel.Layout == layout)
            {
                return;
            }

            ViewModel.ResetHeights();
            SwitchLayout(layout);
            UpdateLayoutButton();
        }

        #region Pinch

        // A pinch out to this scale, or in to its inverse, switches the layout. The list follows the
        // fingers that far, and gives at most this much more of it past that.
        private const float PinchScale = 1.25f;
        private const float PinchOvershoot = 0.0625f;

        // Once it has switched, a pinch has to come back to this share of the way before it can
        // again, so that one held there does not flicker between the layouts.
        private const double PinchRearm = 0.5;

        private InteractionTracker _pinchTracker;
        private WeakInteractionTrackerOwner _pinchOwner;
        private VisualInteractionSource _pinchSource;
        private PointerEventHandler _pinchPressed;

        private ExpressionAnimation _pinchAnimation;

        private bool _pinching;
        private bool _pinchArmed;

        private void AttachPinch()
        {
            if (_pinchTracker == null)
            {
                var compositor = BootStrapper.Current.Compositor;

                // Not the content, which the pinch scales.
                var hitTest = compositor.CreateSpriteVisual();
                hitTest.Brush = compositor.CreateColorBrush(Colors.Transparent);
                hitTest.RelativeSizeAdjustment = Vector2.One;

                ElementCompositionPreview.SetElementChildVisual(ListRoot, hitTest);

                _pinchSource = VisualInteractionSource.Create(hitTest);
                _pinchSource.ManipulationRedirectionMode = VisualInteractionSourceRedirectionMode.CapableTouchpadOnly;
                _pinchSource.ScaleSourceMode = InteractionSourceMode.EnabledWithInertia;
                _pinchSource.ScaleChainingMode = InteractionChainingMode.Never;

                _pinchOwner = new WeakInteractionTrackerOwner();

                _pinchTracker = InteractionTracker.CreateWithOwner(compositor, _pinchOwner);
                _pinchTracker.InteractionSources.Add(_pinchSource);

                _pinchTracker.MinScale = 0.1f;
                _pinchTracker.MaxScale = 10;

                var neutral = InteractionTrackerInertiaRestingValue.Create(compositor);
                neutral.Condition = compositor.CreateExpressionAnimation("true");
                neutral.RestingValue = compositor.CreateExpressionAnimation("1");

                // A List, not an array, which NativeAOT cannot marshal.
                _pinchTracker.ConfigureScaleInertiaModifiers(new List<InteractionTrackerInertiaModifier> { neutral });

                _pinchAnimation = compositor.CreateExpressionAnimation("tracker.Scale > limit ? limit * (1 + give * (tracker.Scale - limit) / (tracker.Scale + limit * (limit - 2))) : tracker.Scale * limit < 1 ? 1 / (limit * (1 + give * (1 / tracker.Scale - limit) / (1 / tracker.Scale + limit * (limit - 2)))) : tracker.Scale");
                _pinchAnimation.SetReferenceParameter("tracker", _pinchTracker);
                _pinchAnimation.SetScalarParameter("limit", PinchScale);
                _pinchAnimation.SetScalarParameter("give", PinchOvershoot);
            }

            _pinchOwner.InteractingStateEntered += OnPinchInteractingStateEntered;
            _pinchOwner.InertiaStateEntered += OnPinchInertiaStateEntered;
            _pinchOwner.IdleStateEntered += OnPinchIdleStateEntered;
            _pinchOwner.ValuesChanged += OnPinchValuesChanged;

            ListRoot.AddHandler(PointerPressedEvent, _pinchPressed ??= new PointerEventHandler(OnPinchPointerPressed), true);
        }

        private void DetachPinch()
        {
            if (_pinchTracker == null)
            {
                return;
            }

            _pinchOwner.InteractingStateEntered -= OnPinchInteractingStateEntered;
            _pinchOwner.InertiaStateEntered -= OnPinchInertiaStateEntered;
            _pinchOwner.IdleStateEntered -= OnPinchIdleStateEntered;
            _pinchOwner.ValuesChanged -= OnPinchValuesChanged;

            ListRoot.RemoveHandler(PointerPressedEvent, _pinchPressed);

            EndPinch();
        }

        // The touchpad reaches the tracker on its own.
        private void OnPinchPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            {
                try
                {
                    _pinchSource.TryRedirectForManipulation(e.GetCurrentPoint(ListRoot));
                }
                catch { }
            }
        }

        private void OnPinchInteractingStateEntered(InteractionTracker sender, InteractionTrackerInteractingStateEnteredArgs args)
        {
            _pinching = true;
            _pinchArmed = true;

            ViewModel?.Reads.OnInput();

            var size = ListContent.ActualSize;

            var visual = ElementComposition.GetElementVisual(ListContent);
            visual.CenterPoint = new Vector3(size.X / 2, size.Y / 2, 0);
            visual.StartAnimation("Scale.X", _pinchAnimation);
            visual.StartAnimation("Scale.Y", _pinchAnimation);
        }

        private void OnPinchInertiaStateEntered(InteractionTracker sender, InteractionTrackerInertiaStateEnteredArgs args)
        {
            _pinching = false;
        }

        private void OnPinchIdleStateEntered(InteractionTracker sender, InteractionTrackerIdleStateEnteredArgs args)
        {
            EndPinch();
        }

        private void EndPinch()
        {
            _pinching = false;

            var visual = ElementComposition.GetElementVisual(ListContent);
            visual.StopAnimation("Scale.X");
            visual.StopAnimation("Scale.Y");
            visual.Scale = Vector3.One;
        }

        // Out expands and in compacts: a pinch toward the layout shown only scales the list.
        private void OnPinchValuesChanged(InteractionTracker sender, InteractionTrackerValuesChangedArgs args)
        {
            if (!_pinching || ViewModel == null || _scrollViewer == null)
            {
                return;
            }

            // As far out as in, in the ratio between the fingers.
            var progress = Math.Log(args.Scale) / Math.Log(PinchScale);

            if (!_pinchArmed)
            {
                _pinchArmed = Math.Abs(progress) <= PinchRearm;
            }
            else if (Math.Abs(progress) >= 1)
            {
                _pinchArmed = false;
                SetLayout(progress > 0 ? NewsLayout.Expanded : NewsLayout.Compact);
            }
        }

        #endregion

        // Shows the layout a click switches to.
        private void UpdateLayoutButton()
        {
            var label = ViewModel.Layout == NewsLayout.Compact
                ? Strings.NewsExpanded
                : Strings.NewsCompact;

            LayoutButton.Glyph = ViewModel.Layout == NewsLayout.Compact
                ? Icons.ArrowMaximize
                : Icons.ArrowMinimize;

            AutomationProperties.SetName(LayoutButton, label);
            ToolTipService.SetToolTip(LayoutButton, label);
        }

        // The rows realized before a switch, in order, and where they were in the viewport.
        private struct SwitchRow
        {
            public SelectorItem Container;
            public NewsFeedEntry Entry;

            // Null for the interests block, which looks the same in both layouts.
            public NewsMessageCell Cell;

            public double Top;
            public double Height;
        }

        private readonly List<SwitchRow> _switchRows = new();
        private CompositionScopedBatch _switchBatch;

        // Between two rows, from their margins.
        private const double SwitchRowSpacing = 4;

        // Rows go on being seen this far above the viewport, under the header.
        private const double SwitchOverscan = 128;

        // Only the rows on screen in the new layout are rebuilt, as each is costly: the list keeps
        // many more realized, and those slide along in the old one, out of sight, and are let go of
        // at the end. The new layout is arranged at once, and each row then goes from its old place
        // and height to its new ones, so that they stay one after the other all along.
        private void SwitchLayout(NewsLayout layout)
        {
            if (EndSwitch())
            {
                ScrollingHost.UpdateLayout();
            }

            if (ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel || _scrollViewer == null || panel.FirstCacheIndex < 0)
            {
                ViewModel.Layout = layout;
                UpdateRealizedCells();
                return;
            }

            var offset = _scrollViewer.VerticalOffset;
            var viewport = _scrollViewer.ViewportHeight;

            var anchor = CaptureRows(panel, offset, viewport);

            // What follows the last row only moves along with it.
            var caughtUpTop = CaughtUp.Visibility == Visibility.Visible
                ? CaughtUp.TransformToPoint(panel).Y - offset
                : 0;

            ViewModel.Layout = layout;

            if (anchor < 0)
            {
                UpdateRealizedCells();
                return;
            }

            var anchorTop = UpdateRows(panel, anchor, offset < 1, viewport);

            panel.InvalidateMeasure();
            ScrollingHost.UpdateLayout();

            offset = HoldAnchor(_switchRows[anchor], anchorTop, _scrollViewer.VerticalOffset);

            // A list resting at either end can't hold the anchor where it was asked to, and other
            // rows are on screen then.
            if (UpdateStaleRows(offset, viewport))
            {
                ScrollingHost.UpdateLayout();
                offset = HoldAnchor(_switchRows[anchor], anchorTop, offset);
            }

            var batch = ElementComposition.GetElementVisual(panel).Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

            AnimateRows(panel, offset, viewport);

            if (CaughtUp.Visibility == Visibility.Visible)
            {
                AnimateMove(CaughtUp, caughtUpTop - (CaughtUp.TransformToPoint(panel).Y - offset));
            }

            _switchRows.Clear();

            _switchBatch = batch;
            _switchBatch.Completed += OnSwitchCompleted;
            batch.End();

            // Some of the containers were given more padding to animate with.
            ScrollingHost.UpdateLayout();
        }

        // Returns the index of the row the rest move around: the one in the middle of the viewport,
        // being the one read, or the first of a list resting at its top.
        private int CaptureRows(ItemsStackPanel panel, double offset, double viewport)
        {
            var anchor = -1;
            var line = offset < 1 ? 0 : viewport / 2;

            _switchRows.Clear();

            for (int i = panel.FirstCacheIndex; i <= panel.LastCacheIndex; i++)
            {
                if (ScrollingHost.ContainerFromIndex(i) is not SelectorItem container || ScrollingHost.ItemFromContainer(container) is not NewsFeedEntry entry)
                {
                    continue;
                }

                var row = new SwitchRow
                {
                    Container = container,
                    Entry = entry,
                    Cell = container.ContentTemplateRoot as NewsMessageCell,
                    Top = container.ActualOffset.Y - offset,
                    Height = container.ActualSize.Y
                };

                if (IsSwitchVisible(row.Top, row.Height, viewport))
                {
                    row.Cell?.CaptureLayout();
                }

                if (anchor == -1 && row.Top + row.Height > line)
                {
                    anchor = _switchRows.Count;
                }

                _switchRows.Add(row);
            }

            return anchor == -1 ? _switchRows.Count - 1 : anchor;
        }

        // Rebuilds the anchor, and as many rows either side of it as fill the viewport. Returns where
        // the anchor's top goes.
        private double UpdateRows(ItemsStackPanel panel, int anchor, bool atTop, double viewport)
        {
            var width = panel.ActualSize.X;

            var row = _switchRows[anchor];
            var height = UpdateRow(row, width);
            var top = row.Top;

            // Its middle stays in place, as long as the whole of it is on screen. The top of one too
            // tall for that is what is seen of it.
            if (!atTop && Math.Abs(height - row.Height) >= 0.5)
            {
                top = height > viewport
                    ? 0
                    : Math.Clamp(top + (row.Height - height) / 2, 0, viewport - height);
            }

            var y = top + height + SwitchRowSpacing;

            for (int i = anchor + 1; i < _switchRows.Count && y < viewport; i++)
            {
                y += UpdateRow(_switchRows[i], width) + SwitchRowSpacing;
            }

            y = top - SwitchRowSpacing;

            for (int i = anchor - 1; i >= 0 && y > -SwitchOverscan; i--)
            {
                y -= UpdateRow(_switchRows[i], width) + SwitchRowSpacing;
            }

            return top;
        }

        // Returns the row's height in the new layout.
        private double UpdateRow(SwitchRow row, float width)
        {
            if (row.Cell == null)
            {
                return row.Height;
            }

            row.Cell.UpdateEntry(ViewModel, row.Entry, ViewModel.Layout);
            row.Container.Measure(new Size(width, float.PositiveInfinity));

            return Math.Max(0, row.Container.DesiredSize.Height - SwitchRowSpacing);
        }

        // Returns the offset the list is going to be at: the scroll viewer reports it only once the
        // change has gone through, while the rows are placed against it at once.
        private double HoldAnchor(SwitchRow row, double top, double offset)
        {
            if (ScrollingHost.ItemFromContainer(row.Container) != row.Entry)
            {
                return offset;
            }

            var target = Math.Clamp(row.Container.ActualOffset.Y - top, 0, Math.Max(0, _scrollViewer.ScrollableHeight));
            if (Math.Abs(target - offset) < 0.5)
            {
                return offset;
            }

            _scrollViewer.ChangeView(null, target, null, true);
            ScrollingHost.UpdateLayout();

            return target;
        }

        private bool UpdateStaleRows(double offset, double viewport)
        {
            var updated = false;

            foreach (var row in _switchRows)
            {
                if (row.Cell != null && row.Cell.IsStale(ViewModel.Layout)
                    && IsSwitchVisible(row.Container.ActualOffset.Y - offset, row.Container.ActualSize.Y, viewport)
                    && ScrollingHost.ItemFromContainer(row.Container) == row.Entry)
                {
                    row.Cell.UpdateEntry(ViewModel, row.Entry, ViewModel.Layout);
                    updated = true;
                }
            }

            return updated;
        }

        private static bool IsSwitchVisible(double top, double height, double viewport)
        {
            return top < viewport && top + height > -SwitchOverscan;
        }

        private void AnimateRows(ItemsStackPanel panel, double offset, double viewport)
        {
            // How far the edge shared with the row above moves: a row realized by the switch moves
            // along with its neighbour. Those above the first known one take the move of its top.
            var shift = double.NaN;

            for (int i = panel.FirstCacheIndex; i <= panel.LastCacheIndex; i++)
            {
                if (ScrollingHost.ContainerFromIndex(i) is SelectorItem container && TryGetSwitchRow(container, out SwitchRow row))
                {
                    shift = row.Top - (container.ActualOffset.Y - offset);
                    break;
                }
            }

            if (double.IsNaN(shift))
            {
                return;
            }

            for (int i = panel.FirstCacheIndex; i <= panel.LastCacheIndex; i++)
            {
                if (ScrollingHost.ContainerFromIndex(i) is not SelectorItem container)
                {
                    continue;
                }

                var top = container.ActualOffset.Y - offset;
                var height = (double)container.ActualSize.Y;

                var fromTop = top + shift;
                var fromHeight = height;

                if (TryGetSwitchRow(container, out SwitchRow row))
                {
                    fromTop = row.Top;
                    fromHeight = row.Height;

                    shift = fromTop + fromHeight - top - height;
                }

                if (!IsSwitchVisible(top, height, viewport) && !IsSwitchVisible(fromTop, fromHeight, viewport))
                {
                    continue;
                }

                if (container.ContentTemplateRoot is NewsMessageCell cell)
                {
                    cell.AnimateLayout(container, fromTop - top, fromHeight);
                }
                else
                {
                    AnimateMove(container, fromTop - top);
                }
            }
        }

        private bool TryGetSwitchRow(SelectorItem container, out SwitchRow row)
        {
            var entry = ScrollingHost.ItemFromContainer(container) as NewsFeedEntry;

            foreach (var item in _switchRows)
            {
                if (item.Entry == entry)
                {
                    row = item;
                    return true;
                }
            }

            row = default;
            return false;
        }

        private static void AnimateMove(UIElement element, double shift)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);

            var visual = ElementComposition.GetElementVisual(element);

            var translation = visual.Compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0, new Vector3(0, (float)shift, 0));
            translation.InsertKeyFrame(1, Vector3.Zero);
            translation.Duration = Constants.SoftAnimation;

            visual.StartAnimation("Translation", translation);
        }

        private void OnSwitchCompleted(object sender, CompositionBatchCompletedEventArgs args)
        {
            if (!EndSwitch() || ScrollingHost.ItemsPanelRoot is not ItemsStackPanel panel)
            {
                return;
            }

            // Changing the length of the cache empties it: the rows off screen, still in the old
            // layout, go, and the list realizes them again a few at a time.
            var length = panel.CacheLength;

            panel.CacheLength = 0;
            panel.InvalidateMeasure();
            ScrollingHost.UpdateLayout();
            panel.CacheLength = length;

            UpdateRealizedCells();
        }

        // Returns whether there was a switch under way. Rows off screen may be left in the old layout.
        private bool EndSwitch()
        {
            if (_switchBatch == null)
            {
                return false;
            }

            _switchBatch.Completed -= OnSwitchCompleted;
            _switchBatch.Completed -= OnShowMoreCompleted;
            _switchBatch = null;

            if (ScrollingHost.ItemsPanelRoot is Panel panel)
            {
                foreach (var child in panel.Children)
                {
                    if (child is SelectorItem { ContentTemplateRoot: NewsMessageCell cell })
                    {
                        cell.StopLayoutAnimation();
                    }
                }
            }

            return true;
        }

        // Containers realized later take the layout in ContainerContentChanging.
        private void UpdateRealizedCells()
        {
            if (ScrollingHost.ItemsPanelRoot == null)
            {
                return;
            }

            foreach (var child in ScrollingHost.ItemsPanelRoot.Children)
            {
                if (child is SelectorItem container && container.ContentTemplateRoot is NewsMessageCell cell && ScrollingHost.ItemFromContainer(container) is NewsFeedEntry entry)
                {
                    cell.UpdateEntry(ViewModel, entry, ViewModel.Layout);
                }
            }
        }
    }
}
