//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Gallery;
using Telegram.Views.Popups;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using TdObject = Telegram.Td.Api.Object;

namespace Telegram.Tau.UI
{
    /// <summary>
    /// View helpers for content protection bypass and view-once retention, so upstream views
    /// only need a one-line call. TDLib's Chat, Message and MessageProperties are never changed:
    /// every check computes the effective permission next to TDLib's own answer, and with the
    /// policy off each one returns exactly that answer.
    /// </summary>
    public static class TauProtectionUi
    {
        private static readonly ConditionalWeakTable<GalleryMessage, object> _keptPhotos = new();

        #region Effective permissions

        public static bool CanBeSaved(IClientService clientService, long chatId, bool canBeSaved)
        {
            if (canBeSaved || !clientService.TryGetChat(chatId, out Chat chat))
            {
                return canBeSaved;
            }

            return ContentProtectionGuard.EffectiveCanBeSaved(TauSettings.Current, false, chat.HasProtectedContent, chat.Type is ChatTypeSecret);
        }

        public static bool CanBeForwarded(IClientService clientService, long chatId, bool canBeForwarded)
        {
            if (canBeForwarded || !clientService.TryGetChat(chatId, out Chat chat))
            {
                return canBeForwarded;
            }

            return ContentProtectionGuard.EffectiveCanBeForwarded(TauSettings.Current, false, chat.HasProtectedContent, chat.Type is ChatTypeSecret);
        }

        /// <summary>
        /// TDLib's CanBeForwarded, or the copy path for a protected message that is not
        /// self-destructing, scheduled or expired. ChooseChats then sends it as a copy.
        /// </summary>
        public static bool EffectiveCanBeForwarded(MessageWithOwner message, MessageProperties properties)
        {
            return EffectiveCanBeForwarded(message.ClientService, message.ChatId, message.Content, message.SelfDestructType, message.SchedulingState, properties);
        }

        public static bool EffectiveCanBeForwarded(GalleryMessage message, MessageProperties properties)
        {
            return EffectiveCanBeForwarded(message.ClientService, message.ChatId, message.Content, message.SelfDestructType, message.Message.SchedulingState, properties);
        }

        private static bool EffectiveCanBeForwarded(IClientService clientService, long chatId, MessageContent content, MessageSelfDestructType selfDestructType, MessageSchedulingState schedulingState, MessageProperties properties)
        {
            return properties.CanBeForwarded
                || (selfDestructType == null && schedulingState == null && !IsExpired(content) && CanBeForwarded(clientService, chatId, false));
        }

        /// <summary>Self-destructing content stays with the Keeper policy, never the protection bypass.</summary>
        public static bool CanBeSaved(MessageWithOwner message)
        {
            return message.SelfDestructType == null
                ? CanBeSaved(message.ClientService, message.ChatId, message.CanBeSaved)
                : message.CanBeSaved;
        }

        /// <summary>The upstream "SelfDestructType is null and CanBeSaved" file check, plus media the Keeper retains.</summary>
        public static bool CanSaveFile(MessageWithOwner message)
        {
            return message.SelfDestructType == null
                ? CanBeSaved(message)
                : IsKeptViewOnce(message.ClientService, message.ChatId, message.Content, message.SelfDestructType);
        }

        /// <summary>Screen capture stays blocked in secret chats and wherever the bypass is off.</summary>
        public static bool HasProtectedContent(Chat chat, bool hasProtectedContent)
        {
            return hasProtectedContent
                && !(chat != null && ContentProtectionGuard.EffectiveCanBeSaved(TauSettings.Current, false, chat.HasProtectedContent, chat.Type is ChatTypeSecret));
        }

        /// <summary>Protected, non-secret gallery media is treated as ordinary media while the bypass is on.</summary>
        public static bool CanBypassGallery(Chat chat, bool secretContent)
        {
            return !secretContent
                && chat != null
                && ContentProtectionGuard.EffectiveCanBeSaved(TauSettings.Current, false, chat.HasProtectedContent, chat.Type is ChatTypeSecret);
        }

