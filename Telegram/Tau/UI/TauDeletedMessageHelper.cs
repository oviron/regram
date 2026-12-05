//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls.Media;
using Telegram.Converters;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Tau.Database;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;

namespace Telegram.Tau.UI
{
    /// <summary>
    /// Shows peer-deleted messages kept by <see cref="RegramDatabase"/> in the chat history, so
    /// the upstream view models only need one-line calls. Self-deleted messages never reach the
    /// database, so everything it returns as deleted was removed by someone else.
    /// </summary>
    public static class TauDeletedMessageHelper
    {
        public const double DeletedOpacity = 0.72;

        // The view model copies the message it is built from, so reconstructions are recognized
        // by the message instance before that copy is made.
        private static readonly ConditionalWeakTable<Message, StrongBox<long>> _reconstructed = new();

        public static long GetDeletedAt(Message message)
        {
            return message != null && _reconstructed.TryGetValue(message, out var deletedAt) ? deletedAt.Value : 0;
        }

        /// <summary>Strictly gated: the dangerous-features consent and the setting, never secret chats.</summary>
        public static bool IsEnabled(Chat chat)
        {
            return chat != null
                && chat.Type is not ChatTypeSecret
                && TauSettings.Current.SaveDeletedMessages;
        }

        /// <summary>Only the plain history of a chat, where ids are the order of the list.</summary>
        public static bool IsEnabled(DialogViewModel viewModel)
        {
            return viewModel != null
                && viewModel.Type == DialogType.History
                && viewModel.TopicId == null
                && viewModel.Thread == null
                && viewModel.ForumTopic == null
                && viewModel.SavedMessagesTopic == null
                && viewModel.DirectMessagesChatTopic == null
                && !viewModel.IsSavedMessagesTab
                && !viewModel.IsSavedPollsTab
                && viewModel.ClientService is ClientService
                && IsEnabled(viewModel.Chat);
        }

        #region Feed

        /// <summary>
        /// Merges the saved deleted messages that fall within a history page, newest first like the page.
        /// <paramref name="after"/> and <paramref name="before"/> are exclusive anchors of an adjacent
        /// slice already in the list; without them the page's own range is used. <paramref name="atStart"/>
        /// marks the page as the start of the history, which also owns everything saved below it.
        /// Returns the page unchanged when nothing is to be merged. Reads the database, so never call
        /// on the UI thread.
        /// </summary>
        public static Vector<Message> Merge(DialogViewModel viewModel, Chat chat, Vector<Message> page, long? after = null, long? before = null, bool atStart = false)
        {
            try
            {
                if (page == null || chat == null || !IsEnabled(viewModel) || viewModel.ClientService is not ClientService clientService)
                {
                    return page;
                }

                long min = long.MaxValue, max = long.MinValue;
                var ids = new HashSet<long>();

                foreach (var message in page)
                {
                    // Migrated history has ids of another chat, which would not interleave.
                    if (message.Id != 0 && message.ChatId != chat.Id)
                    {
                        return page;
                    }
                    else if (message.Id != 0)
                    {
                        ids.Add(message.Id);
                        min = Math.Min(min, message.Id);
                        max = Math.Max(max, message.Id);
                    }
                }

                long? upperExclusive;
                long lowerExclusive;
                var limit = 2000;

                if (ids.Count == 0)
                {
                    if (atStart && before != null)
                    {
                        // Nothing older is left in TDLib, so the saved ones below the oldest loaded go here.
                        upperExclusive = before;
                    }
                    else if (after == null && before == null)
                    {
                        // A first load with nothing left in TDLib: the chat's newest saved ones, the
                        // rest arrive with the empty page that paging back past them gets.
                        upperExclusive = null;
                        limit = Constants.HistoryLimit;
                    }
                    else
                    {
                        return page;
                    }

                    lowerExclusive = long.MinValue;
                }
                else
                {
                    // The newest page also owns whatever was deleted after the last message left.
                    var newest = chat.LastMessage == null || max >= chat.LastMessage.Id;
                    upperExclusive = before ?? (newest ? (long?)null : max + 1);
                    lowerExclusive = atStart ? long.MinValue : after ?? min - 1;
                }

                var injected = new List<Message>();
                var cursor = upperExclusive;

                while (true)
                {
                    var saved = clientService.GetTauDeletedMessages(chat.Id, limit, cursor);

                    foreach (var item in saved)
                    {
                        if (item.MessageId > lowerExclusive && !ids.Contains(item.MessageId))
                        {
                            injected.Add(Reconstruct(clientService, chat, item));
                        }
                    }

                    // The start of the history owns everything below it, so a full read goes on
                    // past the limit. A first load stops at its one page, the rest come with paging.
                    if (limit != 2000 || saved.Count < limit || saved[^1].MessageId <= lowerExclusive)
                    {
                        break;
                    }

                    cursor = saved[^1].MessageId;
                }

                if (injected.Count == 0)
                {
                    return page;
                }

                // Ids are a chat's chronology, and the key the history list is ordered by.
                return page.Concat(injected)
                    .OrderByDescending(x => x.Id == 0 ? long.MinValue : x.Id)
                    .ToArray();
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
                return page;
            }
        }

