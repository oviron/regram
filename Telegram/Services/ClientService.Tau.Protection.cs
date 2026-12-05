// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Telegram.Tau.Core;
using Telegram.Tau.Database;
using Telegram.Td.Api;
using TdObject = Telegram.Td.Api.Object;

#nullable enable

namespace Telegram.Services
{
    public partial class ClientService
    {
        private readonly object _tauProtectionSync = new();
        private readonly Dictionary<(long ChatId, long MessageId), (TauCopyItem Item, bool? Secret, bool ViewOnce, int FileId)> _tauViewOnce = new();
        private readonly HashSet<(long ChatId, long MessageId)> _tauOrdinaryMessages = new();
        // Arrays are replaced, never mutated: CommitFile can capture an immutable batch in O(1).
        private readonly Dictionary<int, TauCopyItem[]> _tauViewOnceByFile = new();
        private readonly Dictionary<int, (string Path, long Size)> _tauProtectionFiles = new();
        // Dedicated single writer: construction, copy, lookup and account cleanup all run here.
        private readonly RegramDatabaseQueue _tauKeeperQueue = new();
        private ViewOnceKeeper? _tauKeeper;
        private long _tauProtectionGeneration;
        private bool _tauProtectionRunning;
        private long _tauProtectionUserId;
        public Exception? LastTauProtectionError { get; private set; }

        private void InitializeTauProtection()
        {
            lock (_tauProtectionSync)
            {
                _tauProtectionGeneration++;
                _tauProtectionRunning = true;
                _tauProtectionUserId = _settings.UserId;
            }
        }

        // Only the keeper queue may access _tauKeeper. Never enter with the tracking lock held.
        private ViewOnceKeeper GetTauKeeper(long owner)
        {
            if (owner <= 0) throw new InvalidOperationException("Account identity is not known");
            return _tauKeeper ??= new ViewOnceKeeper(Path.Combine(TauLocalPath, "Regram", "Kept"),
                (long)_session.Id, () => TauSettings.Current, owner + (_settings.UseTestDC ? ":test" : ":production"));
        }

        // Never call while owning _tauGhostSync: Close may wait for a copy to complete.
        private void StopTauProtection(bool clearAccount = false)
        {
            lock (_tauProtectionSync)
            {
                _tauProtectionRunning = false;
                _tauProtectionGeneration++;
                _tauViewOnce.Clear();
                _tauViewOnceByFile.Clear();
                _tauProtectionFiles.Clear();
                _tauOrdinaryMessages.Clear();
                _tauKeeperQueue.Enqueue(() =>
                {
                    try
                    {
                        if (clearAccount) (_tauKeeper ?? new ViewOnceKeeper(Path.Combine(TauLocalPath, "Regram", "Kept"),
                            (long)_session.Id, () => TauSettings.Current, "logged-out")).Close(true);
                        else _tauKeeper?.Close();
                    }
                    finally { _tauKeeper = null; }
                }, RecordTauProtectionError);
            }
            _tauKeeperQueue.Read(() => true); // Logout/close finishes cleanup outside the memory lock.
        }

        private void RecordTauProtectionError(Exception error)
        {
            LastTauProtectionError = error;
            Debug.WriteLine(error);
        }

        private bool? TauSecretChat(long chatId) => TryGetChat(chatId, out var chat) ? chat.Type switch
        {
            ChatTypeSecret => true,
            ChatTypePrivate or ChatTypeBasicGroup or ChatTypeSupergroup => false,
            _ => null
        } : null;

        private static bool IsTauViewOnce(Message message) => ViewOnceKeeper.IsViewOnce(message.Content switch
        {
            MessagePhoto p => p.IsSecret,
            MessageVideo v => v.IsSecret,
            MessageVideoNote v => v.IsSecret,
            _ => false
        }, message.SelfDestructType is MessageSelfDestructTypeImmediately,
            message.SelfDestructType is MessageSelfDestructTypeTimer);

