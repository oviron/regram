// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Globalization;

#nullable enable

namespace Telegram.Tau.Core
{
    public enum TauPeerKind { User, BasicGroup, Supergroup, SecretChat }

    public static class TauFormatters
    {
        public static string FormatBotApiUserId(long userId) => userId.ToString(CultureInfo.InvariantCulture);

        /// <summary>Accepts a positive peer ID or an already negative TDLib chat ID.</summary>
        public static string FormatBotApiBasicGroupId(long basicGroupId) => basicGroupId < 0
            ? FormatBotApiUserId(basicGroupId) : "-" + FormatBotApiUserId(basicGroupId);

        /// <summary>
        /// Applies to both supergroups and channels; negative chat IDs are already encoded.
        /// Matches TDLib's chat ID: -(10^12 + id), computed in decimal so it cannot overflow.
        /// </summary>
        public static string FormatBotApiSupergroupId(long supergroupId) => supergroupId < 0
            ? FormatBotApiUserId(supergroupId)
            : (-(1_000_000_000_000m + supergroupId)).ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// Accepts a TDLib chat ID or a positive peer ID. Secret chats have no Bot API ID.
        /// </summary>
        public static string? FormatBotApiChatId(long tdlibChatId, TauPeerKind peerKind) => peerKind switch
        {
            TauPeerKind.User => FormatBotApiUserId(tdlibChatId),
            TauPeerKind.BasicGroup => FormatBotApiBasicGroupId(tdlibChatId),
            TauPeerKind.Supergroup => FormatBotApiSupergroupId(tdlibChatId),
            TauPeerKind.SecretChat => null,
            _ => throw new ArgumentOutOfRangeException(nameof(peerKind)),
        };

        public static string FormatDcLabel(int dcId) => dcId > 0
            ? "DC " + dcId.ToString(CultureInfo.InvariantCulture) : string.Empty;

        public static string FormatMessageTime(DateTimeOffset localTime, bool includeSeconds,
            bool use24Hour, CultureInfo? culture = null)
        {
            var format = use24Hour
                ? (includeSeconds ? "HH:mm:ss" : "HH:mm")
                : (includeSeconds ? "h:mm:ss tt" : "h:mm tt");
            return localTime.ToString(format, culture ?? CultureInfo.CurrentCulture);
        }
    }
}
