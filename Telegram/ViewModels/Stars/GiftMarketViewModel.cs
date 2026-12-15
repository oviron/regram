//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Wallet;
using Telegram.Td.Api;
using Telegram.ViewModels.Delegates;
using Telegram.Views.Stars.Popups;
using Windows.UI.Xaml.Navigation;

namespace Telegram.ViewModels.Stars
{
    /// <summary>
    /// The resale market: which collections are searched and how, and the listings found.
    /// </summary>
    public partial class GiftMarketViewModel : ViewModelBase, IDelegable<IGiftMarketDelegate>, IHandle, IResoldGiftsDelegate
    {
        private readonly IWalletService _wallet;

        private readonly List<long> _giftIds = new();
        private string _title;
        private int _resaleCount;
        private bool _initialized;

        // Opened on no collection in particular: the collections are picked once the catalog is in.
        private bool _wholeMarket;

        private bool _catalogLoaded;
        private bool _catalogFailed;

        public GiftMarketViewModel(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, IWalletService wallet)
            : base(clientService, settingsService, aggregator)
        {
            _wallet = wallet;
        }

        public IGiftMarketDelegate Delegate { get; set; }

        /// <param name="giftId">The collection to open on, or 0 for the whole market.</param>
        public void Initialize(long giftId, string title, int resaleCount, MessageSender receiverId)
        {
            // A page kept in the navigation cache is navigated to again with the market it had.
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            _wholeMarket = giftId == 0;
            _title = title;
            _resaleCount = resaleCount;

            ReceiverId = receiverId;
            TotalCount = resaleCount;
            IsLoading = true;
            Currencies = new GiftResaleCurrencies(ClientService, receiverId);

            if (_wholeMarket is false)
            {
                _giftIds.Add(giftId);
                Items = new ResoldGiftsCollection(ClientService, this, new[] { giftId }, string.Empty, Order, ReverseOrder, Array.Empty<UpgradedGiftAttributeId>(), Currencies);
            }
            else if (_catalogLoaded)
            {
                OpenWholeMarket();
            }
            else if (_catalogFailed)
            {
                ShowNothingToSearch();
            }
        }

        protected override Task OnNavigatedToAsync(object parameter, NavigationMode mode, NavigationState state)
        {
            // The wallet holds its balance only once something restored it, and the Grams line
            // counts it.
            if (ClientService.Options.CanUseTonWallet)
            {
                RestoreWalletAsync();
            }

            return LoadCatalogAsync();
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateOwnedStarCount>(this, Handle)
                .Subscribe<UpdateOwnedGramCount>(Handle)
                .Subscribe<UpdateWalletState>(Handle);
        }

        private void Handle(UpdateOwnedStarCount update)
        {
            BeginOnUIThread(NotifyBalance);
        }

        private void Handle(UpdateOwnedGramCount update)
        {
            BeginOnUIThread(NotifyBalance);
        }

        private void Handle(UpdateWalletState update)
        {
            BeginOnUIThread(NotifyBalance);
        }

        private void NotifyBalance()
        {
            Delegate?.UpdateBalance();
        }

        private async void RestoreWalletAsync()
        {
            await _wallet.RestoreAsync();
            NotifyBalance();
        }

        public MessageSender ReceiverId { get; private set; }

        /// <summary>
        /// A gift bought for someone else is sent, and the market is done with.
        /// </summary>
        public bool IsBuyingForSomeoneElse => ReceiverId != null && !ReceiverId.IsUser(ClientService.Options.MyId);

        public bool IsWholeMarket => _wholeMarket;

        /// <summary>
        /// The listings the market was opened for, 0 for the whole market.
        /// </summary>
        public int ResaleCount => _resaleCount;

        public GiftResaleCurrencies Currencies { get; private set; }

        public GiftForResaleOrder Order { get; private set; } = new GiftForResaleOrderPrice();

        public bool ReverseOrder { get; private set; }

        public GiftMarketSort Sort { get; private set; } = GiftMarketSort.PriceAscending;

        public string Query { get; private set; }

        public ResoldGiftsCollection Items { get; private set; }

        public int TotalCount { get; private set; }

        public ResoldGiftFilterSet Models { get; private set; }

        public ResoldGiftFilterSet Backdrops { get; private set; }