        private void CaptureTauProtectionMessage(Message message)
        {
            lock (_tauProtectionSync)
            {
                if (!_tauProtectionRunning) return;
                var key = (message.ChatId, message.Id);
                // Expired snapshots must not replace the original retained content metadata.
                if (message.Content is MessageExpiredPhoto or MessageExpiredVideo or MessageExpiredVoiceNote or MessageExpiredVideoNote)
                    return;
                var viewOnce = IsTauViewOnce(message);
                RemoveTauViewOnce(key);
                if (!viewOnce) { _tauOrdinaryMessages.Add(key); return; }
                _tauOrdinaryMessages.Remove(key);
                try
                {
                    var item = DescribeTauCopy(message);
                    var secret = TauSecretChat(message.ChatId);
                    var fileId = TauProtectionFile(message.Content)?.Id ?? 0;
                    _tauViewOnce[key] = (item, secret, true, fileId);
                    _tauViewOnceByFile.TryGetValue(fileId, out var items);
                    _tauViewOnceByFile[fileId] = (items ?? Array.Empty<TauCopyItem>()).Append(item).ToArray();
                    var pending = _tauProtectionFiles.TryGetValue(fileId, out var file)
                        ? item with { LocalPath = file.Path, IsDownloadingCompleted = true, Size = file.Size } : item;
                    var generation = _tauProtectionGeneration;
                    _tauKeeperQueue.Enqueue(() => ResolveTauKeptMediaCore(key.ChatId, key.Id, generation, pending), RecordTauProtectionError);
                }
                catch (Exception error) { RecordTauProtectionError(error); }
            }
        }

        // Caller owns _tauProtectionSync; no Keeper access or disk operations here.
        private void RemoveTauViewOnce((long ChatId, long MessageId) key)
        {
            if (_tauViewOnce.Remove(key, out var tracked) && _tauViewOnceByFile.TryGetValue(tracked.FileId, out var items))
            {
                var remaining = items.Where(item => (item.ChatId, item.MessageId) != key).ToArray();
                if (remaining.Length == 0) _tauViewOnceByFile.Remove(tracked.FileId);
                else _tauViewOnceByFile[tracked.FileId] = remaining;
            }
        }

        // Both parser implementations converge on CommitFile, before UpdateFile dispatch.
        private void OnTauProtectionFile(Telegram.Td.Api.File file)
        {
            if (file.Local?.IsDownloadingCompleted != true) return;
            lock (_tauProtectionSync)
            {
                if (!_tauProtectionRunning) return;
                // O(1) immutable snapshot, including downloads completed before tracking/consent.
                var completed = (Path: file.Local.Path, Size: file.Size);
                _tauProtectionFiles[file.Id] = completed;
                if (!_tauViewOnceByFile.TryGetValue(file.Id, out var items)) return;
                var generation = _tauProtectionGeneration;
                _tauKeeperQueue.Enqueue(() =>
                {
                    foreach (var item in items)
                    {
                        try
                        {
                            ResolveTauKeptMediaCore(item.ChatId, item.MessageId, generation,
                                item with { LocalPath = completed.Path, IsDownloadingCompleted = true, Size = completed.Size });
                        }
                        catch (Exception error) { RecordTauProtectionError(error); }
                    }
                }, RecordTauProtectionError);
            }
        }

