//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Buffers.Binary;
using System.Linq;
using Telegram.Converters;
using Telegram.Tau.Core;
using Telegram.Td.Api;
using Windows.Globalization;
using Windows.System.UserProfile;

namespace Telegram.Tau.UI
{
    /// <summary>Published on the session aggregator after a Regram setting changes.</summary>
    public sealed class TauSettingsChanged
    {
    }

    /// <summary>
    /// View helpers for the Safe Features, so upstream views only need a one-line call.
    /// </summary>
    public static class TauSafeUi
    {
        // FileManager.h: PERSISTENT_ID_VERSION; FileLocation.h: WEB_LOCATION_FLAG.
        private const byte PersistentIdVersion = 4;
        private const int WebLocationFlag = 1 << 24;

        private static readonly Lazy<bool> _use24Hour = new(() => GlobalizationPreferences.Clocks.FirstOrDefault() != ClockIdentifiers.TwelveHour);

        /// <summary>
        /// The text of the profile ID row, or null to leave the upstream row as is.
        /// The row copies the same value through ProfileViewModel.CopyId.
        /// </summary>
        public static string GetProfileIdLabel(Chat chat, bool showIds)
        {
            var settings = TauSettings.Current;
            var id = settings.ShowBotApiIdInProfile ? GetBotApiId(chat) : null;

            // A personal photo was uploaded by the current user, so its DC says nothing about the peer.
            var dc = settings.ShowDcInProfile && chat.Photo is { IsPersonal: false } photo
                ? TauFormatters.FormatDcLabel(GetDcId(photo.Small))
                : string.Empty;

            if (dc.Length == 0)
            {
                return id;
            }

            id ??= showIds ? (chat.Type is ChatTypePrivate privata ? privata.UserId : chat.Id).ToString() : null;
            return id == null ? dc : id + " · " + dc;
        }

        public static string GetBotApiId(Chat chat)
        {
            return chat.Type switch
            {
                ChatTypePrivate privata => TauFormatters.FormatBotApiUserId(privata.UserId),
                // Secret chats have no Bot API ID of their own, and the row copies the user's.
                ChatTypeSecret secret => TauFormatters.FormatBotApiUserId(secret.UserId),
                ChatTypeBasicGroup basicGroup => TauFormatters.FormatBotApiBasicGroupId(basicGroup.BasicGroupId),
                ChatTypeSupergroup supergroup => TauFormatters.FormatBotApiSupergroupId(supergroup.SupergroupId),
                _ => null
            };
        }

        /// <summary>
        /// TDLib exposes no DC, but a persistent remote file ID is
        /// base64url(zero_encode(type:int32, dc_id:int32, ...) + version + 4).
        /// Returns 0 when the ID is missing, a web location, or in another format.
        /// </summary>
        public static int GetDcId(File file)
        {
            var id = file?.Remote?.Id;
            if (string.IsNullOrEmpty(id))
            {
                return 0;
            }

            var base64 = id.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');

            var bytes = new byte[base64.Length * 3 / 4];
            if (!Convert.TryFromBase64String(base64, bytes, out int length) || length < 3 || bytes[length - 1] != PersistentIdVersion)
            {
                return 0;
            }

            // Same as td::zero_decode, without the trailing version bytes, up to the first 8 bytes.
            Span<byte> head = stackalloc byte[8];
            var count = 0;
            var end = length - 2;

            for (int i = 0; i < end && count < head.Length; i++)
            {
                if (bytes[i] == 0 && i + 1 < end)
                {
                    for (int zeros = bytes[++i]; zeros > 0 && count < head.Length; zeros--)
                    {
                        head[count++] = 0;
                    }
                }
                else
                {
                    head[count++] = bytes[i];
                }
            }

            if (count < head.Length)
            {
                return 0;
            }

            var type = BinaryPrimitives.ReadInt32LittleEndian(head);
            var dcId = BinaryPrimitives.ReadInt32LittleEndian(head.Slice(4));

            return (type & WebLocationFlag) == 0 && dcId > 0 ? dcId : 0;
        }

        public static string FormatMessageTime(int date)
        {
            return TauFormatters.FormatMessageTime(Formatter.ToLocalTime(date), includeSeconds: true, _use24Hour.Value);
        }
    }
}
