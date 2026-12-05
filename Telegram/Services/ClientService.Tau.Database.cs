// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Telegram.Tau.Core;
using Telegram.Tau.Database;
using Telegram.Td.Api;

#nullable enable

namespace Telegram.Services
{
    public partial class ClientService
    {
        private RegramDatabase? _tauDatabase;
        private string? _tauDatabaseKey;
        private long _tauDatabaseUserId;
        private readonly PendingDeleteTracker _tauDeletes = new();
        private readonly object _tauDatabaseSync = new();
        private readonly RegramDatabaseQueue _tauDatabaseWork = new();
        private readonly Dictionary<(long ChatId, long MessageId), TauMediaMetadata> _tauMessageMedia = new();
        private long _tauCaptureEpoch;
        private long _tauDatabaseGeneration;
        private long _tauDatabaseOpenedGeneration = -1;
        private long _tauDatabaseFaultedGeneration = -1;
        public Exception? LastTauDatabaseError { get; private set; }

        private void InitializeTauDatabase() => Interlocked.Exchange(ref _tauDatabaseUserId, _settings.UserId);

        // Called under the Ghost lock: invalidate immediately, drain independently without I/O on that lock.
        private void StopTauDatabase()
        {
            lock (_tauDatabaseSync)
            {
                Interlocked.Exchange(ref _tauDatabaseUserId, 0);
                var generation = Interlocked.Increment(ref _tauDatabaseGeneration);
                _tauDeletes.Clear();
                _tauMessageMedia.Clear();
                _tauDatabaseWork.Enqueue(() =>
                {
                    if (_tauDatabaseOpenedGeneration < generation) ResetTauDatabase();
                }, RecordTauDatabaseError);
            }
        }

        private void ResetTauDatabase()
        {
            var database = _tauDatabase;
            _tauDatabase = null;
            _tauDatabaseKey = null;
            database?.Dispose();
        }

        private void RecordTauDatabaseError(Exception error)
        {
            LastTauDatabaseError = error;
            // Stop retaining data when own-delete intent could not be tracked. Transport still fails open.
            Interlocked.Exchange(ref _tauDatabaseFaultedGeneration, Interlocked.Read(ref _tauDatabaseGeneration));
            Debug.WriteLine(error);
        }

        // Only the ingress consumer calls this method. No filesystem probe/open under the memory lock.
        private RegramDatabase? GetTauDatabase(bool cleanup = false, long? expectedGeneration = null, long? expectedUserId = null)
        {
            var generation = expectedGeneration ?? Interlocked.Read(ref _tauDatabaseGeneration);
            var userId = expectedUserId ?? Interlocked.Read(ref _tauDatabaseUserId);
            if (generation != Interlocked.Read(ref _tauDatabaseGeneration)) return null;
            if (!_tauGhostRunning || userId <= 0 || (!cleanup && _tauDatabaseFaultedGeneration == generation)) return null;
            var settings = TauSettings.Current;
            var enabled = settings.DangerousFeaturesAllowed && (settings.SaveDeletedMessages || settings.SaveEditHistory);
            if (!cleanup && !enabled) return null;
            var key = RegramDatabase.AccountKey(userId, _settings.UseTestDC);
            if (_tauDatabaseKey != key || _tauDatabaseOpenedGeneration != generation)
            {
                ResetTauDatabase();
            }
            if (_tauDatabase == null)
            {
                if (!enabled && !System.IO.File.Exists(RegramDatabase.GetDatabaseFilePath(TauDatabaseRoot, key))) return null;
                _tauDatabase = new RegramDatabase(TauDatabaseRoot, key, mediaSourceRoot: TauMediaSourceRoot);
                _tauDatabaseKey = key;
                _tauDatabaseOpenedGeneration = generation;
            }
            return generation == Interlocked.Read(ref _tauDatabaseGeneration) ? _tauDatabase : null;
        }

        private void EnqueueTauDatabase(bool cleanup, Action<RegramDatabase> operation)
        {
            var generation = Interlocked.Read(ref _tauDatabaseGeneration);
            var userId = Interlocked.Read(ref _tauDatabaseUserId);
            _tauDatabaseWork.Enqueue(() =>
            {
                if (generation != Interlocked.Read(ref _tauDatabaseGeneration)) return;
                var database = GetTauDatabase(cleanup, generation, userId);
                if (database != null) operation(database);
            }, error =>
            {
                if (generation == Interlocked.Read(ref _tauDatabaseGeneration)) RecordTauDatabaseError(error);
            });
        }