        /// <summary>
        /// The gallery computes its permissions once on open, so Save, Copy, Open With and Edit
        /// re-check here that a permission the bypass granted still holds under the current settings.
        /// </summary>
        public static bool IsBypassLive(GalleryMedia item)
        {
            if (item is not GalleryMessage message || !message.ClientService.TryGetChat(message.ChatId, out Chat chat))
            {
                return true;
            }

            // Secret chats and secret content are never bypassed: the Keeper policy governs them.
            var secret = message.Content is MessagePhoto { IsSecret: true } or MessageVideo { IsSecret: true }
                or MessageAnimation { IsSecret: true } or MessageVideoNote { IsSecret: true };

            return secret || CanBypassGallery(chat, false)
                || !(chat.HasProtectedContent || chat.Type is ChatTypeSecret);
        }

        #endregion

        #region View-once

        // Mirrors ClientService.IsTauViewOnce, so the UI and the gateway agree on what is retained.
        public static bool IsViewOnce(MessageContent content, MessageSelfDestructType selfDestructType)
        {
            return ViewOnceKeeper.IsViewOnce(content switch
            {
                MessagePhoto photo => photo.IsSecret,
                MessageVideo video => video.IsSecret,
                MessageVideoNote videoNote => videoNote.IsSecret,
                _ => false
            }, selfDestructType is MessageSelfDestructTypeImmediately, selfDestructType is MessageSelfDestructTypeTimer);
        }

        private static bool CanRetain(IClientService clientService, long chatId)
        {
            // Unknown chat type never authorizes retention.
            bool? secret = clientService.TryGetChat(chatId, out Chat chat) ? chat.Type switch
            {
                ChatTypeSecret => true,
                ChatTypePrivate or ChatTypeBasicGroup or ChatTypeSupergroup => false,
                _ => null
            } : null;

            return ViewOnceKeeper.CanRetain(TauSettings.Current, secret);
        }

        public static bool IsKeptViewOnce(IClientService clientService, long chatId, MessageContent content, MessageSelfDestructType selfDestructType)
        {
            return IsViewOnce(content, selfDestructType) && CanRetain(clientService, chatId);
        }

        public static bool IsKeptViewOnce(GalleryMedia item)
        {
            return item is GalleryKeptMessage
                || (item is GalleryMessage message && IsKeptViewOnce(message.ClientService, message.ChatId, message.Content, message.SelfDestructType));
        }

        private static bool IsExpired(MessageContent content)
        {
            return content is MessageExpiredPhoto or MessageExpiredVideo or MessageExpiredVideoNote or MessageExpiredVoiceNote;
        }

        public static bool IsKeptExpired(MessageWithOwner message)
        {
            return IsExpired(message.Content) && CanRetain(message.ClientService, message.ChatId);
        }

        // Media whose TDLib file is never saved: only the Kept copy, and only while the Keeper allows it.
        private static bool IsSelfDestructing(MessageContent content, MessageSelfDestructType selfDestructType)
        {
            return selfDestructType != null || IsViewOnce(content, selfDestructType) || IsExpired(content);
        }

        /// <summary>
        /// Opens the Kept copy of an expired view-once photo or video in the gallery. True when
        /// handled, including when there is nothing left to show.
        /// </summary>
        public static async Task<bool> TryOpenKeptAsync(DialogViewModel viewModel, MessageViewModel message)
        {
            if (message.Content is not (MessageExpiredPhoto or MessageExpiredVideo or MessageExpiredVideoNote) || !IsKeptExpired(message))
            {
                return false;
            }

            var kept = await ResolveKeptFileAsync(message.ClientService, message.ChatId, message.Id);
            if (kept is not { } found
                || found.Entry.Content.Kind is not (TauCopyKind.Photo or TauCopyKind.Video or TauCopyKind.VideoNote)
                || !CanRetain(message.ClientService, message.ChatId))
            {
                ToastPopup.Show(viewModel.XamlRoot, TauStrings.Get("KeptMediaUnavailable"), ToastPopupIcon.Info);
                return true;
            }

            viewModel.OpenMedia(new GalleryKeptMessage(message.ClientService, message, found.Entry.Content, found.Path, found.Size), null);
            return true;
        }

