// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Telegram.Tau.Core;
using Telegram.Td.Api;

namespace Telegram.Services
{
    public partial class ClientService
    {
        private readonly object _tauGhostSync = new();
        private GhostGuard _tauGhost;
        private Timer _tauOfflineTimer;
        private GhostGuard.OfflineTicket _tauOfflineTicket;
        private bool _tauGhostRunning;
        private readonly Dictionary<(long ChatId, long MessageId), long> _tauPendingSends = new();

        private void InitializeTauGhost()
        {
            lock (_tauGhostSync)
            {
                // P3.2 must key PerAccountGhostSettings by (long)Session.Id, including 0.
                // SettingsService.UserId is synchronous but mixing its namespace with slot
                // IDs would change the key on login. Options.MyId is never a startup gate.
                _tauGhost ??= new GhostGuard((long)_session.Id);
                StopTauGhost();
                _tauGhostRunning = true;
            }
        }

        private void StopTauGhost(bool clearAccount = false)
        {
            lock (_tauGhostSync)
            {
                _tauGhostRunning = false;
                _tauOfflineTimer?.Dispose();
                _tauOfflineTimer = null;
                _tauOfflineTicket = null;
                _tauGhost?.Reset();
                _tauPendingSends.Clear();
                if (clearAccount)
                    TauSettings.TryUpdate(s => s with
                    {
                        PerAccountGhostSettings = s.PerAccountGhostSettings.Remove((long)_session.Id)
                    });
            }
        }

        internal bool GetTauEffectiveOnline(bool requested)
        {
            var snapshot = TauSettings.Current;
            var ghost = snapshot.GetGhostSettings((long)_session.Id);
            return requested && !(snapshot.DangerousFeaturesAllowed && ghost.Enabled && ghost.HideOnline);
        }

        private bool TryInterceptTauOutgoing(Function function, Action<Telegram.Td.Api.Object> handler)
        {
            try
            {
                lock (_tauGhostSync)
                {
                    var snapshot = TauSettings.Current;
                    if (function is Close or LogOut) StopTauGhost();
                    var request = GetTauGhostRequest(function);
                    if (request == null) return false;
                    var decision = _tauGhost.Decide(snapshot, request, Environment.TickCount64);
                    if (decision is GhostDecision.Suppressed)
                    {
                        CompleteTau(handler, new Ok());
                        return true;
                    }
                    if (function is SendMessage message)
                    {
                        if (!_tauGhostRunning)
                        {
                            CompleteTau(handler, new Error(500, "Ghost client is closing"));
                            return true;
                        }
                        // Own dispatch for both gateway entry points, even when scheduling is
                        // disabled: preserve Message/Error and observe actual send success.
                        SendTauMessage(message, request, decision, handler);
                        return true;
                    }
                    return false;
                }
            }
            catch (Exception error)
            {
                // Fail closed on policy/rewriting failure. Never retry through raw transport.
                Debug.WriteLine(error);
                CompleteTau(handler, new Error(500, "Ghost policy processing failed"));
                return true;
            }
        }