        private void OnTauProtectionUpdate(TdObject update)
        {
            if (update is UpdateOption { Name: "my_id", Value: OptionValueInteger user })
            {
                lock (_tauProtectionSync)
                {
                    if (_tauProtectionUserId != user.Value)
                    {
                        _tauProtectionGeneration++;
                        _tauViewOnce.Clear();
                        _tauViewOnceByFile.Clear();
                        _tauProtectionFiles.Clear();
                        _tauOrdinaryMessages.Clear();
                        _tauKeeperQueue.Enqueue(() =>
                        {
                            try { _tauKeeper?.Close(); }
                            finally { _tauKeeper = null; }
                        }, RecordTauProtectionError);
                        _tauProtectionUserId = user.Value;
                    }
                }
                return;
            }
            if (update is UpdateNewMessage received) CaptureTauProtectionMessage(received.Message);
            else if (update is UpdateFile file) OnTauProtectionFile(file.File);
            else if (update is UpdateMessageContentOpened opened) EnqueueTauKeptMedia(opened.ChatId, opened.MessageId);
            else if (update is UpdateMessageContent edited)
            {
                // Resolve by message identity, even after TDLib has deleted its file and ID.
                if (edited.NewContent is MessageExpiredPhoto or MessageExpiredVideo or MessageExpiredVoiceNote or MessageExpiredVideoNote)
                    EnqueueTauKeptMedia(edited.ChatId, edited.MessageId);
                else
                {
                    lock (_tauProtectionSync)
                    {
                        var key = (edited.ChatId, edited.MessageId);
                        _tauOrdinaryMessages.Remove(key);
                        // Content updates carry no message-level TTL. Preserve a known TTL,
                        // otherwise leave classification unknown until a complete Message arrives.
                        if (_tauViewOnce.ContainsKey(key) || edited.NewContent is MessagePhoto { IsSecret: true }
                            or MessageVideo { IsSecret: true } or MessageVideoNote { IsSecret: true })
                            CaptureTauProtectionMessage(new Message { ChatId = edited.ChatId, Id = edited.MessageId,
                                Content = edited.NewContent, SelfDestructType = new MessageSelfDestructTypeImmediately() });
                    }
                }
            }
            else if (update is UpdateDeleteMessages deleted)
            {
                // Secret TTL can delete the whole message. The retained identity survives.
                lock (_tauProtectionSync)
                    foreach (var id in deleted.MessageIds)
                    {
                        RemoveTauViewOnce((deleted.ChatId, id));
                        _tauOrdinaryMessages.Remove((deleted.ChatId, id));
                    }
            }
        }

        private Action<TdObject> WrapTauProtectionResponse(Action<TdObject>? handler)
        {
            long generation;
            lock (_tauProtectionSync) generation = _tauProtectionGeneration;
            return result =>
            {
                try
                {
                    lock (_tauProtectionSync)
                    {
                        if (_tauProtectionRunning && generation == _tauProtectionGeneration)
                        {
                            var messages = result switch
                            {
                                Message m => new[] { m },
                                Messages m => m.MessagesValue.ToArray(),
                                FoundMessages m => m.Messages.ToArray(),
                                FoundChatMessages m => m.Messages.ToArray(),
                                MessageThreadInfo m => m.Messages.ToArray(),
                                MessageLinkInfo { Message: not null } m => new[] { m.Message },
                                _ => Array.Empty<Message>()
                            };
                            foreach (var message in messages) CaptureTauProtectionMessage(message);
                        }
                    }
                }
                catch (Exception error) { RecordTauProtectionError(error); }
                CompleteTau(handler!, result);
            };
        }

        private static bool IsTauProtectionRead(Function function) => function is GetMessage or GetMessageLocally or GetMessages or GetChatHistory or GetMessageThreadHistory
                or SearchChatMessages or SearchMessages or SearchSecretMessages or GetChatScheduledMessages
                or GetChatPinnedMessage or GetMessageThread or GetMessageLinkInfo or GetRepliedMessage or GetChatMessageByDate
                or GetDirectMessagesChatTopicHistory or GetDirectMessagesChatTopicMessageByDate
                or GetSavedMessagesTopicHistory or GetSavedMessagesTopicMessageByDate or SearchSavedMessages or SearchCallMessages
                or SearchOutgoingDocumentMessages or SearchPublicMessagesByTag or SearchChatRecentLocationMessages
                or GetForumTopicHistory;

        private bool TryDispatchTauProtectionRead(Function function, Action<TdObject> handler)
        {
            if (!IsTauProtectionRead(function)) return false;
            try { _client.Send(function, handler); }
            catch (Exception error) { RecordTauProtectionError(error); CompleteTau(handler, new Error(500, "Message metadata request failed")); }
            return true;
        }