        // The Kept file and its size, both read off the UI thread.
        private static Task<(KeptMediaEntry Entry, string Path, long Size)?> ResolveKeptFileAsync(IClientService clientService, long chatId, long messageId)
        {
            if (clientService is not ClientService service)
            {
                return Task.FromResult<(KeptMediaEntry Entry, string Path, long Size)?>(null);
            }

            return Task.Run<(KeptMediaEntry Entry, string Path, long Size)?>(() =>
            {
                try
                {
                    if (service.GetTauKeptMedia(chatId, messageId) is not { } kept)
                    {
                        return null;
                    }

                    var info = new System.IO.FileInfo(kept.Path);
                    return info.Exists && info.Length > 0 ? (kept.Entry, kept.Path, info.Length) : null;
                }
                catch
                {
                    return null;
                }
            });
        }

        /// <summary>
        /// Retained view-once media is viewed without OpenMessageContent. The gateway would
        /// swallow it anyway; resolving the Kept copy here keeps the preservation path warm.
        /// </summary>
        public static bool SkipOpenContent(GalleryMedia item)
        {
            if (item is GalleryKeptMessage)
            {
                return true;
            }

            if (item is not GalleryMessage message || message.ClientService is not ClientService || !IsKeptViewOnce(item))
            {
                return false;
            }

            _ = ResolveKeptAsync(message.ClientService, message.ChatId, message.Id);
            return true;
        }

        /// <summary>GetTauKeptMedia waits for the Keeper queue and disk: never on the UI thread.</summary>
        public static Task<(KeptMediaEntry Entry, string Path)?> ResolveKeptAsync(IClientService clientService, long chatId, long messageId)
        {
            if (clientService is not ClientService service)
            {
                return Task.FromResult<(KeptMediaEntry Entry, string Path)?>(null);
            }

            return Task.Run(() => service.GetTauKeptMedia(chatId, messageId));
        }

        /// <summary>
        /// Shows the Kept copy of a retained photo once TDLib no longer has the file locally,
        /// for example after the message expired. Upstream loading continues untouched.
        /// </summary>
        public static void ShowKeptPhoto(FrameworkElement owner, GalleryMedia item, File file, Image texture, UIElement button)
        {
            // Progress ticks are skipped: only a file TDLib does not have, or no longer has, is looked up.
            if (file.Local.IsDownloadingCompleted || file.Local.IsDownloadingActive || !item.IsPhoto || item is not GalleryMessage message || !IsKeptViewOnce(item))
            {
                return;
            }

            // One lookup in flight per item.
            if (_keptPhotos.TryGetValue(message, out _))
            {
                return;
            }

            _keptPhotos.Add(message, null);
            ShowKeptPhotoAsync(owner, message, texture, button);
        }

        private static async void ShowKeptPhotoAsync(FrameworkElement owner, GalleryMessage message, Image texture, UIElement button)
        {
            try
            {
                var kept = await ResolveKeptAsync(message.ClientService, message.ChatId, message.Id);
                if (kept == null)
                {
                    // Not kept yet (still downloading or copying): a later update may try again.
                    _keptPhotos.Remove(message);
                    return;
                }

                if (!ReferenceEquals(owner.Tag, message))
                {
                    return;
                }

                var file = await FileItem.GetFileFromPathAsync(kept.Value.Path);
                using (var stream = await file.OpenReadAsync())
                {
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);

                    if (ReferenceEquals(owner.Tag, message))
                    {
                        texture.Source = bitmap;
                        button.Opacity = 0;
                    }
                }
            }
            catch
            {
                // Keep whatever upstream shows.
            }
        }

        #endregion

        #region Save as