        private string TauDatabaseRoot => Path.Combine(TauLocalPath, "Regram");
        private string TauMediaSourceRoot => Path.Combine(TauLocalPath, _session.Id.ToString(CultureInfo.InvariantCulture));
#if WINDOWS_UWP
        private static string TauLocalPath => Telegram.AppPaths.LocalPath;
#endif

        private bool IsTauDatabaseChat(long chatId) => TryGetChat(chatId, out var chat)
            && !chat.HasProtectedContent && chat.Type is ChatTypePrivate or ChatTypeBasicGroup or ChatTypeSupergroup;

        // Whitelisting ordinary content excludes every service and unsupported future TDLib type.
        private static bool IsTauDatabaseContent(MessageContent content) => content is
            MessageText or MessagePhoto { IsSecret: false } or MessageVideo { IsSecret: false }
            or MessageAnimation { IsSecret: false } or MessageAudio or MessageDocument
            or MessageSticker or MessageVoiceNote or MessageVideoNote { IsSecret: false };

        private static (TauSavedMessage Snapshot, TauMediaMetadata? Media) TauContent(long chatId, long messageId, MessageContent content)
        {
            var text = content switch
            {
                MessageText t => t.Text,
                MessagePhoto p => p.Caption,
                MessageVideo v => v.Caption,
                MessageAnimation a => a.Caption,
                MessageAudio a => a.Caption,
                MessageDocument d => d.Caption,
                MessageVoiceNote v => v.Caption,
                _ => null
            };
            var entities = text?.Entities?.Select(e => new TauTextEntity(e.Offset, e.Length, e.Type.GetType().Name, e.Type switch
            {
                TextEntityTypeTextUrl t => t.Url,
                TextEntityTypePreCode p => p.Language,
                TextEntityTypeMentionName m => m.UserId.ToString(CultureInfo.InvariantCulture),
                TextEntityTypeCustomEmoji c => c.CustomEmojiId.ToString(CultureInfo.InvariantCulture),
                TextEntityTypeMediaTimestamp t => t.MediaTimestamp.ToString(CultureInfo.InvariantCulture),
                TextEntityTypeDateTime d => d.ToUrl(),
                _ => null
            })).ToArray() ?? Array.Empty<TauTextEntity>();
            // Text preview changes are deliberately absent from snapshot identity/media.
            var file = content is MessageText ? null : content.GetFile();
            var path = file?.Local?.IsDownloadingCompleted == true ? file.Local.Path : null;
            var media = file == null ? null : new TauMediaMetadata(content.GetType().Name, file.Remote?.UniqueId,
                content.GetFileAndThumbnailAndName().FileName, file.Size, file.Id, path);
            return (new TauSavedMessage(chatId, messageId, Text: text?.Text,
                EntitiesJson: JsonSerializer.Serialize(entities, RegramDatabaseJsonContext.Default.TauTextEntityArray),
                ContentType: content.GetType().Name, MediaMetadataJson: media == null ? null :
                    JsonSerializer.Serialize(media, RegramDatabaseJsonContext.Default.TauMediaMetadata)), media);
        }

        private readonly record struct TauMessageCapture(TauSavedMessage Snapshot, TauMediaMetadata? Media);

        // DTO construction/serialization owns no client lock and performs no filesystem probes.
        private TauMessageCapture? CaptureTauMessage(Message message)
        {
            if (message.SendingState is MessageSendingStatePending or MessageSendingStateFailed) return null;
            if (!RegramDatabase.CanCapture(IsTauDatabaseChat(message.ChatId), false, IsTauDatabaseContent(message.Content),
                !message.CanBeSaved, message.SelfDestructType != null || message.SelfDestructIn > 0)) return null;
            var settings = TauSettings.Current;
            if (!(settings.DangerousFeaturesAllowed && (settings.SaveDeletedMessages || settings.SaveEditHistory))) return null;
            var (snapshot, media) = TauContent(message.ChatId, message.Id, message.Content);
            var senderId = message.SenderId switch { MessageSenderUser u => u.UserId, MessageSenderChat c => c.ChatId, _ => 0 };
            var senderKind = message.SenderId switch { MessageSenderUser => 1, MessageSenderChat => 2, _ => 0 };
            snapshot = snapshot with { SenderId = senderId, SenderKind = senderKind, Date = message.Date,
                ReplyToMessageId = message.ReplyTo is MessageReplyToMessage reply ? reply.MessageId : 0,
                UpdatedAt = message.EditDate };
            return new(snapshot, media);
        }