        private bool TryInterceptTauKeeperOpen(Function function, Action<TdObject> handler)
        {
            if (function is not OpenMessageContent open) return false;
            try
            {
                var snapshot = TauSettings.Current;
                if (!ViewOnceKeeper.IsViewOnceEligible(snapshot, false)) return false;
                if (TauSecretChat(open.ChatId) == true && !ViewOnceKeeper.IsViewOnceEligible(snapshot, true)) return false;
                long generation;
                bool running, ordinary, tracked;
                lock (_tauProtectionSync)
                {
                    running = _tauProtectionRunning;
                    generation = _tauProtectionGeneration;
                    ordinary = _tauOrdinaryMessages.Contains((open.ChatId, open.MessageId));
                    tracked = _tauViewOnce.ContainsKey((open.ChatId, open.MessageId));
                }
                if (!running) { CompleteTau(handler, new Ok()); return true; }
                if (ordinary) return false;
                if (tracked)
                {
                    var secret = TauSecretChat(open.ChatId);
                    // Unknown chat type fails closed for retention and for the outgoing receipt.
                    if (secret != null && !ViewOnceKeeper.CanRetain(snapshot, secret)) return false;
                    EnqueueTauKeptMedia(open.ChatId, open.MessageId, generation);
                    CompleteTau(handler, new Ok());
                    return true;
                }
                // IDs alone cannot prove this is ordinary media. Delay completion until the
                // lookup classifies it. Errors retain suppression; ordinary media re-enters
                // the gateway so the current Ghost policy still decides its receipt.
                _ = ResolveTauOpenMetadataAsync(open, handler, generation);
                return true;
            }
            catch (Exception error)
            {
                RecordTauProtectionError(error);
                CompleteTau(handler, new Ok());
                return true;
            }
        }

        private async Task ResolveTauOpenMetadataAsync(OpenMessageContent open, Action<TdObject> handler, long generation)
        {
            int completed = 0;
            void Complete(TdObject result)
            {
                if (System.Threading.Interlocked.Exchange(ref completed, 1) == 0) CompleteTau(handler, result);
            }
            try
            {
                var result = await SendAsync(new GetMessage(open.ChatId, open.MessageId));
                bool ordinary;
                lock (_tauProtectionSync)
                {
                    ordinary = _tauProtectionRunning && generation == _tauProtectionGeneration && result is Message message
                        && message.ChatId == open.ChatId && message.Id == open.MessageId
                        && _tauOrdinaryMessages.Contains((open.ChatId, open.MessageId));
                }
                if (ordinary) { Send(open, Complete); return; }
                EnqueueTauKeptMedia(open.ChatId, open.MessageId, generation);
                if (result is Error error) RecordTauProtectionError(new IOException(error.Message));
            }
            catch (Exception error) { RecordTauProtectionError(error); }
            Complete(new Ok());
        }

        // Receive/Send paths only enqueue. Own the fallback metadata before deletion can untrack it.
        private void EnqueueTauKeptMedia(long chatId, long messageId, long? expectedGeneration = null)
        {
            lock (_tauProtectionSync)
            {
                var generation = _tauProtectionGeneration;
                if (!_tauProtectionRunning || (expectedGeneration.HasValue && expectedGeneration.Value != generation)) return;
                TauCopyItem? pending = null;
                if (_tauViewOnce.TryGetValue((chatId, messageId), out var tracked))
                {
                    pending = tracked.Item;
                    if (_tauProtectionFiles.TryGetValue(tracked.FileId, out var file))
                        pending = pending with { LocalPath = file.Path, IsDownloadingCompleted = true, Size = file.Size };
                }
                _tauKeeperQueue.Enqueue(() => ResolveTauKeptMediaCore(chatId, messageId, generation, pending), RecordTauProtectionError);
            }
        }

        /// <summary>P5.2 gallery/save-as query; waits for FIFO/disk work. Never call from TDLib receive or Send/OpenMessageContent.</summary>
        public (KeptMediaEntry Entry, string Path)? GetTauKeptMedia(long chatId, long messageId)
        {
            long generation;
            lock (_tauProtectionSync) generation = _tauProtectionGeneration;
            return ReadTauKeptMedia(chatId, messageId, generation);
        }

        private (KeptMediaEntry Entry, string Path)? ReadTauKeptMedia(long chatId, long messageId, long generation)
        {
            try
            {
                lock (_tauProtectionSync)
                {
                    if (!_tauProtectionRunning || generation != _tauProtectionGeneration) return null;
                }
                // FIFO barrier joins a pending copy; fallback retries late consent/earlier I/O failure.
                var result = _tauKeeperQueue.Read(() => ResolveTauKeptMediaCore(chatId, messageId, generation));
                lock (_tauProtectionSync)
                    return _tauProtectionRunning && generation == _tauProtectionGeneration ? result : null;
            }
            catch (Exception error) { RecordTauProtectionError(error); return null; }
        }