        public ResoldGiftFilterSet Symbols { get; private set; }

        public IReadOnlyList<AvailableGift> Catalog { get; private set; } = Array.Empty<AvailableGift>();

        public IReadOnlyList<long> GiftIds => _giftIds;

        public bool HasAttributeFilters => Models?.HasFilter == true || Backdrops?.HasFilter == true || Symbols?.HasFilter == true;

        /// <summary>
        /// From 12 listings on, and always while the filters are the only way to listings the
        /// market doesn't open with: Fragment's, an option that starts unticked, or other
        /// collections.
        /// </summary>
        public bool CanShowFilters => Currencies != null && (TotalCount > 12 || Currencies.IsFragmentAvailable || Currencies.HasSourceOffByDefault || _giftIds.Count > 1 || GetResaleCollections().Count > 1);

        #region Search

        public void UpdateItems(ResoldGiftsCollection sender, GiftsForResale gifts, bool updateFilters)
        {
            if (sender != Items)
            {
                return;
            }

            // Replaced even when empty: a source that was just picked can have no listings, and the
            // counts of the one before must not stay.
            if (updateFilters)
            {
                Models = new ResoldGiftFilterSet(gifts.Models);
                Backdrops = new ResoldGiftFilterSet(gifts.Backdrops);
                Symbols = new ResoldGiftFilterSet(gifts.Symbols);

                Delegate?.UpdateFilters();
            }

            IsLoading = false;
            TotalCount = gifts.TotalCount;

            Delegate?.UpdateCount();
        }

        public void Search()
        {
            // The whole market has no collections to search until the catalog is in, which then
            // searches with what was picked meanwhile.
            if (_giftIds.Count == 0)
            {
                return;
            }

            IsLoading = true;
            Currencies.SetMerged(_giftIds.Count > 1 || Query != null);
            Items = new ResoldGiftsCollection(ClientService, this, _giftIds.ToArray(), Query ?? string.Empty, Order, ReverseOrder, GetAttributes(), Currencies);

            Delegate?.UpdateItems();
        }

        public void SetSort(GiftMarketSort sort)
        {
            Sort = sort;
            ReverseOrder = sort == GiftMarketSort.PriceDescending;
            Order = sort switch
            {
                GiftMarketSort.Newest => new GiftForResaleOrderPriceChangeDate(),
                GiftMarketSort.Number => new GiftForResaleOrderNumber(),
                _ => new GiftForResaleOrderPrice()
            };

            Search();
        }

        public void SetStarsOnly(bool starsOnly)
        {
            Currencies.SetStarsOnly(starsOnly);
            Search();
        }

        /// <summary>
        /// False when the query is the one searched already.
        /// </summary>
        public bool SetQuery(string query)
        {
            query = string.IsNullOrWhiteSpace(query)
                ? null
                : query.Trim();

            if (query == Query)
            {
                return false;
            }

            Query = query;
            Search();

            return true;
        }

        public void ClearAttributes()
        {
            ResetAttributes();
            Search();
        }

        /// <summary>
        /// Drops every filter, the query included.
        /// </summary>
        public void ClearAll()
        {
            // With nothing to clear, what is empty is the options the market opens with: all of
            // those shown instead, or one that starts unticked could not be reached from here.
            var nothingToReset = !HasAttributeFilters && !Currencies.HasChanges && Query == null;

            Query = null;
            ResetAttributes();

            if (nothingToReset)
            {
                Currencies.PickAll();
            }
            else
            {
                Currencies.Reset();
            }

            Search();
        }

        private void ResetAttributes()
        {
            Models?.Reset();
            Backdrops?.Reset();
            Symbols?.Reset();

            Delegate?.UpdateFilters();
        }

        private Vector<UpgradedGiftAttributeId> GetAttributes()
        {
            var attributes = new MutableVector<UpgradedGiftAttributeId>();

            // Models belong to one collection, and searching several can't take them.
            if (Models != null && _giftIds.Count == 1)
            {
                attributes.AddRange(Models.GetAttributes());
            }

            if (Backdrops != null)
            {
                attributes.AddRange(Backdrops.GetAttributes());
            }

            if (Symbols != null)
            {
                attributes.AddRange(Symbols.GetAttributes());
            }

            return attributes;
        }