        /// <summary>
        /// The gallery's Save As, checked live: self-destructing media is only offered while
        /// the Keeper may retain it right now, whatever held when the gallery was opened.
        /// </summary>
        public static bool CanSave(GalleryMedia item)
        {
            return item.CanBeSaved
                && IsBypassLive(item)
                && (item is not GalleryMessage message
                    || !IsSelfDestructing(message.Content, message.SelfDestructType)
                    || CanRetain(message.ClientService, message.ChatId));
        }

        /// <summary>
        /// Save As from the gallery. Self-destructing media is always handled here and only
        /// ever copied from the Kept file: it never falls through to the TDLib file.
        /// </summary>
        public static async Task<bool> TrySaveKeptAsync(XamlRoot xamlRoot, GalleryMedia item)
        {
            if (item is not GalleryMessage message || !IsSelfDestructing(message.Content, message.SelfDestructType))
            {
                return false;
            }

            await SaveKeptAsync(xamlRoot, message.ClientService, message.ChatId, message.Id);
            return true;
        }

        /// <summary>Save As from a message menu, including messages whose content TDLib has expired.</summary>
        public static async Task<bool> TrySaveKeptAsync(XamlRoot xamlRoot, MessageWithOwner message)
        {
            if (!IsSelfDestructing(message.Content, message.SelfDestructType))
            {
                return false;
            }

            await SaveKeptAsync(xamlRoot, message.ClientService, message.ChatId, message.Id);
            return true;
        }

        // The Keeper policy is checked when the command runs, not when the menu was built.
        private static async Task SaveKeptAsync(XamlRoot xamlRoot, IClientService clientService, long chatId, long messageId)
        {
            var kept = CanRetain(clientService, chatId)
                ? await ResolveKeptAsync(clientService, chatId, messageId)
                : null;

            if (kept == null)
            {
                ToastPopup.Show(xamlRoot, TauStrings.Get("KeptMediaUnavailable"), ToastPopupIcon.Info);
                return;
            }

            var content = kept.Value.Entry.Content;
            var extension = System.IO.Path.GetExtension(content.FileName ?? string.Empty);

            // FileSavePicker doesn't support no extension.
            if (string.IsNullOrEmpty(extension))
            {
                extension = content.Kind switch
                {
                    TauCopyKind.Photo => ".jpg",
                    TauCopyKind.VoiceNote => ".ogg",
                    TauCopyKind.Audio => ".mp3",
                    TauCopyKind.Document => ".dat",
                    _ => ".mp4"
                };
            }

            try
            {
                var picker = new FileSavePicker();
                picker.FileTypeChoices.Add($"{extension.TrimStart('.').ToUpper()} File", new[] { extension });
                picker.SuggestedStartLocation = PickerLocationId.Downloads;
                picker.SuggestedFileName = string.IsNullOrEmpty(content.FileName)
                    ? $"{content.Kind}_{messageId >> 20}"
                    : System.IO.Path.GetFileNameWithoutExtension(content.FileName);

                var destination = await picker.PickSaveFileAsync(xamlRoot);
                if (destination != null && CanRetain(clientService, chatId))
                {
                    var source = await FileItem.GetFileFromPathAsync(kept.Value.Path);
                    await source.CopyAndReplaceAsync(destination);
                }
            }
            catch
            {
                ToastPopup.Show(xamlRoot, TauStrings.Get("KeptMediaUnavailable"), ToastPopupIcon.Error);
            }
        }

        #endregion

        #region Forward as copy

        /// <summary>
        /// Forward for a protected message TDLib refuses to forward. ChooseChats then sends it as a copy.
        /// </summary>
        public static bool CanCopyForward(MessageViewModel message, MessageProperties properties)
        {
            return !properties.CanBeForwarded && EffectiveCanBeForwarded(message, properties);
        }

        public static bool CanCopyForward(IDictionary<MessageId, MessageProperties> properties, ICollection<MessageViewModel> messages)
        {
            return properties.Count > 0
                && properties.Values.Any(x => !x.CanBeForwarded)
                && messages.All(x => properties.TryGetValue(new MessageId(x), out var property)
                    && EffectiveCanBeForwarded(x, property));
        }