        // Runs only on the single writer. Capture immutable metadata, then release the memory lock
        // before even constructing/resolving the store (both can touch disk).
        private (KeptMediaEntry Entry, string Path)? ResolveTauKeptMediaCore(long chatId, long messageId, long generation, TauCopyItem? pending = null)
        {
            TauCopyItem? item = pending;
            bool? secret;
            long owner;
            lock (_tauProtectionSync)
            {
                if (!_tauProtectionRunning || generation != _tauProtectionGeneration) return null;
                secret = TauSecretChat(chatId);
                if (!ViewOnceKeeper.CanRetain(TauSettings.Current, secret)) return null;
                owner = _tauProtectionUserId;
                if (item == null && _tauViewOnce.TryGetValue((chatId, messageId), out var tracked))
                {
                    item = tracked.Item;
                    if (_tauProtectionFiles.TryGetValue(tracked.FileId, out var file))
                        item = item with { LocalPath = file.Path, IsDownloadingCompleted = true, Size = file.Size };
                }
            }
            var keeper = GetTauKeeper(owner);
            var kept = keeper.Resolve(chatId, messageId);
            if (kept == null && item is { IsDownloadingCompleted: true } && !string.IsNullOrEmpty(item.LocalPath))
            {
                keeper.Preserve(item, secret);
                kept = keeper.Resolve(chatId, messageId);
            }
            return kept;
        }

        public async Task<IReadOnlyList<TdObject>> SendForwardAsCopyAsync(IEnumerable<Message> source, long chatId,
            MessageTopic? topicId = null, InputMessageReplyTo? replyTo = null, MessageSendOptions? options = null)
        {
            var results = new List<TdObject>();
            try
            {
                long generation;
                lock (_tauProtectionSync) generation = _tauProtectionGeneration;
                var messages = source.ToArray();
                // Unknown sources and secret content cannot silently become protected copies.
                if (messages.Any(m => TauSecretChat(m.ChatId) != false || IsTauViewOnce(m)))
                    return new TdObject[] { new Error(400, "Unknown, secret or self-destructing source") };
                var snapshot = TauSettings.Current;
                var plans = ForwardAsCopyBuilder.Build(snapshot, messages.Select(DescribeTauCopy));
                foreach (var plan in plans)
                {
                    var contents = plan.Items.Select(CreateTauCopyInput).ToArray();
                    foreach (var item in plan.Items) ForwardAsCopyBuilder.Validate(item);
                    Task<TdObject> pending;
                    lock (_tauProtectionSync)
                    {
                        if (!_tauProtectionRunning || generation != _tauProtectionGeneration
                            || !ContentProtectionGuard.CanBypassProtection(TauSettings.Current))
                        { results.Add(new Error(400, "Copy policy revoked or account closed")); return results; }
                        Function send = plan.IsAlbum
                            ? new SendMessageAlbum(chatId, topicId, replyTo, options, contents)
                            : new SendMessage(chatId, topicId, replyTo, options, contents[0]);
                        pending = SendAsync(send);
                    }
                    var result = await pending;
                    results.Add(result);
                    if (result is Error) break; // No retry or duplicate dispatch after a partial success.
                }
            }
            catch (Exception error) { RecordTauProtectionError(error); results.Add(new Error(400, error.Message)); }
            return results;
        }

        private static Telegram.Td.Api.File? TauProtectionFile(MessageContent content) => content switch
        {
            MessagePhoto p => p.Photo.Sizes.LastOrDefault()?.Photo,
            MessageVideo v => v.Video.VideoValue,
            MessageAudio a => a.Audio.AudioValue,
            MessageVoiceNote v => v.VoiceNote.Voice,
            MessageVideoNote v => v.VideoNote.Video,
            MessageAnimation a => a.Animation.AnimationValue,
            MessageDocument d => d.Document.DocumentValue,
            _ => null
        };