        private GhostRequest GetTauGhostRequest(Function function) => function switch
        {
            ViewMessages view => new(GhostActionKind.ViewMessages)
            {
                ChatId = view.ChatId,
                ReadMessageId = view.MessageIds?.Count == 1 ? view.MessageIds[0] : 0,
                ForceRead = view.ForceRead,
                IsChannelView = view.Source is MessageSourceChatHistory or MessageSourceMessageThreadHistory
                    or MessageSourceForumTopicHistory or MessageSourceDirectMessagesChatTopicHistory
                    // null/Other allows TDLib's automatic source resolution. Protect unknown
                    // chats too; a cold channel cache must not open a view-counter bypass.
                    || ((view.Source == null || view.Source is MessageSourceOther)
                        && (!_chats.TryGetValue(view.ChatId, out var chat) || chat.Type is ChatTypeSupergroup { IsChannel: true }))
            },
            // Compiled schema has no ReadAllMessageThreadMentions or direct-topic mentions.
            // Other readAll* functions also clear read metadata; no reply permit applies.
            ReadAllChatMentions or ReadAllChatReactions or ReadAllChatPollVotes
                or ReadAllDirectMessagesChatTopicReactions => new(GhostActionKind.ReadAllChatMentions),
            ReadAllForumTopicMentions or ReadAllForumTopicReactions or ReadAllForumTopicPollVotes
                => new(GhostActionKind.ReadAllForumTopicMentions),
            OpenMessageContent => new(GhostActionKind.OpenMessageContent),
            OpenStory => new(GhostActionKind.OpenStory),
            SendChatAction => new(GhostActionKind.SendChatAction),
            SetOption { Name: "online" } option => new(GhostActionKind.SetOnlineOption)
            {
                OnlineValue = option.Value switch
                {
                    null or OptionValueEmpty => GhostOnlineValue.Reset,
                    OptionValueBoolean boolean => boolean.Value ? GhostOnlineValue.True : GhostOnlineValue.False,
                    _ => GhostOnlineValue.Invalid
                }
            },
            SendMessage send => new(GhostActionKind.SendMessage)
            {
                ChatId = send.ChatId,
                OnlyPreview = send.Options?.OnlyPreview == true,
                IsSecretChat = GhostGuard.IsSecretChatId(send.ChatId)
                    || (_chats.TryGetValue(send.ChatId, out var chat) && chat.Type is ChatTypeSecret),
                IsAlreadyScheduled = send.Options?.SchedulingState != null
            },
            _ => null
        };

        private void SendTauMessage(SendMessage original, GhostRequest request, GhostDecision decision,
            Action<Telegram.Td.Api.Object> handler)
        {
            var outgoing = original;
            if (decision is GhostDecision.ScheduleSend schedule)
            {
                if (_serverTimeAtSync <= 0) throw new InvalidOperationException("Server time is not synchronized");
                var options = original.Options;
                // Clone every field in the compiled schema; do not mutate caller-owned options.
                var scheduled = new MessageSendOptions
                {
                    SuggestedPostInfo = options?.SuggestedPostInfo,
                    DisableNotification = options?.DisableNotification ?? false,
                    FromBackground = options?.FromBackground ?? false,
                    PaidMessageStarCount = options?.PaidMessageStarCount ?? 0,
                    UpdateOrderOfInstalledStickerSets = options?.UpdateOrderOfInstalledStickerSets ?? false,
                    EffectId = options?.EffectId ?? 0,
                    SendingId = options?.SendingId ?? 0,
                    OnlyPreview = options?.OnlyPreview ?? false,
                    SchedulingState = new MessageSchedulingStateSendAtDate(GhostGuard.ScheduledDate(UnixTime, schedule.DelaySeconds), 0)
                };
                outgoing = new SendMessage(original.ChatId, original.TopicId, original.ReplyTo, scheduled, original.InputMessageContent);
                // Scheduling restrictions (paid/direct-channel chats, live location, etc.)
                // remain TDLib Errors. Never retry such a rejection as an immediate send.
            }
            var replyId = original.ReplyTo is InputMessageReplyToMessage reply ? reply.MessageId : 0;
            var sendSnapshot = TauSettings.Current;
            var sendGhost = sendSnapshot.GetGhostSettings(_tauGhost.AccountKey);
            if (!sendSnapshot.DangerousFeaturesAllowed || !sendGhost.Enabled || !sendGhost.ReadOnReply) replyId = 0;
            var generation = _tauGhost.Generation;
            var completed = 0;
            void Complete(Telegram.Td.Api.Object result)
            {
                if (Interlocked.Exchange(ref completed, 1) != 0) return;
                try
                {
                    lock (_tauGhostSync)
                    {
                        if (_tauGhostRunning && generation == _tauGhost.Generation && !request.OnlyPreview && result is Message sent)
                        {
                            ScheduleTauOffline();
                            if (sent.SchedulingState == null && sent.SendingState == null)
                                ReadTauReply(sent.ChatId, replyId);
                            else
                                _tauPendingSends[(sent.ChatId, sent.Id)] = replyId;
                        }
                    }
                }
                catch (Exception error) { Debug.WriteLine(error); }
                // A side-effect or user callback exception must never lose/replace the real response.
                CompleteTau(handler, result);
            }
            try { _client.Send(outgoing, Complete); }
            catch (Exception error)
            {
                Debug.WriteLine(error);
                Complete(new Error(500, "Ghost send dispatch failed"));
            }
        }

