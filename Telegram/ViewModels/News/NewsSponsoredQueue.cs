//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.ViewModels.News
{
    /// <summary>
    /// One feed's sponsored messages: those waiting for a place, those placed, and the spacing TDLib
    /// asks for. The list places them, as only it knows what is on screen.
    /// </summary>
    public partial class NewsSponsoredQueue
    {
        // Between the ads after the first, for an answer that gives no spacing.
        private const int DefaultBetween = 10;

        private readonly IClientService _clientService;
        private readonly bool _forRecommendations;

        private bool _loading;
        private bool _exhausted;
        private bool _spacingSet;

        public NewsSponsoredQueue(IClientService clientService, bool forRecommendations)
        {
            _clientService = clientService;
            _forRecommendations = forRecommendations;
        }

        public List<NewsFeedEntry> Pending { get; } = new();

        /// <summary>
        /// In feed order. A hidden ad stays: its place still spaces the next one.
        /// </summary>
        public List<NewsFeedEntry> Placed { get; } = new();

        /// <summary>
        /// Posts before the first ad.
        /// </summary>
        public int FirstAfter { get; private set; } = 1;

        /// <summary>
        /// Posts between an ad and the next.
        /// </summary>
        public int Between { get; private set; } = DefaultBetween;

        public bool CanLoad => !_loading && !_exhausted && Pending.Count == 0;

        public NewsFeedEntry LastPlaced => Placed.Count > 0 ? Placed[^1] : null;

        public event EventHandler Loaded;

        /// <summary>
        /// Asks for more ads, unless some wait, a request runs or TDLib had none since the feed was
        /// opened.
        /// </summary>
        public async void Load()
        {
            if (!CanLoad)
            {
                return;
            }

            _loading = true;

            var response = await _clientService.SendAsync(new GetNewsfeedSponsoredMessages(_forRecommendations));

            _loading = false;

            if (response is not NewsfeedSponsoredMessages ads || ads.Messages.Count == 0)
            {
                _exhausted = true;
                return;
            }

            Between = ads.MessagesBetween > 0 ? ads.MessagesBetween : DefaultBetween;

            // Counted from the feed's top, so the first answer's is the one that holds.
            if (!_spacingSet)
            {
                _spacingSet = true;
                FirstAfter = Math.Max(1, ads.MessagesBeforeFirst);
            }

            foreach (var message in ads.Messages)
            {
                Pending.Add(new NewsFeedEntry(message));
            }

            Loaded?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// The feed was opened again: TDLib is asked anew even if it had no ads.
        /// </summary>
        public void NewSession()
        {
            _exhausted = false;
        }

        public void ClearPlacements()
        {
            Placed.Clear();
        }

        /// <summary>
        /// Takes back an ad whose post left the feed: the next one would have nothing to be spaced
        /// from. One not viewed yet goes back ahead of the waiting ones.
        /// </summary>
        public void Unplace(NewsFeedEntry ad)
        {
            if (Placed.Remove(ad))
            {
                ad.After = null;

                if (!ad.IsViewed)
                {
                    Pending.Insert(0, ad);
                }
            }
        }
    }
}