        /// <summary>
        /// One bought for yourself leaves the list, and the count with it.
        /// </summary>
        public void Remove(GiftForResale gift)
        {
            if (Items != null && Items.Remove(gift))
            {
                TotalCount = Math.Max(0, TotalCount - 1);
                Delegate?.UpdateCount();
            }
        }

        #endregion

        #region Collections

        private async Task LoadCatalogAsync()
        {
            var response = await ClientService.SendAsync(new GetAvailableGifts());
            if (response is AvailableGifts catalog)
            {
                Catalog = catalog.Gifts;
                _catalogLoaded = true;

                if (_wholeMarket && _giftIds.Count == 0)
                {
                    OpenWholeMarket();
                }

                Delegate?.UpdateCollections();
            }
            else
            {
                _catalogFailed = true;

                if (_wholeMarket && _giftIds.Count == 0)
                {
                    ShowNothingToSearch();
                }
            }
        }

        public int CollectionsLimit => (int)Math.Max(1, ClientService.Options.GiftResaleSearchGiftCountMax);

        /// <summary>
        /// A search takes a few collections at most, so the whole market opens on those with the
        /// most listings.
        /// </summary>
        private void OpenWholeMarket()
        {
            var giftIds = Catalog
                .Where(x => x.ResaleCount > 0)
                .OrderByDescending(x => x.ResaleCount)
                .Take(CollectionsLimit)
                .Select(x => x.Gift.Id)
                .ToList();

            if (giftIds.Count > 0)
            {
                SetCollections(giftIds);
            }
            else
            {
                ShowNothingToSearch();
            }
        }

        private void ShowNothingToSearch()
        {
            IsLoading = false;
            Delegate?.UpdateCount();
        }

        /// <summary>
        /// The store's gifts that have listings, those searched first.
        /// </summary>
        public List<AvailableGift> GetResaleCollections()
        {
            var picked = new List<AvailableGift>();
            var others = new List<AvailableGift>();

            foreach (var gift in Catalog)
            {
                if (_giftIds.Contains(gift.Gift.Id))
                {
                    picked.Add(gift);
                }
                else if (gift.ResaleCount > 0)
                {
                    others.Add(gift);
                }
            }

            picked.AddRange(others);
            return picked;
        }

        public string Title
        {
            get
            {
                if (_wholeMarket)
                {
                    return _title;
                }
                else if (_giftIds.Count > 1)
                {
                    return Locale.Declension(Strings.R.Gift2ResaleCollectionsTitle, _giftIds.Count);
                }

                foreach (var gift in Catalog)
                {
                    if (_giftIds.Count > 0 && gift.Gift.Id == _giftIds[0] && !string.IsNullOrEmpty(gift.Title))
                    {
                        return gift.Title;
                    }
                }

                return _title;
            }
        }

        /// <summary>
        /// Toggles a collection; the last one searched stays. False when the limit refused it.
        /// </summary>
        public bool ToggleCollection(long giftId)
        {
            var giftIds = new List<long>(_giftIds);

            if (giftIds.Contains(giftId))
            {
                if (giftIds.Count > 1)
                {
                    giftIds.Remove(giftId);
                    SetCollections(giftIds);
                }
            }
            else if (giftIds.Count >= CollectionsLimit)
            {
                return false;
            }
            else
            {
                giftIds.Add(giftId);
                SetCollections(giftIds);
            }

            return true;
        }

        private void SetCollections(List<long> giftIds)
        {
            _giftIds.Clear();
            _giftIds.AddRange(giftIds);

            // The values to filter by belong to the collections searched before: the next first
            // page brings the new ones.
            ResetAttributes();

            Delegate?.UpdateCollections();
            Search();
        }

        #endregion

        #region Balance

        public StarAmount OwnedStarCount => ClientService.OwnedStarCount;

        /// <summary>
        /// The Grams that pay for a listing: the earnings, and the wallet's balance once it is known.
        /// </summary>
        public long GetGramBalance()
        {
            var grams = Math.Max(0, ClientService.OwnedGramCount);

            if (ClientService.Options.CanUseTonWallet && _wallet.State.HasWallet)
            {
                grams += (long)BigInteger.Max(0, _wallet.State.BalanceNanograms);
            }

            return grams;
        }

        #endregion
    }
}