        public static Task<Vector<Message>> MergeAsync(DialogViewModel viewModel, Chat chat, Vector<Message> page, long? after = null, long? before = null, bool atStart = false)
        {
            return IsEnabled(viewModel)
                ? Task.Run(() => Merge(viewModel, chat, page, after, before, atStart))
                : Task.FromResult(page);
        }

        /// <summary>
        /// The ids of an <see cref="UpdateDeleteMessages"/> that the database kept as peer-deleted,
        /// with their deletion time. The database applies the update before it is published, and
        /// its queue is FIFO. Reads the database, so never call on the UI thread.
        /// </summary>
        public static IReadOnlyDictionary<long, long> GetKept(DialogViewModel viewModel, UpdateDeleteMessages update)
        {
            try
            {
                if (update.FromCache || !update.IsPermanent || update.ChatId != viewModel?.Chat?.Id || !IsEnabled(viewModel)
                    || viewModel.ClientService is not ClientService clientService || update.MessageIds.Count == 0)
                {
                    return null;
                }

                var ids = update.MessageIds.ToHashSet();
                var min = ids.Min();
                var kept = new Dictionary<long, long>();

                foreach (var item in clientService.GetTauDeletedMessages(update.ChatId, 2000, ids.Max() + 1))
                {
                    if (item.MessageId < min)
                    {
                        break;
                    }
                    else if (ids.Contains(item.MessageId))
                    {
                        kept[item.MessageId] = item.DeletedAt ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    }
                }

                return kept.Count > 0 ? kept : null;
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
                return null;
            }
        }

        /// <summary>Keeps a live message in the list as deleted instead of removing it.</summary>
        public static bool TryKeep(MessageViewModel message, IReadOnlyDictionary<long, long> kept)
        {
            if (kept == null || message.Content is MessageAlbum || !kept.TryGetValue(message.Id, out var deletedAt))
            {
                return false;
            }

            message.TauDeletedAt = Math.Max(deletedAt, 1);
            return true;
        }

        /// <summary>
        /// Keeps the deleted items of an album that the database kept as deleted and takes the others
        /// out of it, so the album stays in the list. The album is deleted itself once all its items
        /// are. False when no item is kept, to leave the album to the upstream handling.
        /// </summary>
        public static bool TryKeepAlbum(MessageViewModel message, ISet<long> table, IReadOnlyDictionary<long, long> kept)
        {
            if (kept == null || message.Content is not MessageAlbum album || !album.Messages.Any(x => kept.ContainsKey(x.Id)))
            {
                return false;
            }

            for (int k = album.Messages.Count - 1; k >= 0; k--)
            {
                var child = album.Messages[k];
                if (kept.TryGetValue(child.Id, out var deletedAt))
                {
                    child.TauDeletedAt = Math.Max(deletedAt, 1);
                }
                else if (table.Contains(child.Id))
                {
                    album.Messages.RemoveAt(k);
                }
            }

            if (album.Messages.All(x => x.IsTauDeleted))
            {
                message.TauDeletedAt = album.Messages.Max(x => x.TauDeletedAt);
            }

            return true;
        }

