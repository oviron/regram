// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;

#nullable enable

namespace Telegram.Tau.Core
{
    public enum GhostActionKind
    {
        ViewMessages, ReadAllChatMentions, ReadAllForumTopicMentions,
        OpenMessageContent, OpenStory, SendChatAction, SetOnlineOption, SendMessage
    }

    // TDLib treats a missing/empty online option as true. Invalid types are left to TDLib.
    public enum GhostOnlineValue { Reset, True, False, Invalid }

    public abstract record GhostDecision
    {
        public sealed record Allowed : GhostDecision;
        public sealed record Suppressed : GhostDecision;
        public sealed record ScheduleSend(int DelaySeconds) : GhostDecision;
        public static GhostDecision Allow { get; } = new Allowed();
        public static GhostDecision SuppressWithOk { get; } = new Suppressed();
    }

    public sealed record GhostRequest(GhostActionKind Kind)
    {
        public long ChatId { get; init; }
        // Only a singleton ViewMessages may use a reply permit; this is its exact watermark.
        public long ReadMessageId { get; init; }
        public bool ForceRead { get; init; }
        // True only for a channel chat AND a history/thread or automatic view source.
        public bool IsChannelView { get; init; }
        public GhostOnlineValue OnlineValue { get; init; }
        public bool OnlyPreview { get; init; }
        public bool IsSecretChat { get; init; }
        public bool IsAlreadyScheduled { get; init; }
    }

    /// <summary>
    /// One guard per ClientService, bound synchronously to (long)Session.Id (0 is valid).
    /// No identity-dependent startup gap, transport types, wall clock, or ambient read bypass.
    /// All time arguments are monotonic milliseconds, except ScheduledDate's server time.
    /// The caller serializes lifecycle/dispatch with its timer callback.
    /// </summary>
    public sealed class GhostGuard
    {
        public const int ScheduledDelaySeconds = 15; // +12s intent, with margin above TDLib's now+10 cutoff.
        public const int ReadPermitTtlMilliseconds = 5000;
        public long AccountKey { get; }
        public long Generation { get; private set; }
        private long _timerVersion;
        private OfflineTicket? _offline;

        public GhostGuard(long accountKey) => AccountKey = accountKey;

        // TDLib DialogId = -2e12 + signed int32 SecretChatId. Positive secret IDs
        // lie ABOVE -2e12; a single <= comparison would miss half the namespace.
        public static bool IsSecretChatId(long chatId) => chatId != -2000000000000L
            && chatId >= -2000000000000L + int.MinValue && chatId <= -2000000000000L + int.MaxValue;

        public GhostDecision Decide(TauSettingsSnapshot snapshot, GhostRequest request,
            long nowMilliseconds, ReadPermit? readPermit = null)
        {
            var ghost = snapshot.GetGhostSettings(AccountKey);
            if (!snapshot.DangerousFeaturesAllowed || !ghost.Enabled) return GhostDecision.Allow;

            var suppress = request.Kind switch
            {
                GhostActionKind.ViewMessages =>
                    (ghost.HideChannelViews && request.IsChannelView)
                    || (ghost.HideReadReceipts && !ConsumeReadPermit(ghost, request, nowMilliseconds, readPermit)),
                GhostActionKind.ReadAllChatMentions or GhostActionKind.ReadAllForumTopicMentions => ghost.HideReadReceipts,
                GhostActionKind.OpenMessageContent => ghost.HideContentOpened,
                GhostActionKind.OpenStory => ghost.HideStories,
                GhostActionKind.SendChatAction => ghost.HideTyping,
                GhostActionKind.SetOnlineOption => ghost.HideOnline
                    && request.OnlineValue is GhostOnlineValue.True or GhostOnlineValue.Reset,
                _ => false
            };
            if (suppress) return GhostDecision.SuppressWithOk;
            if (request.Kind == GhostActionKind.SendMessage && ghost.SendScheduledWithDelay
                && !request.OnlyPreview && !request.IsSecretChat && !request.IsAlreadyScheduled)
                return new GhostDecision.ScheduleSend(ScheduledDelaySeconds);
            return GhostDecision.Allow;
        }

