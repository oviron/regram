//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Microsoft.Graphics.Canvas.Geometry;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Gifts;
using Telegram.Controls.Media;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Wallet;
using Telegram.Streams;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels.Delegates;
using Telegram.ViewModels.Stars;
using Telegram.Views.Grams;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace Telegram.Views.Stars.Popups
{
    public interface IResoldGiftsDelegate
    {
        /// <summary>
        /// A page arrived. <paramref name="updateFilters"/> marks the first page of a request
        /// without attributes, the only one that carries the counts of every value.
        /// </summary>
        void UpdateItems(ResoldGiftsCollection sender, GiftsForResale gifts, bool updateFilters);
    }

    /// <summary>
    /// The screen a filter menu is shown from.
    /// </summary>
    public interface IResoldGiftsPopup
    {
        void UpdateAttributes();
    }

    public partial class ResoldGiftFilter
    {
        public ResoldGiftFilter(UpgradedGiftModelCount model)
        {
            Name = model.Model.Name;
            TotalCount = model.TotalCount;
            Id = model.Model.Sticker.Id;
            Sticker = model.Model.Sticker;
            Attribute = new UpgradedGiftAttributeIdModel(model.Model.Sticker.Id);
        }

        public ResoldGiftFilter(UpgradedGiftBackdropCount backdrop)
        {
            Name = backdrop.Backdrop.Name;
            TotalCount = backdrop.TotalCount;
            Id = backdrop.Backdrop.Id;
            Colors = backdrop.Backdrop.Colors;
            Attribute = new UpgradedGiftAttributeIdBackdrop(backdrop.Backdrop.Id);
        }

        public ResoldGiftFilter(UpgradedGiftSymbolCount symbol)
        {
            Name = symbol.Symbol.Name;
            TotalCount = symbol.TotalCount;
            Id = symbol.Symbol.Sticker.Id;
            Sticker = symbol.Symbol.Sticker;
            Attribute = new UpgradedGiftAttributeIdSymbol(symbol.Symbol.Sticker.Id);
        }

        public string Name { get; }

        public int TotalCount { get; }

        public long Id { get; }

        public Sticker Sticker { get; }

        public UpgradedGiftBackdropColors Colors { get; }

        public UpgradedGiftAttributeId Attribute { get; }
    }

    /// <summary>
    /// The values of one attribute to filter by, and those picked: all of them is no filter.
    /// </summary>
    public partial class ResoldGiftFilterSet
    {
        private readonly Dictionary<long, ResoldGiftFilter> _map;
        private readonly List<ResoldGiftFilter> _items;
        private readonly HashSet<long> _selected;

        public ResoldGiftFilterSet(IEnumerable<UpgradedGiftModelCount> models)
            : this(models.Select(x => new ResoldGiftFilter(x)), new UpgradedGiftAttributeIdModel(-1))
        {
        }

        public ResoldGiftFilterSet(IEnumerable<UpgradedGiftBackdropCount> backdrops)
            : this(backdrops.Select(x => new ResoldGiftFilter(x)), new UpgradedGiftAttributeIdBackdrop(-1))
        {
        }

        public ResoldGiftFilterSet(IEnumerable<UpgradedGiftSymbolCount> symbols)
            : this(symbols.Select(x => new ResoldGiftFilter(x)), new UpgradedGiftAttributeIdSymbol(-1))
        {
        }

        private ResoldGiftFilterSet(IEnumerable<ResoldGiftFilter> items, UpgradedGiftAttributeId attributeType)
        {
            AttributeType = attributeType;

            // The values listed most first. OrderByDescending is stable, so ties keep the server's order.
            _items = items.OrderByDescending(x => x.TotalCount).ToList();

            _map = _items.ToDictionary(x => x.Id);
            _selected = _map.Keys.ToHashSet();
        }

        public UpgradedGiftAttributeId AttributeType { get; }

        public IReadOnlyList<ResoldGiftFilter> Items => _items;

        public bool HasFilter => _selected.Count < _items.Count;

        public bool IsSelected(long id) => _selected.Contains(id);

        public bool TryGetValue(long id, out ResoldGiftFilter filter) => _map.TryGetValue(id, out filter);

        /// <summary>
        /// Back to every value.
        /// </summary>
        public void Reset()
        {
            foreach (var item in _items)
            {
                _selected.Add(item.Id);
            }
        }

        /// <summary>
        /// Picking a value out of all of them picks it alone; unticking the last one picks all.
        /// </summary>
        public void Toggle(long id)
        {
            if (_selected.Count == _items.Count)
            {
                _selected.Clear();
                _selected.Add(id);
            }
            else if (_selected.Contains(id))
            {
                if (_selected.Count == 1)
                {
                    Reset();
                }
                else
                {
                    _selected.Remove(id);
                }
            }
            else
            {
                _selected.Add(id);
            }
        }

        public IEnumerable<UpgradedGiftAttributeId> GetAttributes()
        {
            if (_selected.Count < _items.Count)
            {
                foreach (var id in _selected)
                {
                    if (_map.TryGetValue(id, out var item))
                    {
                        yield return item.Attribute;
                    }
                }
            }
        }

        public string Text => _selected.Count < _items.Count
            ? Locale.Declension(PluralStringKey(), _selected.Count)
            : DefaultString();

        public string EmptyText => AttributeType switch
        {
            UpgradedGiftAttributeIdModel => Strings.Gift2ResaleFiltersModelEmpty,
            UpgradedGiftAttributeIdBackdrop => Strings.Gift2ResaleFiltersBackdropEmpty,
            UpgradedGiftAttributeIdSymbol => Strings.Gift2ResaleFiltersSymbolEmpty,
            _ => null
        };

        private string PluralStringKey()
        {
            return AttributeType switch
            {
                UpgradedGiftAttributeIdModel => Strings.R.Gift2ResaleFilterModels,
                UpgradedGiftAttributeIdBackdrop => Strings.R.Gift2ResaleFilterBackdrops,
                UpgradedGiftAttributeIdSymbol => Strings.R.Gift2ResaleFilterSymbols,
                _ => null
            };
        }

        private string DefaultString()
        {
            return AttributeType switch
            {
                UpgradedGiftAttributeIdModel => Strings.Gift2ResaleFilterModel,
                UpgradedGiftAttributeIdBackdrop => Strings.Gift2ResaleFilterBackdrop,
                UpgradedGiftAttributeIdSymbol => Strings.Gift2ResaleFilterSymbol,
                _ => null
            };
        }
    }

    /// <summary>
    /// The menu that picks the values of a <see cref="ResoldGiftFilterSet"/>.
    /// </summary>
    public partial class ResoldGiftFilterManager : IGiftResaleFilterSource
    {
        private readonly ResoldGiftFilterSet _set;

        private readonly IClientService _clientService;
        private readonly IResoldGiftsPopup _popup;
        private readonly Microsoft.UI.Xaml.Controls.DropDownButton _sender;

        private List<GiftResaleFilterRow> _rows;

        public ResoldGiftFilterManager(IClientService clientService, IResoldGiftsPopup popup, Microsoft.UI.Xaml.Controls.DropDownButton sender, IEnumerable<UpgradedGiftModelCount> models)
            : this(clientService, popup, sender, new ResoldGiftFilterSet(models))
        {
        }

        public ResoldGiftFilterManager(IClientService clientService, IResoldGiftsPopup popup, Microsoft.UI.Xaml.Controls.DropDownButton sender, IEnumerable<UpgradedGiftBackdropCount> backdrops)
            : this(clientService, popup, sender, new ResoldGiftFilterSet(backdrops))
        {
        }

        public ResoldGiftFilterManager(IClientService clientService, IResoldGiftsPopup popup, Microsoft.UI.Xaml.Controls.DropDownButton sender, IEnumerable<UpgradedGiftSymbolCount> symbols)
            : this(clientService, popup, sender, new ResoldGiftFilterSet(symbols))
        {
        }

        public ResoldGiftFilterManager(IClientService clientService, IResoldGiftsPopup popup, Microsoft.UI.Xaml.Controls.DropDownButton sender, ResoldGiftFilterSet set)
        {
            _clientService = clientService;
            _popup = popup;
            _sender = sender;
            _set = set;
        }

        public bool HasFilter => _set.HasFilter;

        /// <summary>
        /// Back to every value, without reloading the list.
        /// </summary>
        public void Reset()
        {
            _set.Reset();
            UpdateContent();
        }

        public void ShowAt()
        {
            var flyout = new MenuFlyout();
            flyout.Items.Add(new MenuFlyoutContent
            {
                Content = new GiftResaleFilterView(_clientService, this),
                Padding = new Thickness(0)
            });

            flyout.ShowAt(_sender, FlyoutPlacementMode.Bottom);
        }

        public IEnumerable<UpgradedGiftAttributeId> GetAttributes()
        {
            return _set.GetAttributes();
        }

        public void UpdateContent()
        {
            _sender.Content = _set.Text;
        }

        #region IGiftResaleFilterSource

        public IReadOnlyList<GiftResaleFilterRow> Rows
        {
            get
            {
                if (_rows == null)
                {
                    _rows = new List<GiftResaleFilterRow>(_set.Items.Count);

                    foreach (var filter in _set.Items)
                    {
                        _rows.Add(new GiftResaleFilterRow(filter.Id, filter.Name, string.Format("{0} **{1}**", filter.Name, filter.TotalCount), filter.Sticker, filter.Colors));
                    }
                }

                return _rows;
            }
        }

        public bool CanSelectAll => _set.HasFilter;

        public string EmptyText => _set.EmptyText;

        public bool IsSelected(long id)
        {
            return _set.IsSelected(id);
        }

        public void Toggle(long id)
        {
            _set.Toggle(id);

            _popup.UpdateAttributes();
            UpdateContent();
        }

        public void SelectAll()
        {
            _set.Reset();

            _popup.UpdateAttributes();
            UpdateContent();
        }

        #endregion
    }

    /// <summary>
    /// The orders the market offers. TDLib has three, and reverses any of them on request.
    /// </summary>
    public enum GiftMarketSort
    {
        Newest,
        PriceAscending,
        PriceDescending,
        Number
    }

    /// <summary>
    /// Which listings the market shows: those for Stars, for Grams, and those sold on Fragment.
    /// The server decides which of the three can be offered and which start ticked.
    /// </summary>
    public sealed partial class GiftResaleCurrencies
    {
        private bool _forStars;
        private bool _forGrams;
        private bool _forFragment;

        private readonly bool _fragmentAvailable;
        private bool _merged;

        private readonly bool _defaultStars;
        private readonly bool _defaultGrams;
        private readonly bool _defaultFragment;

        private GiftResaleCurrencies()
        {
            IsCrafting = true;
        }

        public GiftResaleCurrencies(IClientService clientService, MessageSender receiverId)
        {
            var options = clientService.Options;

            IsStarsAvailable = options.ShowGiftResaleStarFilter;

            // Without the wallet the Grams listings, mostly sold on-chain, could not be paid for.
            IsGramsAvailable = options.ShowGiftResaleGramFilter && options.CanUseTonWallet;

            // A Fragment listing is paid from the wallet and can only be bought for oneself.
            _fragmentAvailable = options.CanBuyOnChainGifts && options.CanUseTonWallet && (receiverId == null || receiverId.IsUser(options.MyId));

            _defaultStars = IsStarsAvailable && options.SelectGiftResaleStarFilterByDefault;
            _defaultGrams = IsGramsAvailable && options.SelectGiftResaleGramFilterByDefault;
            _defaultFragment = _fragmentAvailable;

            if (!_defaultStars && !_defaultGrams && !_defaultFragment)
            {
                _defaultStars = IsStarsAvailable;
                _defaultGrams = IsGramsAvailable;
            }

            Reset();
        }

        /// <summary>
        /// Back to what the market opens with.
        /// </summary>
        public void Reset()
        {
            _forStars = _defaultStars;
            _forGrams = _defaultGrams;
            _forFragment = _defaultFragment;
        }

        /// <summary>
        /// Every option shown, those that start unticked too.
        /// </summary>
        public void PickAll()
        {
            _forStars = IsStarsAvailable;
            _forGrams = IsGramsAvailable;
            _forFragment = IsFragmentAvailable;
        }

        /// <summary>
        /// Searching several collections at once, or by text, leaves Fragment's listings out. With
        /// Fragment alone ticked, the Stars and Grams ones are asked for instead; Fragment stays
        /// ticked underneath, for when the search is back to one collection.
        /// </summary>
        public void SetMerged(bool merged)
        {
            _merged = merged;

            if (merged && !_forStars && !_forGrams)
            {
                _forStars = IsStarsAvailable;
                _forGrams = IsGramsAvailable;
            }
        }

        public bool HasChanges => _forStars != _defaultStars || _forGrams != _defaultGrams || ForFragment != (_defaultFragment && IsFragmentAvailable);

        /// <summary>
        /// An option is shown but starts unticked, so the filters are its only way in.
        /// </summary>
        public bool HasSourceOffByDefault => IsStarsAvailable && !_defaultStars || IsGramsAvailable && !_defaultGrams;

        /// <summary>
        /// Nothing to ask for when every option is hidden: a request without any would return the
        /// Stars and Grams listings, the very ones that are hidden.
        /// </summary>
        public bool HasSource => IsCrafting || _forStars || _forGrams || ForFragment;

        /// <summary>
        /// Listings that can be crafted with, whatever they are sold for.
        /// </summary>
        public static GiftResaleCurrencies ForCrafting()
        {
            return new GiftResaleCurrencies();
        }

        public bool IsCrafting { get; }

        public bool IsStarsAvailable { get; }

        public bool IsGramsAvailable { get; }

        public bool IsFragmentAvailable => _fragmentAvailable && !_merged;

        public bool ForStars => _forStars;

        public bool ForGrams => _forGrams;

        public bool ForFragment => _forFragment && IsFragmentAvailable;

        public bool IsStarsOnly => _forStars && !_forGrams && !ForFragment;

        public bool CanShowStarsOnly => IsStarsAvailable && (IsGramsAvailable || IsFragmentAvailable);

        public void SetStarsOnly(bool starsOnly)
        {
            _forStars = IsStarsAvailable;
            _forGrams = !starsOnly && IsGramsAvailable;
            _forFragment = !starsOnly && IsFragmentAvailable;
        }
    }

    public partial class ResoldGiftsCollection : IncrementalCollection<GiftForResale>
    {
        private readonly IClientService _clientService;
        private readonly IResoldGiftsDelegate _delegate;
        private readonly long[] _giftIds;
        private readonly string _query;

        private readonly GiftForResaleOrder _order;
        private readonly bool _reverseOrder;
        private readonly Vector<UpgradedGiftAttributeId> _attributes;

        // Copied rather than read from the currencies, which change under the next collection.
        private readonly bool _forCrafting;
        private readonly bool _forStars;
        private readonly bool _forGrams;
        private readonly bool _forFragment;
        private readonly bool _hasSource;

        private string _nextOffset = string.Empty;

        public ResoldGiftsCollection(IClientService clientService, IResoldGiftsDelegate delegato, long[] giftIds, string query, GiftForResaleOrder order, Vector<UpgradedGiftAttributeId> attributes, GiftResaleCurrencies currencies)
            : this(clientService, delegato, giftIds, query, order, false, attributes, currencies)
        {
        }

        public ResoldGiftsCollection(IClientService clientService, IResoldGiftsDelegate delegato, long[] giftIds, string query, GiftForResaleOrder order, bool reverseOrder, Vector<UpgradedGiftAttributeId> attributes, GiftResaleCurrencies currencies)
        {
            _clientService = clientService;
            _delegate = delegato;
            _giftIds = giftIds;
            _query = query;
            _order = order;
            _reverseOrder = reverseOrder;
            _attributes = attributes;

            _forCrafting = currencies.IsCrafting;
            _forStars = currencies.ForStars;
            _forGrams = currencies.ForGrams;
            _forFragment = currencies.ForFragment;
            _hasSource = currencies.HasSource;
        }

        public ResoldGiftsCollection(IClientService clientService, IResoldGiftsDelegate delegato, long giftId, GiftForResaleOrder order, Vector<UpgradedGiftAttributeId> attributes, GiftResaleCurrencies currencies)
            : this(clientService, delegato, new[] { giftId }, string.Empty, order, attributes, currencies)
        {
        }

        public ResoldGiftsCollection(IClientService clientService, IResoldGiftsDelegate delegato, long giftId, GiftResaleCurrencies currencies)
            : this(clientService, delegato, giftId, new GiftForResaleOrderPrice(), Array.Empty<UpgradedGiftAttributeId>(), currencies)
        {
        }

        protected override async Task<IncrementalLoadResult> OnLoadMoreItemsAsync(uint count)
        {
            var totalCount = 0u;
            var hasMoreItems = false;

            if (!_hasSource)
            {
                _delegate.UpdateItems(this, new GiftsForResale(0, Array.Empty<GiftForResale>(), Array.Empty<UpgradedGiftModelCount>(), Array.Empty<UpgradedGiftSymbolCount>(), Array.Empty<UpgradedGiftBackdropCount>(), string.Empty), _attributes.Empty());
                return new IncrementalLoadResult(0, false);
            }

            var firstPage = _nextOffset.Length == 0;

            var response = await _clientService.SendAsync(new SearchGiftsForResale(_giftIds, _query, _order, _reverseOrder, _forCrafting, _forStars, _forGrams, _forFragment, _attributes, _nextOffset, 24));
            if (response is GiftsForResale gifts)
            {
                foreach (var gift in gifts.Gifts)
                {
                    Add(gift);
                    totalCount++;
                }

                _delegate.UpdateItems(this, gifts, firstPage && _attributes.Empty());

                _nextOffset = gifts.NextOffset;
                hasMoreItems = gifts.NextOffset.Length > 0;
            }
            else
            {
                _nextOffset = string.Empty;
                hasMoreItems = false;
            }

            return new IncrementalLoadResult(totalCount, hasMoreItems);
        }

        public GiftForResaleOrder Order => _order;
    }

    /// <summary>
    /// The market's sort, collection and balance menus, the same wherever the market is
    /// shown.
    /// </summary>
    public sealed partial class GiftMarketMenus
    {
        private readonly IClientService _clientService;
        private readonly GiftMarketViewModel _viewModel;
        private readonly FrameworkElement _owner;

        private INavigationService _navigationService;
        private Action _leaving;

        public GiftMarketMenus(IClientService clientService, GiftMarketViewModel viewModel, FrameworkElement owner)
        {
            _clientService = clientService;
            _viewModel = viewModel;
            _owner = owner;
        }

        #region Sort

        /// <summary>
        /// One choice of order, then of listings: every one, or those for Stars alone.
        /// </summary>
        public void ShowSort(FrameworkElement target)
        {
            var flyout = new MenuFlyout();
            CreateSortItem(flyout, GiftMarketSort.Newest);
            CreateSortItem(flyout, GiftMarketSort.PriceAscending);
            CreateSortItem(flyout, GiftMarketSort.PriceDescending);
            CreateSortItem(flyout, GiftMarketSort.Number);

            if (_viewModel.Currencies.CanShowStarsOnly)
            {
                flyout.CreateFlyoutSeparator();

                CreateStarsOnlyItem(flyout, false, Strings.GiftResaleFilterAllListings);
                CreateStarsOnlyItem(flyout, true, Strings.GiftResaleFilterForStarsOnly);
            }

            flyout.ShowAt(target, FlyoutPlacementMode.Bottom);
        }

        public static string GetSortText(GiftMarketSort sort)
        {
            return sort switch
            {
                GiftMarketSort.PriceAscending => Strings.ResellGiftFilterSortPriceLowToHigh,
                GiftMarketSort.PriceDescending => Strings.ResellGiftFilterSortPriceHighToLow,
                GiftMarketSort.Number => Strings.ResellGiftFilterSortNumberLowToHigh,
                _ => Strings.SortByTime
            };
        }

        public static string GetSortShortText(GiftMarketSort sort)
        {
            return sort switch
            {
                GiftMarketSort.PriceAscending or GiftMarketSort.PriceDescending => Strings.ResellGiftFilterSortPriceShort,
                GiftMarketSort.Number => Strings.ResellGiftFilterSortNumberShort,
                _ => Strings.ResellGiftFilterSortDateShort
            };
        }

        public static string GetSortGlyph(GiftMarketSort sort)
        {
            return sort switch
            {
                GiftMarketSort.PriceDescending => Icons.DollarArrowDown16,
                GiftMarketSort.PriceAscending => Icons.DollarArrowUp16,
                GiftMarketSort.Number => Icons.NumberSymbolArrowUp16,
                _ => Icons.CalendarArrowUp16
            };
        }

        private void CreateSortItem(MenuFlyout flyout, GiftMarketSort sort)
        {
            var toggle = new ToggleMenuFlyoutItem();
            toggle.Text = GetSortText(sort);
            toggle.IsChecked = _viewModel.Sort == sort;
            toggle.CommandParameter = sort;
            toggle.Command = new RelayCommand<GiftMarketSort>(_viewModel.SetSort);

            flyout.Items.Add(toggle);
        }

        private void CreateStarsOnlyItem(MenuFlyout flyout, bool starsOnly, string text)
        {
            var toggle = new ToggleMenuFlyoutItem();
            toggle.Text = text;
            toggle.IsChecked = _viewModel.Currencies.IsStarsOnly == starsOnly;
            toggle.CommandParameter = starsOnly;
            toggle.Command = new RelayCommand<bool>(_viewModel.SetStarsOnly);

            flyout.Items.Add(toggle);
        }

        #endregion

        #region Collections

        public void ShowCollections(FrameworkElement target)
        {
            var collections = _viewModel.GetResaleCollections();
            if (collections.Count <= 1 && _viewModel.GiftIds.Count <= 1)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.Items.Add(new MenuFlyoutContent
            {
                Content = new GiftResaleFilterView(_clientService, new CollectionsSource(this, collections)),
                Padding = new Thickness(0)
            });

            flyout.ShowAt(target, FlyoutPlacementMode.Bottom);
        }

        private sealed partial class CollectionsSource : IGiftResaleFilterSource
        {
            private readonly GiftMarketMenus _menus;
            private readonly List<GiftResaleFilterRow> _rows;

            public CollectionsSource(GiftMarketMenus menus, List<AvailableGift> collections)
            {
                _menus = menus;
                _rows = new List<GiftResaleFilterRow>(collections.Count);

                foreach (var gift in collections)
                {
                    var text = gift.ResaleCount > 0
                        ? string.Format("{0} **{1}**", gift.Title, gift.ResaleCount.ToString("N0"))
                        : gift.Title;

                    _rows.Add(new GiftResaleFilterRow(gift.Gift.Id, gift.Title, text, gift.Gift.Sticker, null));
                }
            }

            public IReadOnlyList<GiftResaleFilterRow> Rows => _rows;

            public bool CanSelectAll => false;

            public string EmptyText => Strings.Gift2ResaleFiltersCollectionEmpty;

            public bool IsSelected(long id)
            {
                return _menus._viewModel.GiftIds.Contains(id);
            }

            public void Toggle(long id)
            {
                if (!_menus._viewModel.ToggleCollection(id))
                {
                    ToastPopup.Show(_menus._owner.XamlRoot, Locale.Declension(Strings.R.Gift2ResaleCollectionsLimit, _menus._viewModel.CollectionsLimit), ToastPopupIcon.Info);
                }
            }

            public void SelectAll()
            {
            }
        }

        #endregion

        #region Balance

        public static string GetBalanceText(GiftMarketViewModel viewModel)
        {
            return GetBalanceText(viewModel, false);
        }

        /// <param name="colored">The gold star and blue Gram, which ignore the foreground: only on a neutral surface.</param>
        public static string GetBalanceText(GiftMarketViewModel viewModel, bool colored)
        {
            var text = (colored ? Icons.PremiumStar : Icons.Star14) + " " + viewModel.OwnedStarCount.ToValue();

            var grams = viewModel.GetGramBalance();
            if (grams > 0)
            {
                text += "  " + (colored ? Icons.Ton : Icons.Gram14) + " " + GiftHelper.FormatGramValue(grams);
            }

            return text;
        }

        /// <param name="leaving">Run before another page is opened, to close what the market is shown in.</param>
        public void ShowBalance(FrameworkElement target, INavigationService navigationService, Action leaving)
        {
            _navigationService = navigationService;
            _leaving = leaving;

            var stars = _viewModel.OwnedStarCount.IsPositive();
            var grams = _viewModel.GetGramBalance();

            if (stars && grams > 0)
            {
                var flyout = new MenuFlyout();

                var starsItem = flyout.CreateFlyoutItem(OpenStars, Strings.Gift2BalanceStars, Icons.Star);
                starsItem.KeyboardAcceleratorTextOverride = _viewModel.OwnedStarCount.ToValue();

                var gramsItem = flyout.CreateFlyoutItem(OpenGrams, Strings.Gift2BalanceGrams, Icons.Gram);
                gramsItem.KeyboardAcceleratorTextOverride = GiftHelper.FormatGramValue(grams);

                flyout.ShowAt(target, FlyoutPlacementMode.BottomEdgeAlignedRight);
            }
            else if (grams > 0)
            {
                OpenGrams();
            }
            else
            {
                // No balance at all: the Stars, where they are bought.
                OpenStars();
            }
        }

        private void OpenStars()
        {
            _leaving?.Invoke();
            _navigationService.Navigate(typeof(StarsPage));
        }

        private void OpenGrams()
        {
            _leaving?.Invoke();

            // The wallet pays for the on-chain listings and is where the earnings are moved.
            if (_clientService.Options.CanUseTonWallet)
            {
                _navigationService.NavigateToWallet();
            }
            else
            {
                _navigationService.Navigate(typeof(GramsPage));
            }
        }

        #endregion
    }

    public sealed partial class ResoldGiftsPopup : ModalPopup, IGiftMarketDelegate, IResoldGiftsPopup
    {
        private readonly IClientService _clientService;
        private readonly INavigationService _navigationService;

        private readonly long _giftId;
        private readonly string _title;
        private readonly int _resaleCount;
        private readonly MessageSender _receiverId;

        private readonly DispatcherTimer _searchTimer;

        private GiftMarketMenus _menus;

        private ResoldGiftFilterManager _models;
        private ResoldGiftFilterManager _backdrops;
        private ResoldGiftFilterManager _symbols;

        public GiftMarketViewModel ViewModel => DataContext as GiftMarketViewModel;

        public ResoldGiftsPopup(IClientService clientService, INavigationService navigationService, AvailableGift gift, MessageSender receiverId)
            : this(clientService, navigationService, gift.Gift.Id, gift.Title, gift.ResaleCount, receiverId)
        {
        }

        public ResoldGiftsPopup(IClientService clientService, INavigationService navigationService, UpgradedGift gift, UpgradedGiftValueInfo valueInfo, MessageSender receiverId)
            : this(clientService, navigationService, gift.RegularGiftId, gift.Title, valueInfo.TelegramListedGiftCount, receiverId)
        {
        }

        private ResoldGiftsPopup(IClientService clientService, INavigationService navigationService, long giftId, string title, int resaleCount, MessageSender receiverId)
        {
            InitializeComponent();

            _clientService = clientService;
            _navigationService = navigationService;

            _giftId = giftId;
            _title = title;
            _resaleCount = resaleCount;
            _receiverId = receiverId;

            _searchTimer = new DispatcherTimer();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(350);

            Title = title;

            CollectionsButton.Content = Strings.Gift2ResaleFilterCollection;
            ModelButton.Content = Strings.Gift2ResaleFilterModel;
            BackdropButton.Content = Strings.Gift2ResaleFilterBackdrop;
            SymbolButton.Content = Strings.Gift2ResaleFilterSymbol;

            Opened += OnOpened;
        }

        public override void OnNavigatedTo(object parameter)
        {
            ViewModel.Initialize(_giftId, _title, _resaleCount, _receiverId);
            ScrollingHost.ItemsSource = ViewModel.Items;

            _menus = new GiftMarketMenus(_clientService, ViewModel, this);

            UpdateSort();
            UpdateCollections();
            UpdateCount();
            UpdateBalance();
        }

        protected override void OnLoaded()
        {
            base.OnLoaded();
            _searchTimer.Tick += SearchTimer_Tick;
        }

        protected override void OnUnloaded()
        {
            _searchTimer.Stop();
            _searchTimer.Tick -= SearchTimer_Tick;

            base.OnUnloaded();
        }

        private void OnOpened(ModalPopup sender, ModalPopupOpenedEventArgs args)
        {
            ShowHideSkeleton();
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

            var filter = new ResoldGiftFilterManager(_clientService, this, sender, set);
            filter.UpdateContent();
            return filter;
        }

        public void UpdateCount()
        {
            UpdateSubtitle();
            UpdateFiltersRoot();
            UpdateEmptyState();
        }

        public void UpdateCollections()
        {
            Title = ViewModel.Title;

            var count = ViewModel.GiftIds.Count;

            CollectionsButton.Content = count > 1
                ? Locale.Declension(Strings.R.Gift2ResaleFilterCollections, count)
                : Strings.Gift2ResaleFilterCollection;

            ModelButton.Visibility = count > 1
                ? Visibility.Collapsed
                : Visibility.Visible;

            UpdateFiltersRoot();
        }

        public void UpdateBalance()
        {
            BalanceText.Text = GiftMarketMenus.GetBalanceText(ViewModel);
        }

        public void UpdateAttributes()
        {
            ViewModel.Search();
        }

        #endregion

        private void UpdateSubtitle()
        {
            Subtitle.Text = ViewModel.TotalCount > 0
                ? Locale.Declension(Strings.R.Gift2ResaleCount, ViewModel.TotalCount)
                : Strings.Gift2ResaleNoCount;
        }

        /// <summary>
        /// Never hidden once shown.
        /// </summary>
        private void UpdateFiltersRoot()
        {
            if (ViewModel.CanShowFilters)
            {
                FiltersRoot.Visibility = Visibility.Visible;
            }
        }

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

        private bool _skeletonCollapsed = true;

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
            var size = ScrollingHost.ActualSize;
            var itemHeight = 136 + 4;
            var itemWidth = (size.X - 4) / 3;

            var rows = Math.Min(_resaleCount / 3, Math.Ceiling(size.Y / itemHeight));
            var shapes = new List<CanvasGeometry>();

            for (int i = 0; i < rows; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    shapes.Add(CanvasGeometry.CreateRoundedRectangle(null, 4 + j * itemWidth, 4 + itemHeight * i, itemWidth - 4, itemHeight - 4, 4, 4));
                }
            }

            VisualUtilities.SetSkeleton(ScrollingHost, size, shapes.ToArray());
        }

        private async void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is GiftForResale gift)
            {
                var receivedGift = new ReceivedGift(gift.ReceivedGiftId, null, null, 0, false, false, false, false, false, false, false, 0, new SentGiftUpgraded(gift.Gift), Array.Empty<int>(), 0, 0, false, 0, 0, 0, 0, 0, string.Empty, 0);

                var confirm = await _navigationService.ShowPopupAsync(new ReceivedGiftPopup(_clientService, _navigationService, receivedGift, gift.Gift.OwnerId, _receiverId));
                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                // A gift bought for someone else is sent, and the list is done with.
                if (ViewModel.IsBuyingForSomeoneElse)
                {
                    Hide(ModalPopupResult.Primary);
                }
                else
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
                receivedGiftCell.UpdateGift(_clientService, gift);
            }

            args.Handled = true;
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
            // The query is a filter too, and closing the search drops it.
            HideSearch();
            ViewModel.ClearAll();
        }

        private void Collections_Click(object sender, RoutedEventArgs e)
        {
            _menus.ShowCollections(CollectionsButton);
        }

        #region Search

        private void Search_Click(object sender, RoutedEventArgs e)
        {
            SearchButton.Visibility = Visibility.Collapsed;
            Subtitle.Visibility = Visibility.Collapsed;
            SearchField.Visibility = Visibility.Visible;
            SearchField.Focus(FocusState.Keyboard);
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
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                CloseSearch();
            }
        }

        private void SearchField_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SearchField.Text))
            {
                CloseSearch();
            }
        }

        private void CloseSearch()
        {
            HideSearch();
            ViewModel.SetQuery(null);
        }

        /// <summary>
        /// Puts the field away without searching again.
        /// </summary>
        private void HideSearch()
        {
            _searchTimer.Stop();

            SearchField.Text = string.Empty;
            SearchField.Visibility = Visibility.Collapsed;
            Subtitle.Visibility = Visibility.Visible;
            SearchButton.Visibility = Visibility.Visible;
        }

        #endregion

        #region Balance

        private void Balance_Click(object sender, RoutedEventArgs e)
        {
            _menus.ShowBalance(BalanceButton, _navigationService, Hide);
        }

        #endregion
    }
}
