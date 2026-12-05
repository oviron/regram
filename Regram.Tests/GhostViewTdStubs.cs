// Minimal transport shapes for executing the production view adapter without UWP/TDLib.
// These types contain no classification or policy logic.
namespace Telegram.Td.Api;

public abstract class ChatType;
public sealed class ChatTypePrivate : ChatType;
public sealed class ChatTypeSecret : ChatType;
public sealed class ChatTypeBasicGroup : ChatType;
public sealed class ChatTypeSupergroup : ChatType
{
    public bool IsChannel { get; set; }
}
public sealed class Chat
{
    public ChatType Type { get; set; }
}

public abstract class MessageSource;
public sealed class MessageSourceChatHistory : MessageSource;
public sealed class MessageSourceMessageThreadHistory : MessageSource;
public sealed class MessageSourceForumTopicHistory : MessageSource;
public sealed class MessageSourceDirectMessagesChatTopicHistory : MessageSource;
public sealed class MessageSourceOther : MessageSource;
public sealed class MessageSourceSearch : MessageSource;
public sealed class ViewMessages
{
    public long ChatId { get; set; }
    public System.Collections.Generic.IReadOnlyList<long> MessageIds { get; set; }
    public MessageSource Source { get; set; }
    public bool ForceRead { get; set; }
}