        /// <summary>The swipe-to-share gesture: true when the message was handed to the copy path.</summary>
        public static bool TryCopyForward(DialogViewModel viewModel, MessageViewModel message)
        {
            if (viewModel == null || message.CanBeSaved || message.SelfDestructType != null || !CanBeForwarded(message.ClientService, message.ChatId, false))
            {
                return false;
            }

            CopyForward(viewModel, message);
            return true;
        }

        public static void CopyForward(DialogViewModel viewModel, MessageViewModel message)
        {
            viewModel.IsSelectionEnabled = false;
            ShowShareAsync(viewModel, message.Content is MessageAlbum album ? album.Messages.ToList() : new List<MessageViewModel> { message });
        }

        public static void CopyForwardSelected(DialogViewModel viewModel)
        {
            var messages = viewModel.SelectedItems.Values
                .DistinctBy(x => (x.ChatId, x.Id))
                .OrderBy(x => x.Id)
                .ToList();

            viewModel.IsSelectionEnabled = false;
            ShowShareAsync(viewModel, messages);
        }

        private static async void ShowShareAsync(DialogViewModel viewModel, IList<MessageViewModel> messages)
        {
            var properties = await viewModel.ClientService.GetMessagePropertiesAsync(messages.Select(x => new MessageId(x)));

            var share = new List<MessageToShare>(messages.Count);

            foreach (var message in messages)
            {
                if (properties.TryGetValue(new MessageId(message), out var property)
                    && EffectiveCanBeForwarded(message, property))
                {
                    share.Add(new MessageToShare(message, property));
                }
            }

            if (share.Count > 0)
            {
                await viewModel.ShowPopupAsync(new ChooseChatsPopup(), new ChooseChatsConfigurationShareMessages(share));
            }
        }

        /// <summary>
        /// ChooseChats: false leaves the upstream ForwardMessages untouched. Otherwise this call
        /// owns the send, either as the same ForwardMessages or, for protected sources, as copies.
        /// </summary>
        public static bool ForwardMessages(IClientService clientService, XamlRoot xamlRoot, long chatId, MessageTopic topicId, long fromChatId, Vector<long> messageIds, MessageSendOptions options, bool sendCopy, bool removeCaption)
        {
            if (!ContentProtectionGuard.CanBypassProtection(TauSettings.Current) || clientService is not ClientService)
            {
                return false;
            }

            ForwardOrCopyAsync(clientService, xamlRoot, chatId, topicId, fromChatId, messageIds, options, sendCopy, removeCaption);
            return true;
        }

        private static async void ForwardOrCopyAsync(IClientService clientService, XamlRoot xamlRoot, long chatId, MessageTopic topicId, long fromChatId, Vector<long> messageIds, MessageSendOptions options, bool sendCopy, bool removeCaption)
        {
            try
            {
                if (await TryForwardAsCopyAsync(clientService, xamlRoot, chatId, topicId, fromChatId, messageIds, options) == null)
                {
                    clientService.Send(new ForwardMessages(chatId, topicId, fromChatId, messageIds, options, sendCopy, removeCaption));
                }
            }
            catch (Exception error)
            {
                ShowCopyError(xamlRoot, error.Message);
            }
        }