        private void EnqueueTauMessage(TauMessageCapture capture)
        {
            var snapshot = capture.Snapshot;
            if (capture.Media == null) _tauMessageMedia.Remove((snapshot.ChatId, snapshot.MessageId));
            else _tauMessageMedia[(snapshot.ChatId, snapshot.MessageId)] = capture.Media;
            EnqueueTauDatabase(false, database => database.UpsertMessageSnapshot(snapshot));
        }

        /// <summary>Arm in memory before transport; callbacks only capture and enqueue sidecar work.</summary>
        private bool TryDispatchTauDatabase(Function function, Action<Telegram.Td.Api.Object>? handler)
        {
            if (function is not (GetChatHistory or DeleteMessages or DeleteChatHistory)) return false;
            var deleteMessages = function is DeleteMessages;
            var deleteHistory = function is DeleteChatHistory;
            long token = 0, epoch, generation, chatId;
            long[] messageIds;
            try
            {
                chatId = function switch { DeleteMessages d => d.ChatId, DeleteChatHistory d => d.ChatId, GetChatHistory h => h.ChatId, _ => 0 };
                messageIds = function is DeleteMessages delete ? delete.MessageIds.ToArray() : Array.Empty<long>();
                lock (_tauDatabaseSync)
                {
                    if (!_tauGhostRunning || _tauDatabaseUserId <= 0) return false;
                    if (!deleteMessages && !deleteHistory && !(TauSettings.Current.DangerousFeaturesAllowed
                        && (TauSettings.Current.SaveDeletedMessages || TauSettings.Current.SaveEditHistory))) return false;
                    if (deleteMessages) token = _tauDeletes.RegisterMessages(chatId, messageIds);
                    else if (deleteHistory) token = _tauDeletes.RegisterChatHistoryInFlight(chatId);
                    if (deleteMessages || deleteHistory) Interlocked.Increment(ref _tauCaptureEpoch);
                    epoch = Interlocked.Read(ref _tauCaptureEpoch);
                    generation = Interlocked.Read(ref _tauDatabaseGeneration);
                }
            }
            catch (Exception error)
            {
                RecordTauDatabaseError(error);
                return false; // The gateway must still send the original request to TDLib.
            }
            var completed = 0;
            void Complete(Telegram.Td.Api.Object result)
            {
                if (Interlocked.Exchange(ref completed, 1) != 0) return;
                try
                {
                    var captures = result is Messages page && !deleteMessages && !deleteHistory
                        ? page.MessagesValue.Where(m => m.ChatId == chatId).Select(CaptureTauMessage)
                            .Where(c => c.HasValue).Select(c => c!.Value).ToArray()
                        : Array.Empty<TauMessageCapture>();
                    lock (_tauDatabaseSync)
                    {
                        if (generation == Interlocked.Read(ref _tauDatabaseGeneration) && _tauGhostRunning)
                        {
                            if (result is Error) _tauDeletes.Cancel(token);
                            else if (result is Ok && deleteMessages)
                                EnqueueTauDatabase(true, database => database.HardDeleteMessages(chatId, messageIds));
                            else if (result is Ok && deleteHistory)
                            {
                                var cutoff = _tauDeletes.CompleteChatHistory(token,
                                    TryGetChat(chatId, out var chat) ? chat.LastMessage?.Id ?? 0 : 0);
                                // The FIFO query observes precisely the DB work captured before Ok. Later updates
                                // carry this cutoff reference, so they see the resolved bound without waiting here.
                                if (cutoff != null) EnqueueTauDatabase(true, database =>
                                    database.HardDeleteChatHistory(chatId,
                                        cutoff.ResolveDatabaseMaximum(database.GetLastMessageId(chatId))));
                            }
                            else if (epoch == _tauCaptureEpoch)
                                foreach (var capture in captures) EnqueueTauMessage(capture);
                        }
                    }
                }
                catch (Exception error) { RecordTauDatabaseError(error); }
                finally { CompleteTau(handler!, result); }
            }
            try { _client.Send(function, Complete); }
            catch (Exception error)
            {
                Debug.WriteLine(error);
                lock (_tauDatabaseSync) _tauDeletes.Cancel(token);
                Complete(new Error(500, "Regram request dispatch failed"));
            }
            return true;
        }

