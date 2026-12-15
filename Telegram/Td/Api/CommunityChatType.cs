//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.Td.Api
{
    /// <summary>
    /// What the current user can do with a chat of a community, which decides the section
    /// the chat is listed under and what clicking it does.
    /// </summary>
    public enum CommunityChatType
    {
        Joined,
        CanView,
        CanSendJoinRequest,
        Hidden
    }
}