        private void ReadTauReply(long chatId, long replyId)
        {
            var snapshot = TauSettings.Current;
            var now = Environment.TickCount64;
            var permit = _tauGhost.ArmReadOnReply(snapshot, chatId, replyId, now);
            if (permit == null) return;
            var read = new ViewMessages(chatId, new[] { replyId }, new MessageSourceOther(), true);
            if (_tauGhost.Decide(snapshot, GetTauGhostRequest(read), now, permit) is GhostDecision.Allowed)
                _client.Send(read); // The only request carrying this one-use, exact-watermark permit.
        }

        private void ScheduleTauOffline()
        {
            _tauOfflineTimer?.Dispose();
            _tauOfflineTimer = null;
            var ticket = _tauGhost.PlanAutoOffline(TauSettings.Current, Environment.TickCount64);
            _tauOfflineTicket = ticket;
            if (ticket == null) return;
            _tauOfflineTimer = new Timer(_ =>
            {
                try
                {
                    lock (_tauGhostSync)
                    {
                        if (!_tauGhostRunning || !ReferenceEquals(_tauOfflineTicket, ticket)) return;
                        var now = Environment.TickCount64;
                        if (ticket.Generation == _tauGhost.Generation && now < ticket.DueAtMilliseconds)
                        {
                            // Timer resolution may wake slightly early. Keep the deadline;
                            // an old callback must never reschedule the replacement timer.
                            _tauOfflineTimer?.Change(TimeSpan.FromMilliseconds(ticket.DueAtMilliseconds - now), Timeout.InfiniteTimeSpan);
                            return;
                        }
                        _tauOfflineTimer?.Dispose();
                        _tauOfflineTimer = null;
                        _tauOfflineTicket = null;
                        if (!_tauGhost.TryConsumeAutoOffline(ticket, TauSettings.Current, now)) return;
                        // TDLib OnlineManager.cpp:128 ignores false when locally offline.
                        // This is a best-effort reset after sending, not a guaranteed server
                        // offline transition. Never pulse true to work around that limitation.
                        Send(new SetOption("online", new OptionValueBoolean(false)));
                    }
                }
                catch (Exception error) { Debug.WriteLine(error); }
            }, null, TimeSpan.FromMilliseconds(Math.Max(0, ticket.DueAtMilliseconds - Environment.TickCount64)), Timeout.InfiniteTimeSpan);
        }

        private static void CompleteTau(Action<Telegram.Td.Api.Object> handler, Telegram.Td.Api.Object result)
        {
            try { handler?.Invoke(result); }
            catch (Exception error) { Debug.WriteLine(error); }
        }

        private void OnTauIncomingUpdate(Telegram.Td.Api.Object update)
        {
            try
            {
                lock (_tauGhostSync)
                {
                    if (update is UpdateAuthorizationState { AuthorizationState: AuthorizationStateLoggingOut }) StopTauGhost(clearAccount: true);
                    else if (update is UpdateAuthorizationState { AuthorizationState: AuthorizationStateClosing or AuthorizationStateClosed }) StopTauGhost();
                    else if (_tauGhostRunning && update is UpdateMessageSendSucceeded success
                        && _tauPendingSends.Remove((success.Message.ChatId, success.OldMessageId), out var replyId))
                    {
                        ScheduleTauOffline();
                        ReadTauReply(success.Message.ChatId, replyId);
                    }
                    else if (update is UpdateMessageSendFailed failed)
                        _tauPendingSends.Remove((failed.Message.ChatId, failed.OldMessageId));
                    else if (update is UpdateDeleteMessages deleted)
                        foreach (var id in deleted.MessageIds) _tauPendingSends.Remove((deleted.ChatId, id));
                }
            }
            catch (Exception error) { Debug.WriteLine(error); }
        }

        // Raw-send inventory: Initialize's bootstrap options/parameters (online=false before
        // SetTdlibParameters), lifecycle Close, and the guarded send/read dispatches above.
        // Client's constructor GetOption("version") is local capability discovery;
        // Client.Execute here is synchronous diagnostics, outside the request gateway.
        // This stage covers SendMessage only; albums/forwards/inline/ephemeral sends do not
        // promise ReadOnReply, scheduling or auto-offline side effects.
    }
}
