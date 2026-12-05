// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using Telegram.Tau.Core;
using Telegram.Td.Api;

namespace Telegram.Services
{
    public partial class ClientService
    {
        internal static GhostRequest CreateTauGhostViewRequest(ViewMessages view, Chat chat)
        {
            // An unknown chat is not classified as a channel. HideReadReceipts still
            // applies independently, including when the synchronous cache misses.
            var isChannel = chat?.Type is ChatTypeSupergroup { IsChannel: true };
            return new(GhostActionKind.ViewMessages)
            {
                ChatId = view.ChatId,
                ReadMessageId = view.MessageIds?.Count == 1 ? view.MessageIds[0] : 0,
                ForceRead = view.ForceRead,
                IsChannelView = isChannel && IsChannelViewSource(view.Source)
            };
        }

        private static bool IsChannelViewSource(MessageSource source) => source is null
            or MessageSourceChatHistory or MessageSourceMessageThreadHistory
            or MessageSourceForumTopicHistory or MessageSourceDirectMessagesChatTopicHistory
            or MessageSourceOther;
    }
}