        /// <summary>Takes the deleted messages out of an open history after a clear.</summary>
        public static void RemoveFromFeed(DialogViewModel viewModel)
        {
            if (viewModel?.Items == null)
            {
                return;
            }

            // An album keeps its live items: only the deleted ones are taken out of it.
            foreach (var item in viewModel.Items.Where(x => !x.IsTauDeleted && x.Content is MessageAlbum).ToList())
            {
                var album = item.Content as MessageAlbum;
                var removed = false;

                for (int k = album.Messages.Count - 1; k >= 0; k--)
                {
                    if (album.Messages[k].IsTauDeleted)
                    {
                        album.Messages.RemoveAt(k);
                        removed = true;
                    }
                }

                if (!removed)
                {
                    continue;
                }
                else if (album.Messages.Count == 0)
                {
                    item.TauDeletedAt = 1;
                }
                else
                {
                    // As the upstream handling of an album that lost some of its items.
                    album.Invalidate();
                    item.UpdateAlbum(album.Messages[0]);
                    viewModel.Handle(new UpdateMessageContent(item.ChatId, item.Id, album));
                }
            }

            // Removing an item can take a separator next to it along, so no index is reused.
            var deleted = viewModel.Items.Where(x => x.IsTauDeleted).ToList();

            foreach (var item in deleted)
            {
                var index = viewModel.Items.IndexOf(item);
                if (index >= 0)
                {
                    viewModel.Items.RemoveAt(index);
                }
            }
        }

        public static Message Reconstruct(IClientService clientService, Chat chat, TauSavedMessage saved)
        {
            MessageSender sender = saved.SenderKind switch
            {
                1 => new MessageSenderUser(saved.SenderId),
                2 => new MessageSenderChat(saved.SenderId),
                _ => new MessageSenderChat(chat.Id)
            };

            var message = new Message
            {
                Id = saved.MessageId,
                SenderId = sender,
                ChatId = chat.Id,
                IsOutgoing = saved.SenderKind == 1 && saved.SenderId == clientService.Options.MyId,
                CanBeSaved = true,
                IsChannelPost = chat.Type is ChatTypeSupergroup { IsChannel: true },
                Date = (int)saved.Date,
                EditDate = saved.UpdatedAt > saved.Date ? (int)saved.UpdatedAt : 0,
                UnreadReactions = Array.Empty<UnreadReaction>(),
                ReplyTo = saved.ReplyToMessageId != 0
                    ? new MessageReplyToMessage { ChatId = chat.Id, MessageId = saved.ReplyToMessageId }
                    : null,
                Content = new MessageText { Text = BuildText(saved.Text, saved.EntitiesJson, saved.ContentType, saved.MediaMetadataJson, saved.SavedMediaPath) }
            };

            _reconstructed.AddOrUpdate(message, new StrongBox<long>(Math.Max(saved.DeletedAt ?? 0, 1)));
            return message;
        }