        private void OnTauDatabaseUpdate(Telegram.Td.Api.Object update)
        {
            if (update is not (UpdateOption { Name: "my_id" } or UpdateNewMessage or UpdateMessageSendSucceeded
                or UpdateMessageContent or UpdateDeleteMessages)) return;
            try
            {
                var capture = update switch
                {
                    UpdateNewMessage received => CaptureTauMessage(received.Message),
                    UpdateMessageSendSucceeded sent => CaptureTauMessage(sent.Message),
                    _ => null
                };
                var settings = TauSettings.Current;
                TauMessageCapture? edit = update is UpdateMessageContent editedContent && IsTauDatabaseChat(editedContent.ChatId)
                    && IsTauDatabaseContent(editedContent.NewContent) && settings.DangerousFeaturesAllowed
                    && (settings.SaveDeletedMessages || settings.SaveEditHistory)
                    ? CreateEditCapture(editedContent) : null;
                lock (_tauDatabaseSync)
                {
                    if (update is UpdateOption { Name: "my_id", Value: OptionValueInteger user })
                    {
                        if (_tauDatabaseUserId != user.Value)
                        {
                            Interlocked.Increment(ref _tauDatabaseGeneration);
                            _tauDeletes.Clear();
                            _tauMessageMedia.Clear();
                            Interlocked.Exchange(ref _tauDatabaseUserId, user.Value);
                            _tauDatabaseWork.Enqueue(ResetTauDatabase, RecordTauDatabaseError);
                        }
                        return;
                    }
                    if (!_tauGhostRunning || _tauDatabaseUserId <= 0) return;
                    if (update is UpdateDeleteMessages { FromCache: true } or UpdateDeleteMessages { IsPermanent: false })
                    {
                        var ignored = (UpdateDeleteMessages)update;
                        foreach (var id in ignored.MessageIds) _tauDeletes.ObserveMessage(ignored.ChatId, id);
                        return; // Observe a flight's high-water mark, but never consume intent on cache eviction.
                    }
                    switch (update)
                    {
                        case UpdateNewMessage received:
                            _tauDeletes.ObserveMessage(received.Message.ChatId, received.Message.Id);
                            if (capture.HasValue) EnqueueTauMessage(capture.Value);
                            break;
                        case UpdateMessageSendSucceeded sent:
                            _tauDeletes.ObserveMessage(sent.Message.ChatId, sent.Message.Id);
                            var sentChat = sent.Message.ChatId;
                            var oldId = sent.OldMessageId;
                            EnqueueTauDatabase(true, database => database.HardDeleteMessages(sentChat, new[] { oldId }));
                            _tauMessageMedia.Remove((sentChat, oldId));
                            if (capture.HasValue) EnqueueTauMessage(capture.Value);
                            break;
                        case UpdateMessageContent edited when IsTauDatabaseChat(edited.ChatId):
                            var editChat = edited.ChatId;
                            var editId = edited.MessageId;
                            if (!IsTauDatabaseContent(edited.NewContent))
                            {
                                _tauMessageMedia.Remove((editChat, editId));
                                EnqueueTauDatabase(true, database => database.HardDeleteMessages(editChat, new[] { editId }));
                                break;
                            }
                            if (!edit.HasValue) break;
                            var (content, media) = edit.Value;
                            if (media == null) _tauMessageMedia.Remove((editChat, editId));
                            else _tauMessageMedia[(editChat, editId)] = media;
                            var editedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                            EnqueueTauDatabase(false, database => database.RecordEditAndReplace(content, editedAt));
                            break;
                        case UpdateDeleteMessages deleted:
                            var chatId = deleted.ChatId;
                            var ids = deleted.MessageIds.ToArray();
                            var decisions = ids.Select(id => _tauDeletes.CaptureDecision(chatId, id)).ToArray();
                            // Also invalidate old history while a grace cutoff is awaiting its queued DB maximum.
                            Interlocked.Increment(ref _tauCaptureEpoch);
                            var completed = new Dictionary<int, (string RemoteId, string Path)>();
                            foreach (var id in ids)
                            {
                                if (_tauMessageMedia.TryGetValue((chatId, id), out var metadata)
                                    && _files.TryGetValue(metadata.FileId, out var file) && file.Local.IsDownloadingCompleted
                                    && !string.IsNullOrEmpty(file.Remote.UniqueId))
                                    completed[metadata.FileId] = (file.Remote.UniqueId, file.Local.Path);
                                _tauMessageMedia.Remove((chatId, id));
                            }
                            var eligiblePeer = IsTauDatabaseChat(chatId);
                            var deletedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                            EnqueueTauDatabase(true, database =>
                            {
                                if (_tauDatabaseFaultedGeneration == Interlocked.Read(ref _tauDatabaseGeneration))
                                {
                                    database.HardDeleteMessages(chatId, ids);
                                    return;
                                }
                                database.ApplyDeleteDecisions(chatId, decisions, deletedAt, json =>
                                {
                                    var metadata = JsonSerializer.Deserialize(json, RegramDatabaseJsonContext.Default.TauMediaMetadata);
                                    return metadata != null && !string.IsNullOrEmpty(metadata.RemoteId)
                                        && completed.TryGetValue(metadata.FileId, out var file) && file.RemoteId == metadata.RemoteId
                                        ? database.CopyCompletedMedia(file.Path) : null;
                                }, eligiblePeer);
                            });
                            break;
                    }
                }
            }
            catch (Exception error) { RecordTauDatabaseError(error); }
        }

