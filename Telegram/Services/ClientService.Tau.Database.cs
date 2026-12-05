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

        private void InitializeTauDatabase() => _tauDatabaseUserId = _settings.UserId;

        // Called under _tauGhostSync, the account-lifetime lock shared by both gateways and updates.
        private void StopTauDatabase()
        {
            var database = _tauDatabase;
            _tauDatabase = null;
            _tauDatabaseKey = null;
            _tauDatabaseUserId = 0;
            _tauDeletes.Clear();
            try { database?.Dispose(); } // Drain before a new account can start; storage failure cannot block TDLib closing.
            catch (Exception error) { Debug.WriteLine(error); }
        }

        private RegramDatabase? GetTauDatabase(bool cleanup = false)
        {
            if (!_tauGhostRunning || _tauDatabaseUserId <= 0) return null;
            var settings = TauSettings.Current;
            if (!cleanup && !(settings.DangerousFeaturesAllowed && (settings.SaveDeletedMessages || settings.SaveEditHistory))) return null;
            var key = RegramDatabase.AccountKey(_tauDatabaseUserId, _settings.UseTestDC);
            if (_tauDatabaseKey != key)
            {
                _tauDatabase?.Dispose();
                _tauDatabase = null;
                _tauDatabaseKey = null;
                _tauDeletes.Clear();
            }
            if (_tauDatabase == null)
            {
                _tauDatabase = new RegramDatabase(TauDatabaseRoot, key, mediaSourceRoot: TauMediaSourceRoot);
                _tauDatabaseKey = key;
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
            if (!RegramDatabase.CanCapture(IsTauDatabaseChat(message.ChatId), false, IsTauDatabaseContent(message.Content),
                !message.CanBeSaved, message.SelfDestructType != null || message.SelfDestructIn > 0)) return;
            var (snapshot, path) = TauContent(message.ChatId, message.Id, message.Content);
            var senderId = message.SenderId switch { MessageSenderUser u => u.UserId, MessageSenderChat c => c.ChatId, _ => 0 };
            var senderKind = message.SenderId switch { MessageSenderUser => 1, MessageSenderChat => 2, _ => 0 };
            database.UpsertMessageSnapshot(snapshot with { SenderId = senderId, SenderKind = senderKind, Date = message.Date,
                ReplyToMessageId = message.ReplyTo is MessageReplyToMessage reply ? reply.MessageId : 0,
                UpdatedAt = message.EditDate }, path, epoch);
        }

        /// <summary>Own dispatch for history and deletion requests preserves both Send callback and SendAsync completion.</summary>
        private bool TryDispatchTauDatabase(Function function, Action<Telegram.Td.Api.Object>? handler)
        {
            if (function is not (GetChatHistory or DeleteMessages or DeleteChatHistory)) return false;
            lock (_tauGhostSync)
            {
                var deletion = function is DeleteMessages or DeleteChatHistory;
                var database = GetTauDatabase(cleanup: deletion);
                if (database == null) return false;
                // Caller-owned TDLib function objects remain mutable after Send returns.
                var chatId = function switch { DeleteMessages d => d.ChatId, DeleteChatHistory d => d.ChatId, GetChatHistory h => h.ChatId, _ => 0 };
                var messageIds = function is DeleteMessages delete ? delete.MessageIds.ToArray() : Array.Empty<long>();
                long token = 0;
                long historyCutoff = 0;
                if (function is DeleteMessages)
                    token = _tauDeletes.RegisterMessages(chatId, messageIds);
                else if (function is DeleteChatHistory)
                {
                    // This schema has no max_message_id: freeze the persisted high-water mark BEFORE send.
                    historyCutoff = database.GetLastMessageId(chatId);
                    token = _tauDeletes.RegisterChatHistory(chatId, historyCutoff);
                }
                var epoch = database.CaptureEpoch;
                var completed = 0;
                void Complete(Telegram.Td.Api.Object result)
                {
                    if (Interlocked.Exchange(ref completed, 1) != 0) return;
                    try
                    {
                        lock (_tauGhostSync)
                        {
                            // Never replay an old account's response into the replacement account.
                            if (ReferenceEquals(_tauDatabase, database) && _tauGhostRunning)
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
                    catch (Exception error) { Debug.WriteLine(error); }
                    finally { CompleteTau(handler!, result); }
                }
                try { _client.Send(function, Complete); }
                catch (Exception error)
                {
                    Debug.WriteLine(error);
                    _tauDeletes.Cancel(token);
                    Complete(new Error(500, "Regram request dispatch failed"));
                }
                return true;
            }
        }

        private void OnTauDatabaseUpdate(Telegram.Td.Api.Object update)
        {
            if (update is UpdateOption { Name: "my_id", Value: OptionValueInteger user })
            {
                if (_tauDatabaseUserId != user.Value)
                {
                    StopTauDatabase();
                    _tauDatabaseUserId = user.Value;
                }
                return;
            }
            if (update is UpdateDeleteMessages { FromCache: true } or UpdateDeleteMessages { IsPermanent: false }) return;
            var database = GetTauDatabase(cleanup: update is UpdateDeleteMessages);
            if (database == null) return;
            switch (update)
            {
                case UpdateNewMessage received:
                    CaptureTauMessage(database, received.Message);
                    break;
                case UpdateFile downloaded when downloaded.File.Local.IsDownloadingCompleted:
                    database.CaptureCompletedMedia(downloaded.File.Id, downloaded.File.Remote.UniqueId,
                        downloaded.File.Local.Path, IsTauDatabaseChat);
                    break;
                case UpdateMessageContent edited when IsTauDatabaseChat(edited.ChatId):
                    if (!IsTauDatabaseContent(edited.NewContent))
                    {
                        database.HardDeleteMessages(edited.ChatId, new[] { edited.MessageId });
                        break;
                    }
                    var (content, path) = TauContent(edited.ChatId, edited.MessageId, edited.NewContent);
                    database.RecordEditAndReplace(content, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), path);
                    break;
                case UpdateDeleteMessages deleted:
                    database.ApplyDeleteUpdate(deleted.ChatId, deleted.MessageIds.ToArray(), deleted.FromCache, deleted.IsPermanent,
                        _tauDeletes, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), json =>
                        {
                            var media = JsonSerializer.Deserialize(json, RegramDatabaseJsonContext.Default.TauMediaMetadata);
                            // File IDs can be reused after a restart. Confirm stable remote identity before copying.
                            // The receive thread waits for this worker call, so its file cache cannot mutate here.
                            return media != null && !string.IsNullOrEmpty(media.RemoteId)
                                && _files.TryGetValue(media.FileId, out var file) && file.Remote.UniqueId == media.RemoteId
                                && file.Local.IsDownloadingCompleted ? database.CopyCompletedMedia(file.Local.Path) : null;
                        }, IsTauDatabaseChat(deleted.ChatId));
                    break;
            }
        }

        // P4.2 reads through these gated facades; the raw account store is never exposed.
        public IReadOnlyList<TauSavedMessage> GetTauDeletedMessages(long chatId, int limit = 200, long? beforeMessageId = null)
        {
            lock (_tauGhostSync) return IsTauDatabaseChat(chatId)
                ? GetTauDatabase()?.GetDeletedMessages(chatId, limit, beforeMessageId) ?? Array.Empty<TauSavedMessage>()
                : Array.Empty<TauSavedMessage>();
        }
        public IReadOnlyList<TauEditVersion> GetTauEditHistory(long chatId, long messageId)
        {
            lock (_tauGhostSync) return IsTauDatabaseChat(chatId)
                ? GetTauDatabase()?.GetEditHistory(chatId, messageId) ?? Array.Empty<TauEditVersion>()
                : Array.Empty<TauEditVersion>();
        }
        public void ClearTauDeletedMessages(long chatId)
        { lock (_tauGhostSync) GetTauDatabase(cleanup: true)?.ClearDeletedMessages(chatId); }
        public void ClearAllTauDeletedMessages()
        { lock (_tauGhostSync) GetTauDatabase(cleanup: true)?.ClearAllDeletedMessages(); }
    }
}