        /// <summary>Text with its entities when they parse, after a media summary line when there was media.</summary>
        public static FormattedText BuildText(string text, string entitiesJson, string contentType, string mediaJson, string savedMediaPath)
        {
            text ??= string.Empty;

            var prefix = string.Empty;
            if (contentType != null && contentType != nameof(MessageText))
            {
                prefix = GetMediaSummary(contentType, mediaJson, savedMediaPath);
                prefix = text.Length > 0 ? prefix + "\n" : prefix;
            }

            var entities = new List<TextEntity>();
            if (!string.IsNullOrEmpty(entitiesJson))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize(entitiesJson, RegramDatabaseJsonContext.Default.TauTextEntityArray);
                    foreach (var entity in parsed ?? Array.Empty<TauTextEntity>())
                    {
                        var type = ParseEntityType(entity);
                        if (type != null && entity.Offset >= 0 && entity.Length > 0 && entity.Offset + entity.Length <= text.Length)
                        {
                            entities.Add(new TextEntity { Offset = entity.Offset + prefix.Length, Length = entity.Length, Type = type });
                        }
                    }
                }
                catch (JsonException)
                {
                    // Plain text is still worth showing.
                }
            }

            return new FormattedText { Text = prefix + text, Entities = entities.ToArray() };
        }

        public static string GetMediaSummary(string contentType, string mediaJson, string savedMediaPath)
        {
            var kind = contentType switch
            {
                nameof(MessagePhoto) => Strings.AttachPhoto,
                nameof(MessageVideo) => Strings.AttachVideo,
                nameof(MessageAnimation) => Strings.AttachGif,
                nameof(MessageAudio) => Strings.AttachMusic,
                nameof(MessageDocument) => Strings.AttachDocument,
                nameof(MessageSticker) => Strings.AttachSticker,
                nameof(MessageVoiceNote) => Strings.AttachAudio,
                nameof(MessageVideoNote) => Strings.AttachRound,
                _ => contentType
            };

            string fileName = null;
            if (!string.IsNullOrEmpty(mediaJson))
            {
                try
                {
                    fileName = JsonSerializer.Deserialize(mediaJson, RegramDatabaseJsonContext.Default.TauMediaMetadata)?.FileName;
                }
                catch (JsonException)
                {
                }
            }

            var summary = "\U0001F4CE " + (string.IsNullOrEmpty(fileName) ? kind : kind + ": " + fileName);

            try
            {
                if (!string.IsNullOrEmpty(savedMediaPath) && System.IO.File.Exists(savedMediaPath))
                {
                    summary += " " + TauStrings.Get("DeletedMediaSaved");
                }
            }
            catch (Exception)
            {
            }

            return summary;
        }

        private static TextEntityType ParseEntityType(TauTextEntity entity)
        {
            var value = entity.Value;
            return entity.Kind switch
            {
                nameof(TextEntityTypeMention) => new TextEntityTypeMention(),
                nameof(TextEntityTypeHashtag) => new TextEntityTypeHashtag(),
                nameof(TextEntityTypeCashtag) => new TextEntityTypeCashtag(),
                nameof(TextEntityTypeBotCommand) => new TextEntityTypeBotCommand(),
                nameof(TextEntityTypeUrl) => new TextEntityTypeUrl(),
                nameof(TextEntityTypeEmailAddress) => new TextEntityTypeEmailAddress(),
                nameof(TextEntityTypePhoneNumber) => new TextEntityTypePhoneNumber(),
                nameof(TextEntityTypeBankCardNumber) => new TextEntityTypeBankCardNumber(),
                nameof(TextEntityTypeBold) => new TextEntityTypeBold(),
                nameof(TextEntityTypeItalic) => new TextEntityTypeItalic(),
                nameof(TextEntityTypeUnderline) => new TextEntityTypeUnderline(),
                nameof(TextEntityTypeStrikethrough) => new TextEntityTypeStrikethrough(),
                nameof(TextEntityTypeSpoiler) => new TextEntityTypeSpoiler(),
                nameof(TextEntityTypeCode) => new TextEntityTypeCode(),
                nameof(TextEntityTypePre) => new TextEntityTypePre(),
                nameof(TextEntityTypeBlockQuote) => new TextEntityTypeBlockQuote(),
                nameof(TextEntityTypeExpandableBlockQuote) => new TextEntityTypeExpandableBlockQuote(),
                nameof(TextEntityTypePreCode) => new TextEntityTypePreCode { Language = value ?? string.Empty },
                nameof(TextEntityTypeTextUrl) when !string.IsNullOrEmpty(value) => new TextEntityTypeTextUrl { Url = value },
                nameof(TextEntityTypeMentionName) when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId) => new TextEntityTypeMentionName { UserId = userId },
                nameof(TextEntityTypeCustomEmoji) when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var emojiId) => new TextEntityTypeCustomEmoji { CustomEmojiId = emojiId },
                nameof(TextEntityTypeMediaTimestamp) when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp) => new TextEntityTypeMediaTimestamp { MediaTimestamp = timestamp },
                _ => null
            };
        }

        #endregion

        #region Footer

        /// <summary>The edited label of the footer, with the deleted badge in front.</summary>
        public static string DecorateEditedLabel(MessageViewModel message, string edited)
        {
            if (message?.IsTauDeleted != true)
            {
                return edited;
            }

            var deleted = TauStrings.Get("DeletedBadge");
            return string.IsNullOrEmpty(edited)
                ? deleted + "  "
                : deleted + " · " + edited;
        }

        public static string DecorateTooltip(MessageViewModel message, string text)
        {
            return message?.IsTauDeleted == true
                ? text + Environment.NewLine + TauStrings.Format("DeletedAtFormat", FormatDateTime(message.TauDeletedAt))
                : text;
        }

        public static string FormatDateTime(long unixTime)
        {
            if (unixTime <= 1)
            {
                return string.Empty;
            }

            var value = (int)Math.Min(unixTime, int.MaxValue);
            return string.Format(Strings.formatDateAtTime, Formatter.Date(value, "DATE_LONGDATE"), Formatter.Time(value));
        }

        #endregion

        #region Menus

        /// <summary>A reconstructed or kept message no longer exists for TDLib: copy and history only.</summary>
        public static async Task ShowDeletedMenuAsync(MenuFlyout flyout, DialogViewModel viewModel, MessageViewModel message, UIElement sender, ContextRequestedEventArgs args)
        {
            if (!string.IsNullOrEmpty(message.GetCaption()?.Text))
            {
                flyout.CreateFlyoutItem(() => viewModel.CopyMessage(message), Strings.Copy, Icons.Copy);
            }

            await AddEditHistoryItemAsync(flyout, viewModel, message);

            if (flyout.Items.Count > 0)
            {
                flyout.ShowAt(sender, args, FlyoutShowMode.Auto);
            }
        }

        public static async Task AddEditHistoryItemAsync(MenuFlyout flyout, DialogViewModel viewModel, MessageViewModel message)
        {
            if (!TauSettings.Current.SaveEditHistory || viewModel?.ClientService is not ClientService clientService
                || message == null || message.Id == 0 || message.Chat?.Type is ChatTypeSecret)
            {
                return;
            }

            var chatId = message.ChatId;
            var messageId = message.Id;
            var history = await Task.Run(() => clientService.GetTauEditHistory(chatId, messageId));

            if (history.Count > 0)
            {
                flyout.CreateFlyoutSeparator();
                flyout.CreateFlyoutItem(() => viewModel.ShowPopup(new TauEditHistoryPopup(message, history)), TauStrings.Get("EditHistoryTitle"), Icons.Edit);
            }
        }

        public static void AddDeletedMessagesItem(MenuFlyout flyout, DialogViewModel viewModel)
        {
            if (IsEnabled(viewModel?.Chat) && viewModel.ClientService is ClientService)
            {
                flyout.CreateFlyoutItem(() => viewModel.ShowPopup(new TauDeletedMessagesPopup(viewModel)), TauStrings.Get("DeletedMessagesTitle"), Icons.Delete);
            }
        }

        #endregion
    }
}