        /// <summary>
        /// Sends the messages as copies when ContentProtectionGuard routes them so; null means
        /// TDLib forwarding applies unchanged. Media is downloaded first, since copies are uploads.
        /// </summary>
        public static async Task<TdObject> TryForwardAsCopyAsync(IClientService clientService, XamlRoot xamlRoot, long chatId, MessageTopic topicId, long fromChatId, IReadOnlyList<long> messageIds, MessageSendOptions options)
        {
            var snapshot = TauSettings.Current;
            if (!ContentProtectionGuard.CanBypassProtection(snapshot) || clientService is not ClientService service || messageIds.Count == 0)
            {
                return null;
            }

            // Secret chats are never copied; an unknown source is left to TDLib.
            if (!clientService.TryGetChat(fromChatId, out Chat source) || source.Type is ChatTypeSecret)
            {
                return null;
            }

            var properties = await clientService.GetMessagePropertiesAsync(messageIds.Select(x => new MessageId(fromChatId, x)));
            var blocked = messageIds.Any(x => !properties.TryGetValue(new MessageId(fromChatId, x), out var property) || !property.CanBeForwarded);

            if (!ContentProtectionGuard.ShouldRouteForwardAsCopy(snapshot, source.HasProtectedContent, blocked))
            {
                return null;
            }

            var ids = messageIds.OrderBy(x => x).ToVector();

            var response = await clientService.SendAsync(new GetMessages(fromChatId, ids));
            if (response is not Messages messages || messages.MessagesValue.Any(x => x == null))
            {
                return Fail(xamlRoot, response as Error ?? new Error(400, "Message not found"));
            }

            var downloads = false;

            foreach (var message in messages.MessagesValue)
            {
                var file = GetCopyFile(message.Content);
                if (file == null || file.Local.IsDownloadingCompleted)
                {
                    continue;
                }

                downloads = true;

                var downloaded = await clientService.DownloadFileAsync(file, 32);
                if (downloaded?.Local.IsDownloadingCompleted != true)
                {
                    return Fail(xamlRoot, new Error(400, TauStrings.Get("ForwardCopyDownloadFailed")));
                }
            }

            // The copy reads local paths from the messages, so take them again once downloaded.
            if (downloads)
            {
                response = await clientService.SendAsync(new GetMessages(fromChatId, ids));
                if (response is not Messages refreshed || refreshed.MessagesValue.Any(x => x == null))
                {
                    return Fail(xamlRoot, response as Error ?? new Error(400, "Message not found"));
                }

                messages = refreshed;
            }

            var results = await service.SendForwardAsCopyAsync(messages.MessagesValue, chatId, topicId, null, options);

            var error = results.OfType<Error>().FirstOrDefault();
            if (error != null)
            {
                return Fail(xamlRoot, error);
            }

            return results.LastOrDefault() ?? new Ok();
        }

        // ClientService.TauProtectionFile picks the same file for the copy.
        private static File GetCopyFile(MessageContent content) => content switch
        {
            MessagePhoto photo => photo.Photo.Sizes.LastOrDefault()?.Photo,
            MessageVideo video => video.Video.VideoValue,
            MessageAudio audio => audio.Audio.AudioValue,
            MessageVoiceNote voiceNote => voiceNote.VoiceNote.Voice,
            MessageVideoNote videoNote => videoNote.VideoNote.Video,
            MessageAnimation animation => animation.Animation.AnimationValue,
            MessageDocument document => document.Document.DocumentValue,
            _ => null
        };

        private static Error Fail(XamlRoot xamlRoot, Error error)
        {
            ShowCopyError(xamlRoot, error.Message);
            return error;
        }

        private static void ShowCopyError(XamlRoot xamlRoot, string message)
        {
            if (xamlRoot != null)
            {
                ToastPopup.Show(xamlRoot, TauStrings.Format("ForwardCopyFailed", message), ToastPopupIcon.Error);
            }
        }

        #endregion

        #region Secret chats double warning

        /// <summary>Two explicit, destructive confirmations before view-once retention reaches secret chats.</summary>
        public static async Task<bool> ConfirmSecretChatsViewOnceAsync(ViewModelBase viewModel)
        {
            var title = TauStrings.Get("ViewOnceSecretChatsTitle");

            var first = await viewModel.ShowPopupAsync(TauStrings.Get("SecretChatsViewOnceWarning"), title,
                TauStrings.Get("SecretChatsViewOnceContinue"), Strings.Cancel, destructive: true);
            if (first != ModalPopupResult.Primary)
            {
                return false;
            }

            var second = await viewModel.ShowPopupAsync(TauStrings.Get("SecretChatsViewOnceConfirm"), title,
                TauStrings.Get("SecretChatsViewOnceEnable"), Strings.Cancel, destructive: true);

            return second == ModalPopupResult.Primary;
        }

        #endregion
    }
}