        public static int ScheduledDate(double serverNow, int delaySeconds)
        {
            if (!double.IsFinite(serverNow) || serverNow <= 0 || delaySeconds < ScheduledDelaySeconds)
                throw new ArgumentOutOfRangeException(nameof(serverNow));
            return checked((int)Math.Ceiling(serverNow) + delaySeconds);
        }

        public sealed class ReadPermit
        {
            internal GhostGuard Owner { get; }
            internal long Generation { get; }
            internal long ChatId { get; }
            internal long MessageId { get; }
            internal long ExpiresAt { get; }
            internal bool Used { get; set; }
            internal ReadPermit(GhostGuard owner, long chatId, long messageId, long now)
            {
                Owner = owner;
                Generation = owner.Generation;
                ChatId = chatId;
                MessageId = messageId;
                ExpiresAt = checked(now + ReadPermitTtlMilliseconds);
            }
        }

        // Called only for a successful, real reply. Pass the permit to that one read request,
        // never to ordinary UI reads, bulk mention/reaction clears, or unrelated topics.
        public ReadPermit? ArmReadOnReply(TauSettingsSnapshot snapshot, long chatId, long replyToMessageId, long nowMilliseconds)
        {
            var ghost = snapshot.GetGhostSettings(AccountKey);
            return snapshot.DangerousFeaturesAllowed && ghost.Enabled && ghost.ReadOnReply && replyToMessageId > 0
                ? new ReadPermit(this, chatId, replyToMessageId, nowMilliseconds) : null;
        }

        private bool ConsumeReadPermit(GhostSettings ghost, GhostRequest request, long now, ReadPermit? permit)
        {
            if (!ghost.ReadOnReply || permit == null) return false;
            lock (permit)
            {
                if (permit.Used || permit.Owner != this || permit.Generation != Generation || now >= permit.ExpiresAt
                    || permit.ChatId != request.ChatId || request.ReadMessageId <= 0 || permit.MessageId != request.ReadMessageId)
                    return false;
                permit.Used = true;
                return true;
            }
        }

        public sealed record OfflineTicket
        {
            internal GhostGuard Owner { get; }
            public long Generation { get; }
            public long Version { get; }
            public long DueAtMilliseconds { get; }
            internal OfflineTicket(GhostGuard owner, long version, long dueAt)
            {
                Owner = owner;
                Generation = owner.Generation;
                Version = version;
                DueAtMilliseconds = dueAt;
            }
        }

        public OfflineTicket? PlanAutoOffline(TauSettingsSnapshot snapshot, long nowMilliseconds)
        {
            _offline = null;
            var ghost = snapshot.GetGhostSettings(AccountKey);
            if (!snapshot.DangerousFeaturesAllowed || !ghost.Enabled || !ghost.HideOnline || ghost.AutoOfflineDelaySeconds == 0)
                return null;
            return _offline = new OfflineTicket(this, ++_timerVersion,
                checked(nowMilliseconds + ghost.AutoOfflineDelaySeconds * 1000L));
        }

        public bool TryConsumeAutoOffline(OfflineTicket? ticket, TauSettingsSnapshot snapshot, long nowMilliseconds)
        {
            if (ticket == null || ticket.Owner != this || _offline != ticket
                || ticket.Generation != Generation || nowMilliseconds < ticket.DueAtMilliseconds)
                return false;
            _offline = null;
            var ghost = snapshot.GetGhostSettings(AccountKey);
            return snapshot.DangerousFeaturesAllowed && ghost.Enabled && ghost.HideOnline && ghost.AutoOfflineDelaySeconds > 0;
        }

        public void Reset()
        {
            Generation++;
            _offline = null;
        }
    }
}
