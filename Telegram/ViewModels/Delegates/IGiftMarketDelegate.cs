//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.ViewModels.Delegates
{
    public interface IGiftMarketDelegate : IViewModelDelegate
    {
        /// <summary>
        /// A new search replaced the list.
        /// </summary>
        void UpdateItems();

        /// <summary>
        /// The models, backdrops and symbols to filter by were replaced or reset.
        /// </summary>
        void UpdateFilters();

        void UpdateCount();

        /// <summary>
        /// The collections searched, or the catalog they are picked from, changed.
        /// </summary>
        void UpdateCollections();

        void UpdateBalance();
    }
}