        private static TauMessageCapture CreateEditCapture(UpdateMessageContent update)
        {
            var (snapshot, media) = TauContent(update.ChatId, update.MessageId, update.NewContent);
            return new(snapshot, media);
        }

        // P4.2 reads through these gated facades; waits never own the client's memory lock.
        public IReadOnlyList<TauSavedMessage> GetTauDeletedMessages(long chatId, int limit = 200, long? beforeMessageId = null)
        {
            try
            {
                long generation, userId;
                lock (_tauDatabaseSync) { generation = _tauDatabaseGeneration; userId = _tauDatabaseUserId; }
                return IsTauDatabaseChat(chatId) ? _tauDatabaseWork.Read(() =>
                    GetTauDatabase(expectedGeneration: generation, expectedUserId: userId)?.GetDeletedMessages(chatId, limit, beforeMessageId) ?? Array.Empty<TauSavedMessage>())
                    : Array.Empty<TauSavedMessage>();
            }
            catch (Exception error) { RecordTauDatabaseError(error); return Array.Empty<TauSavedMessage>(); }
        }
        public IReadOnlyList<TauEditVersion> GetTauEditHistory(long chatId, long messageId)
        {
            try
            {
                long generation, userId;
                lock (_tauDatabaseSync) { generation = _tauDatabaseGeneration; userId = _tauDatabaseUserId; }
                return IsTauDatabaseChat(chatId) ? _tauDatabaseWork.Read(() =>
                    GetTauDatabase(expectedGeneration: generation, expectedUserId: userId)?.GetEditHistory(chatId, messageId) ?? Array.Empty<TauEditVersion>())
                    : Array.Empty<TauEditVersion>();
            }
            catch (Exception error) { RecordTauDatabaseError(error); return Array.Empty<TauEditVersion>(); }
        }
        public void ClearTauDeletedMessages(long chatId)
        {
            lock (_tauDatabaseSync)
            {
                Interlocked.Increment(ref _tauCaptureEpoch);
                EnqueueTauDatabase(true, database => database.ClearDeletedMessages(chatId));
            }
        }
        public void ClearAllTauDeletedMessages()
        {
            lock (_tauDatabaseSync)
            {
                Interlocked.Increment(ref _tauCaptureEpoch);
                EnqueueTauDatabase(true, database => database.ClearAllDeletedMessages());
            }
        }
    }
}