        private static TauCopyItem DescribeTauCopy(Message message)
        {
            var c = message.Content;
            var kind = c switch
            {
                MessageText => TauCopyKind.Text, MessagePhoto => TauCopyKind.Photo, MessageVideo => TauCopyKind.Video,
                MessageAudio => TauCopyKind.Audio, MessageVoiceNote => TauCopyKind.VoiceNote, MessageVideoNote => TauCopyKind.VideoNote,
                MessageAnimation => TauCopyKind.Animation, MessageDocument => TauCopyKind.Document,
                _ => throw new NotSupportedException("Unsupported copy content: " + c.GetType().Name)
            };
            var text = c switch
            {
                MessageText t => t.Text, MessagePhoto p => p.Caption, MessageVideo v => v.Caption,
                MessageAudio a => a.Caption, MessageVoiceNote v => v.Caption, MessageAnimation a => a.Caption,
                MessageDocument d => d.Caption, _ => null
            };
            var file = TauProtectionFile(c);
            var item = new TauCopyItem(message.ChatId, message.Id, kind)
            {
                MediaAlbumId = message.MediaAlbumId, Text = text?.Text ?? "",
                Entities = text?.Entities.Select(DescribeTauEntity).ToArray() ?? Array.Empty<TauCopyEntity>(),
                LocalPath = file?.Local?.Path, IsDownloadingCompleted = file?.Local?.IsDownloadingCompleted == true, Size = file?.Size ?? 0
            };
            return c switch
            {
                MessagePhoto p => item with { Width = p.Photo.Sizes.LastOrDefault()?.Width ?? 0, Height = p.Photo.Sizes.LastOrDefault()?.Height ?? 0,
                    ShowCaptionAboveMedia = p.ShowCaptionAboveMedia, HasSpoiler = p.HasSpoiler },
                MessageVideo v => item with { Width = v.Video.Width, Height = v.Video.Height, Duration = v.Video.Duration,
                    FileName = v.Video.FileName, MimeType = v.Video.MimeType, SupportsStreaming = v.Video.SupportsStreaming,
                    StartTimestamp = v.StartTimestamp, ShowCaptionAboveMedia = v.ShowCaptionAboveMedia, HasSpoiler = v.HasSpoiler },
                MessageAudio a => item with { Duration = a.Audio.Duration, Title = a.Audio.Title, Performer = a.Audio.Performer,
                    FileName = a.Audio.FileName, MimeType = a.Audio.MimeType },
                MessageVoiceNote v => item with { Duration = v.VoiceNote.Duration, Waveform = v.VoiceNote.Waveform.ToArray(), MimeType = v.VoiceNote.MimeType },
                MessageVideoNote v => item with { Duration = v.VideoNote.Duration, Width = v.VideoNote.Length, Height = v.VideoNote.Length },
                MessageAnimation a => item with { Duration = a.Animation.Duration, Width = a.Animation.Width, Height = a.Animation.Height,
                    FileName = a.Animation.FileName, MimeType = a.Animation.MimeType, ShowCaptionAboveMedia = a.ShowCaptionAboveMedia, HasSpoiler = a.HasSpoiler },
                MessageDocument d => item with { FileName = d.Document.FileName, MimeType = d.Document.MimeType },
                _ => item
            };
        }

        private static TauCopyEntity DescribeTauEntity(TextEntity e)
        {
            var argument = e.Type switch { TextEntityTypeTextUrl t => t.Url, TextEntityTypePreCode p => p.Language, _ => null };
            long value = e.Type switch { TextEntityTypeMentionName m => m.UserId, TextEntityTypeCustomEmoji c => c.CustomEmojiId,
                TextEntityTypeMediaTimestamp t => t.MediaTimestamp, TextEntityTypeDateTime d => d.UnixTime, _ => 0 };
            var absolute = (e.Type as TextEntityTypeDateTime)?.FormattingType as DateTimeFormattingTypeAbsolute;
            return new(e.Offset, e.Length, e.Type.GetType().Name, argument, value,
                absolute?.TimePrecision.GetType().Name, absolute?.DatePrecision.GetType().Name, absolute?.ShowDayOfWeek ?? false);
        }

        private static DateTimePartPrecision TauPrecision(string? kind) => kind switch
        {
            nameof(DateTimePartPrecisionShort) => new DateTimePartPrecisionShort(),
            nameof(DateTimePartPrecisionLong) => new DateTimePartPrecisionLong(),
            _ => new DateTimePartPrecisionNone()
        };

