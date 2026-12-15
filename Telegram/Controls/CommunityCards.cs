//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Windows.UI.Xaml.Controls;

namespace Telegram.Controls
{
    /// <summary>
    /// The stack of cards that marks a community's avatar. Give it the avatar's size and put it
    /// in the same cell, before the avatar: it draws past its own left edge, and the avatar
    /// covers the part that falls inside.
    /// </summary>
    public partial class CommunityCards : Control
    {
        public CommunityCards()
        {
            DefaultStyleKey = typeof(CommunityCards);
        }
    }
}
