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
        private long _tauDatabaseGeneration;
        private long _tauDatabaseOpenedGeneration = -1;
        private long _tauDatabaseFaultedGeneration = -1;
        public Exception? LastTauDatabaseError { get; private set; }

        private void InitializeTauDatabase() => Interlocked.Exchange(ref _tauDatabaseUserId, _settings.UserId);

        // Called under the Ghost lock: invalidate immediately, drain independently without I/O on that lock.
        private void StopTauDatabase()
        {
            Interlocked.Exchange(ref _tauDatabaseUserId, 0);
            var generation = Interlocked.Increment(ref _tauDatabaseGeneration);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    lock (_tauDatabaseSync)
                        if (_tauDatabaseOpenedGeneration < generation) ResetTauDatabase();
                }
                catch (Exception error) { RecordTauDatabaseError(error); }
            });
        }

        private void ResetTauDatabase()
        {
            var database = _tauDatabase;
            _tauDatabase = null;
            _tauDatabaseKey = null;
            _tauDeletes.Clear();
            database?.Dispose();
        }

        private void RecordTauDatabaseError(Exception error)
        {
            LastTauDatabaseError = error;
            // Stop retaining data when own-delete intent could not be tracked. Transport still fails open.
            Interlocked.Exchange(ref _tauDatabaseFaultedGeneration, Interlocked.Read(ref _tauDatabaseGeneration));
            Debug.WriteLine(error);
        }

        private RegramDatabase? GetTauDatabase(bool cleanup = false)
        {
            var generation = Interlocked.Read(ref _tauDatabaseGeneration);
            var userId = Interlocked.Read(ref _tauDatabaseUserId);
            if (!_tauGhostRunning || userId <= 0 || (!cleanup && _tauDatabaseFaultedGeneration == generation)) return null;
            var settings = TauSettings.Current;
            if (!cleanup && !(settings.DangerousFeaturesAllowed && (settings.SaveDeletedMessages || settings.SaveEditHistory))) return null;
            var key = RegramDatabase.AccountKey(userId, _settings.UseTestDC);
            if (_tauDatabaseKey != key || _tauDatabaseOpenedGeneration != generation)
            {
                ResetTauDatabase();
            }
            if (_tauDatabase == null)
            {
                _tauDatabase = new RegramDatabase(TauDatabaseRoot, key, mediaSourceRoot: TauMediaSourceRoot);
                _tauDatabaseKey = key;
                _tauDatabaseOpenedGeneration = generation;
            }
            return _tauDatabase;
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

        private static (TauSavedMessage Snapshot, string? CompletedPath) TauContent(long chatId, long messageId, MessageContent content)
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
            var path = file?.Local?.IsDownloadingCompleted == true && System.IO.File.Exists(file.Local.Path) ? file.Local.Path : null;
            var media = file == null ? null : new TauMediaMetadata(content.GetType().Name, file.Remote?.UniqueId,
                content.GetFileAndThumbnailAndName().FileName, file.Size, file.Id, path);
            return (new TauSavedMessage(chatId, messageId, Text: text?.Text,
                EntitiesJson: JsonSerializer.Serialize(entities, RegramDatabaseJsonContext.Default.TauTextEntityArray),
                ContentType: content.GetType().Name, MediaMetadataJson: media == null ? null :
                    JsonSerializer.Serialize(media, RegramDatabaseJsonContext.Default.TauMediaMetadata)), path);
        }

        private void CaptureTauMessage(RegramDatabase database, Message message, long? epoch = null)
        {
            if (message.SendingState is MessageSendingStatePending or MessageSendingStateFailed) return;
            if (!RegramDatabase.CanCapture(IsTauDatabaseChat(message.ChatId), false, IsTauDatabaseContent(message.Content),
                !message.CanBeSaved, message.SelfDestructType != null || message.SelfDestructIn > 0)) return;
            var (snapshot, _) = TauContent(message.ChatId, message.Id, message.Content);
            var senderId = message.SenderId switch { MessageSenderUser u => u.UserId, MessageSenderChat c => c.ChatId, _ => 0 };
            var senderKind = message.SenderId switch { MessageSenderUser => 1, MessageSenderChat => 2, _ => 0 };
            database.UpsertMessageSnapshot(snapshot with { SenderId = senderId, SenderKind = senderKind, Date = message.Date,
                ReplyToMessageId = message.ReplyTo is MessageReplyToMessage reply ? reply.MessageId : 0,
                UpdatedAt = message.EditDate }, captureEpoch: epoch);
        }

        /// <summary>Own dispatch for history and deletion requests preserves both Send callback and SendAsync completion.</summary>
        private bool TryDispatchTauDatabase(Function function, Action<Telegram.Td.Api.Object>? handler)
        {
            if (function is not (GetChatHistory or DeleteMessages or DeleteChatHistory)) return false;
            RegramDatabase? database;
            long token = 0, historyCutoff = 0, epoch, generation, chatId;
            long[] messageIds;
            try
            {
                lock (_tauDatabaseSync)
                {
                    var deletion = function is DeleteMessages or DeleteChatHistory;
                    database = GetTauDatabase(cleanup: deletion);
                    if (database == null || _tauDatabaseFaultedGeneration == _tauDatabaseGeneration) return false;
                    // Freeze caller-owned request fields and the TDLib cache high-water mark before transport.
                    chatId = function switch { DeleteMessages d => d.ChatId, DeleteChatHistory d => d.ChatId, GetChatHistory h => h.ChatId, _ => 0 };
                    messageIds = function is DeleteMessages delete ? delete.MessageIds.ToArray() : Array.Empty<long>();
                    if (function is DeleteMessages) token = _tauDeletes.RegisterMessages(chatId, messageIds);
                    else if (function is DeleteChatHistory)
                    {
                        historyCutoff = Math.Max(database.GetLastMessageId(chatId),
                            TryGetChat(chatId, out var chat) ? chat.LastMessage?.Id ?? 0 : 0);
                        token = _tauDeletes.RegisterChatHistory(chatId, historyCutoff);
                    }
                    epoch = database.CaptureEpoch;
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
                    lock (_tauDatabaseSync)
                    {
                        if (generation == Interlocked.Read(ref _tauDatabaseGeneration)
                            && ReferenceEquals(_tauDatabase, database) && _tauGhostRunning)
                        {
                            if (result is Error) _tauDeletes.Cancel(token);
                            else if (result is Ok && function is DeleteMessages)
                                database.HardDeleteMessages(chatId, messageIds);
                            else if (result is Ok && function is DeleteChatHistory)
                                database.HardDeleteChatHistory(chatId, historyCutoff);
                            else if (result is Messages page && function is GetChatHistory)
                                foreach (var message in page.MessagesValue)
                                    if (message.ChatId == chatId) CaptureTauMessage(database, message, epoch);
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
                try { _tauDeletes.Cancel(token); }
                catch (Exception trackerError) { RecordTauDatabaseError(trackerError); }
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
                lock (_tauDatabaseSync)
                {
                    if (update is UpdateOption { Name: "my_id", Value: OptionValueInteger user })
                    {
                        if (_tauDatabaseUserId != user.Value)
                        {
                            Interlocked.Increment(ref _tauDatabaseGeneration);
                            ResetTauDatabase();
                            Interlocked.Exchange(ref _tauDatabaseUserId, user.Value);
                        }
                        return;
                    }
                    if (update is UpdateDeleteMessages { FromCache: true } or UpdateDeleteMessages { IsPermanent: false }) return;
                    var database = GetTauDatabase(cleanup: update is UpdateDeleteMessages);
                    if (database == null) return;
                    if (_tauDatabaseFaultedGeneration == _tauDatabaseGeneration)
                    {
                        if (update is UpdateDeleteMessages uncertain)
                            database.HardDeleteMessages(uncertain.ChatId, uncertain.MessageIds.ToArray());
                        return;
                    }
                    switch (update)
                    {
                        case UpdateNewMessage received:
                            CaptureTauMessage(database, received.Message);
                            break;
                        case UpdateMessageSendSucceeded sent:
                            database.HardDeleteMessages(sent.Message.ChatId, new[] { sent.OldMessageId });
                            CaptureTauMessage(database, sent.Message);
                            break;
                        case UpdateMessageContent edited when IsTauDatabaseChat(edited.ChatId):
                            if (!IsTauDatabaseContent(edited.NewContent))
                            {
                                database.HardDeleteMessages(edited.ChatId, new[] { edited.MessageId });
                                break;
                            }
                            var (content, _) = TauContent(edited.ChatId, edited.MessageId, edited.NewContent);
                            database.RecordEditAndReplace(content, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                            break;
                        case UpdateDeleteMessages deleted:
                            database.ApplyDeleteUpdate(deleted.ChatId, deleted.MessageIds.ToArray(), deleted.FromCache, deleted.IsPermanent,
                                _tauDeletes, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), json =>
                                {
                                    var media = JsonSerializer.Deserialize(json, RegramDatabaseJsonContext.Default.TauMediaMetadata);
                                    // File IDs can be reused after a restart. Confirm stable remote identity before copying.
                                    // Resolve only the requested message file; never scan all snapshots on UpdateFile.
                                    return media != null && !string.IsNullOrEmpty(media.RemoteId)
                                        && _files.TryGetValue(media.FileId, out var file) && file.Remote.UniqueId == media.RemoteId
                                        && file.Local.IsDownloadingCompleted ? database.CopyCompletedMedia(file.Local.Path) : null;
                                }, IsTauDatabaseChat(deleted.ChatId));
                            break;
                    }
                }
            }
            catch (Exception error) { RecordTauDatabaseError(error); }
        }

        // P4.2 reads through these gated facades; the raw account store is never exposed.
        public IReadOnlyList<TauSavedMessage> GetTauDeletedMessages(long chatId, int limit = 200, long? beforeMessageId = null)
        {
            try
            {
                lock (_tauDatabaseSync) return IsTauDatabaseChat(chatId)
                    ? GetTauDatabase()?.GetDeletedMessages(chatId, limit, beforeMessageId) ?? Array.Empty<TauSavedMessage>()
                    : Array.Empty<TauSavedMessage>();
            }
            catch (Exception error) { RecordTauDatabaseError(error); return Array.Empty<TauSavedMessage>(); }
        }
        public IReadOnlyList<TauEditVersion> GetTauEditHistory(long chatId, long messageId)
        {
            try
            {
                lock (_tauDatabaseSync) return IsTauDatabaseChat(chatId)
                    ? GetTauDatabase()?.GetEditHistory(chatId, messageId) ?? Array.Empty<TauEditVersion>()
                    : Array.Empty<TauEditVersion>();
            }
            catch (Exception error) { RecordTauDatabaseError(error); return Array.Empty<TauEditVersion>(); }
        }
        public void ClearTauDeletedMessages(long chatId)
        {
            try { lock (_tauDatabaseSync) GetTauDatabase(cleanup: true)?.ClearDeletedMessages(chatId); }
            catch (Exception error) { RecordTauDatabaseError(error); }
        }
        public void ClearAllTauDeletedMessages()
        {
            try { lock (_tauDatabaseSync) GetTauDatabase(cleanup: true)?.ClearAllDeletedMessages(); }
            catch (Exception error) { RecordTauDatabaseError(error); }
        }
    }
}
