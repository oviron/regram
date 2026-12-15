//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Windows.UI.Xaml.Controls;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// The Show more row under a cut post: a link whose text alone reacts to the pointer, with no
    /// plate behind it.
    /// </summary>
    public sealed partial class NewsShowMoreButton : HyperlinkButton
    {
        public NewsShowMoreButton()
        {
            DefaultStyleKey = typeof(NewsShowMoreButton);
        }
    }
}
