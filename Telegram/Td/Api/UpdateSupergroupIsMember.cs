//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

namespace Telegram.Td.Api
{
    /// <summary>
    /// Published by ClientService when a cached supergroup's membership changes. TDLib only sends the
    /// new <see cref="Supergroup"/>, and the cache is updated in place before anyone sees it.
    /// </summary>
    public partial class UpdateSupergroupIsMember
    {
        public UpdateSupergroupIsMember(long supergroupId, bool isMember)
        {
            SupergroupId = supergroupId;
            IsMember = isMember;
        }

        public long SupergroupId { get; set; }

        public bool IsMember { get; set; }
    }
}