        private static TextEntity CreateTauEntity(TauCopyEntity e) => new(e.Offset, e.Length, e.Kind switch
        {
            nameof(TextEntityTypeMention) => new TextEntityTypeMention(), nameof(TextEntityTypeHashtag) => new TextEntityTypeHashtag(),
            nameof(TextEntityTypeCashtag) => new TextEntityTypeCashtag(), nameof(TextEntityTypeBotCommand) => new TextEntityTypeBotCommand(),
            nameof(TextEntityTypeUrl) => new TextEntityTypeUrl(), nameof(TextEntityTypeEmailAddress) => new TextEntityTypeEmailAddress(),
            nameof(TextEntityTypePhoneNumber) => new TextEntityTypePhoneNumber(), nameof(TextEntityTypeBankCardNumber) => new TextEntityTypeBankCardNumber(),
            nameof(TextEntityTypeTonAddress) => new TextEntityTypeTonAddress(), nameof(TextEntityTypeBold) => new TextEntityTypeBold(),
            nameof(TextEntityTypeItalic) => new TextEntityTypeItalic(), nameof(TextEntityTypeUnderline) => new TextEntityTypeUnderline(),
            nameof(TextEntityTypeStrikethrough) => new TextEntityTypeStrikethrough(), nameof(TextEntityTypeSpoiler) => new TextEntityTypeSpoiler(),
            nameof(TextEntityTypeCode) => new TextEntityTypeCode(), nameof(TextEntityTypePre) => new TextEntityTypePre(),
            nameof(TextEntityTypePreCode) => new TextEntityTypePreCode(e.Argument!), nameof(TextEntityTypeBlockQuote) => new TextEntityTypeBlockQuote(),
            nameof(TextEntityTypeExpandableBlockQuote) => new TextEntityTypeExpandableBlockQuote(), nameof(TextEntityTypeTextUrl) => new TextEntityTypeTextUrl(e.Argument!),
            nameof(TextEntityTypeMentionName) => new TextEntityTypeMentionName(e.Value), nameof(TextEntityTypeCustomEmoji) => new TextEntityTypeCustomEmoji(e.Value),
            nameof(TextEntityTypeMediaTimestamp) => new TextEntityTypeMediaTimestamp(checked((int)e.Value)),
            nameof(TextEntityTypeDateTime) => new TextEntityTypeDateTime(checked((int)e.Value), e.TimePrecision == null
                ? new DateTimeFormattingTypeRelative() : new DateTimeFormattingTypeAbsolute(TauPrecision(e.TimePrecision), TauPrecision(e.DatePrecision), e.ShowDayOfWeek)),
            _ => throw new NotSupportedException("Unsupported text entity: " + e.Kind)
        });

        private static InputMessageContent CreateTauCopyInput(TauCopyItem item)
        {
            var text = new FormattedText(item.Text, item.Entities.Select(CreateTauEntity).ToArray());
            var file = item.Kind == TauCopyKind.Text ? null : new InputFileLocal(item.LocalPath!);
            return item.Kind switch
            {
                TauCopyKind.Text => new InputMessageText(text, null, false),
                TauCopyKind.Photo => new InputMessagePhoto(new InputPhoto(file!, null, null, Array.Empty<int>(), item.Width, item.Height), text, item.ShowCaptionAboveMedia, null, item.HasSpoiler),
                TauCopyKind.Video => new InputMessageVideo(new InputVideo(file!, null, null, item.StartTimestamp, Array.Empty<int>(), item.Duration, item.Width, item.Height, item.SupportsStreaming), text, item.ShowCaptionAboveMedia, null, item.HasSpoiler),
                TauCopyKind.Audio => new InputMessageAudio(new InputAudio(file!, null, item.Duration, item.Title, item.Performer), text),
                TauCopyKind.VoiceNote => new InputMessageVoiceNote(new InputVoiceNote(file!, item.Duration, item.Waveform), text, null),
                TauCopyKind.VideoNote => new InputMessageVideoNote(new InputVideoNote(file!, null, item.Duration, item.Width), null),
                TauCopyKind.Animation => new InputMessageAnimation(new InputAnimation(file!, null, Array.Empty<int>(), item.Duration, item.Width, item.Height), text, item.ShowCaptionAboveMedia, item.HasSpoiler),
                TauCopyKind.Document => new InputMessageDocument(new InputDocument(file!, null, true), text),
                _ => throw new NotSupportedException("Unsupported copy kind")
            };
        }
    }
}
