//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Microsoft.Graphics.Canvas.Geometry;
using System;
using System.Collections.Generic;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Delegates;
using Telegram.ViewModels.Stars;
using Telegram.Views.Stars.Popups;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.Stars
{
    public sealed partial class GiftMarketPage : HostedPage, IGiftMarketDelegate, IResoldGiftsPopup
    {
        public GiftMarketViewModel ViewModel => DataContext as GiftMarketViewModel;

        private readonly DispatcherTimer _searchTimer;

        private GiftMarketMenus _menus;

        private ResoldGiftFilterManager _models;
        private ResoldGiftFilterManager _backdrops;
        private ResoldGiftFilterManager _symbols;

        public GiftMarketPage()
        {
            InitializeComponent();
            Transition = PageTransition.Entrance;
            Title = Strings.GiftMarket;

            _searchTimer = new DispatcherTimer();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(350);

            CollectionsButton.Content = Strings.Gift2ResaleFilterCollection;
            ModelButton.Content = Strings.Gift2ResaleFilterModel;
            BackdropButton.Content = Strings.Gift2ResaleFilterBackdrop;
            SymbolButton.Content = Strings.Gift2ResaleFilterSymbol;
        }

        protected override void OnNavigatedTo(NavigatedEventArgs e)
        {
            ViewModel.Initialize(0, Strings.GiftMarket, 0, null);

            _menus ??= new GiftMarketMenus(ViewModel.ClientService, ViewModel, this);
            _searchTimer.Tick += SearchTimer_Tick;

            ScrollingHost.ItemsSource = ViewModel.Items;

            UpdateSort();
            UpdateCollections();
            UpdateCount();
            UpdateBalance();
        }

        protected override void OnNavigatedFrom(NavigatedEventArgs e)
        {
            _searchTimer.Stop();
            _searchTimer.Tick -= SearchTimer_Tick;
        }

        #region Delegate

        public void UpdateItems()
        {
            ScrollingHost.ItemsSource = ViewModel.Items;

            UpdateSort();
            UpdateEmptyState();
        }

        public void UpdateFilters()
        {
            _models = CreateFilter(ModelButton, ViewModel.Models);
            _backdrops = CreateFilter(BackdropButton, ViewModel.Backdrops);
            _symbols = CreateFilter(SymbolButton, ViewModel.Symbols);
        }

        private ResoldGiftFilterManager CreateFilter(Microsoft.UI.Xaml.Controls.DropDownButton sender, ResoldGiftFilterSet set)
        {
            if (set == null)
            {
                return null;
            }

            var filter = new ResoldGiftFilterManager(ViewModel.ClientService, this, sender, set);
            filter.UpdateContent();
            return filter;
        }

        public void UpdateCount()
        {
            UpdateEmptyState();
        }

        public void UpdateCollections()
        {
            var count = ViewModel.GiftIds.Count;

            CollectionsButton.Content = count > 1
                ? Locale.Declension(Strings.R.Gift2ResaleFilterCollections, count)
                : Strings.Gift2ResaleFilterCollection;

            ModelButton.Visibility = count > 1
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        public void UpdateBalance()
        {
            BalanceText.Text = GiftMarketMenus.GetBalanceText(ViewModel, true);
        }

        public void UpdateAttributes()
        {
            ViewModel.Search();
        }

        #endregion

        private int LoadedCount => ViewModel.Items?.Count ?? 0;

        private void UpdateEmptyState()
        {
            var empty = !ViewModel.IsLoading && LoadedCount == 0;

            EmptyRoot.Visibility = empty
                ? Visibility.Visible
                : Visibility.Collapsed;

            ClearFiltersRoot.Visibility = ViewModel.HasAttributeFilters && (ViewModel.IsLoading || ViewModel.TotalCount > 0)
                ? Visibility.Visible
                : Visibility.Collapsed;

            ShowHideSkeleton();
        }

        #region Skeleton

        private bool _skeletonCollapsed = true;

        private void ScrollingHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // The skeleton is drawn for a size and a column count, so it's redrawn for the new ones.
            if (_skeletonCollapsed is false)
            {
                ShowSkeleton();
            }
            else
            {
                ShowHideSkeleton();
            }
        }

        private void ShowHideSkeleton()
        {
            if (_skeletonCollapsed && ViewModel.IsLoading && LoadedCount == 0)
            {
                _skeletonCollapsed = false;
                ShowSkeleton();
            }
            else if (_skeletonCollapsed is false && (LoadedCount > 0 || !ViewModel.IsLoading))
            {
                _skeletonCollapsed = true;
                VisualUtilities.HideSkeleton(ScrollingHost);
            }
        }

        private void ShowSkeleton()
        {
            // This runs ahead of the grid's own size handler, which would set the columns for the
            // new width only afterwards.
            FluidGridView.Update(ScrollingHost);

            if (ScrollingHost.ItemsPanelRoot is not ItemsWrapGrid panel || double.IsNaN(panel.ItemWidth) || double.IsNaN(panel.ItemHeight))
            {
                return;
            }

            var size = ScrollingHost.ActualSize;
            var origin = panel.TransformToVisual(ScrollingHost).TransformPoint(new Point(0, 0));

            var x = (float)origin.X;
            var y = (float)origin.Y;
            var itemWidth = (float)panel.ItemWidth;
            var itemHeight = (float)panel.ItemHeight;

            var columns = Math.Max(1, panel.MaximumRowsOrColumns);
            var rows = Math.Ceiling((size.Y - y) / itemHeight);

            var shapes = new List<CanvasGeometry>();

            for (int i = 0; i < rows; i++)
            {
                for (int j = 0; j < columns; j++)
                {
                    shapes.Add(CanvasGeometry.CreateRoundedRectangle(null, x + j * itemWidth, y + 4 + i * itemHeight, itemWidth - 4, itemHeight - 4, 4, 4));
                }
            }

            VisualUtilities.SetSkeleton(ScrollingHost, size, shapes.ToArray());
        }

        #endregion

        private async void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is GiftForResale gift)
            {
                var receivedGift = new ReceivedGift(gift.ReceivedGiftId, null, null, 0, false, false, false, false, false, false, false, 0, new SentGiftUpgraded(gift.Gift), Array.Empty<int>(), 0, 0, false, 0, 0, 0, 0, 0, string.Empty, 0);

                var confirm = await ViewModel.ShowPopupAsync(new ReceivedGiftPopup(ViewModel.ClientService, ViewModel.NavigationService, receivedGift, gift.Gift.OwnerId, null, fromMarket: true));
                if (confirm == ModalPopupResult.Primary)
                {
                    ViewModel.Remove(gift);
                }
            }
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }
            else if (args.ItemContainer.ContentTemplateRoot is ReceivedGiftCell receivedGiftCell && args.Item is GiftForResale gift)
            {
                receivedGiftCell.UpdateGift(ViewModel.ClientService, gift);
            }

            args.Handled = true;
        }

        #region Filters

        private void Collections_Click(object sender, RoutedEventArgs e)
        {
            _menus.ShowCollections(CollectionsButton);
        }

        private void Order_Click(object sender, RoutedEventArgs e)
        {
            _menus.ShowSort(OrderButton);
        }

        private void UpdateSort()
        {
            OrderIcon.Text = GiftMarketMenus.GetSortGlyph(ViewModel.Sort);
            OrderText.Text = GiftMarketMenus.GetSortShortText(ViewModel.Sort);
        }

        private void Model_Click(object sender, RoutedEventArgs e)
        {
            _models?.ShowAt();
        }

        private void Backdrop_Click(object sender, RoutedEventArgs e)
        {
            _backdrops?.ShowAt();
        }

        private void Symbol_Click(object sender, RoutedEventArgs e)
        {
            _symbols?.ShowAt();
        }

        private void ClearFilters_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.ClearAttributes();
        }

        private void EmptyClear_Click(object sender, RoutedEventArgs e)
        {
            // The query is a filter too.
            _searchTimer.Stop();
            SearchField.Text = string.Empty;

            ViewModel.ClearAll();
        }

        #endregion

        #region Search

        /// <summary>
        /// Hides the field's own box while the card is there to frame it, and brings it back as the
        /// card gives way: the inverse of the card's fade. It is the template's box rather than one
        /// of the page's, so that its pointer and focus states still show once pinned.
        /// </summary>
        private void SearchField_Loaded(object sender, RoutedEventArgs e)
        {
            SearchField.Loaded -= SearchField_Loaded;

            var border = SearchField.GetChild<Border>(x => x.Name == "BorderElement");
            if (border == null)
            {
                return;
            }

            var visual = ElementComposition.GetElementVisual(border);
            var opacity = visual.Compositor.CreateExpressionAnimation("clamp(tabs.Approach * 2, 0, 1)");
            opacity.SetReferenceParameter("tabs", HeaderTabs.Properties);
            visual.StartAnimation("Opacity", opacity);
        }

        private void SearchField_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        }

        private void SearchTimer_Tick(object sender, object e)
        {
            _searchTimer.Stop();
            ViewModel.SetQuery(SearchField.Text);
        }

        private void SearchField_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Escape && SearchField.Text.Length > 0)
            {
                e.Handled = true;

                _searchTimer.Stop();
                SearchField.Text = string.Empty;

                ViewModel.SetQuery(null);
            }
        }

        #endregion

        private void Balance_Click(object sender, RoutedEventArgs e)
        {
            _menus.ShowBalance(BalanceButton, ViewModel.NavigationService, null);
        }
    }
}
