//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Linq;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Common
{
    // The menu items that act on a message's file, shared by every menu that shows a message.
    // The checks and actions are static and take the instance as their parameter, so a menu
    // allocates this object and no bound delegate per item.
    public sealed partial class MessageFileActions
    {
        private readonly MessageWithOwner _message;
        private readonly XamlRoot _xamlRoot;
        private readonly IStorageService _storageService;

        public MessageFileActions(MessageWithOwner message, XamlRoot xamlRoot, IStorageService storageService)
        {
            _message = message;
            _xamlRoot = xamlRoot;
            _storageService = storageService;
        }

        public void CreateCopyItems(MenuFlyout flyout)
        {
            flyout.CreateFlyoutItem(CanCopyImage, CopyImage, this, Strings.CopyImage, Icons.Image);

            if (_message.Content is not MessageAlbum)
            {
                flyout.CreateFlyoutItem(CanCopyPath, CopyPath, this, Strings.CopyAsPath, Icons.CopyAsPath);
            }
        }

        public void CreateFileItems(MenuFlyout flyout)
        {
            flyout.CreateFlyoutItem(CanSaveAnimation, SaveAnimation, this, Strings.SaveToGIFs, Icons.Gif);
            flyout.CreateFlyoutItem(CanSaveNotificationSound, SaveNotificationSound, this, Strings.SaveForNotifications, Icons.MusicNote2);
            flyout.CreateFlyoutItem(CanSaveAs, SaveAs, this, Strings.SaveAs, Icons.SaveAs);
            flyout.CreateFlyoutItem(CanOpenWith, OpenWith, this, Strings.OpenWith, Icons.OpenWith);
            flyout.CreateFlyoutItem(CanOpenFolder, OpenFolder, this, Strings.ShowInFolder, Icons.FolderOpen);
        }

        #region Copy image

        private static bool CanCopyImage(MessageFileActions actions)
        {
            var message = actions._message;
            if (message.SelfDestructType is not null || !Tau.UI.TauProtectionUi.CanBeSaved(message)) // Regram
            {
                return false;
            }

            if (message.Content is MessagePhoto)
            {
                return true;
            }
            else if (message.Content is MessageInvoice invoice)
            {
                return invoice.ProductInfo.Photo != null;
            }
            else if (message.Content is MessageText text)
            {
                return text.LinkPreview != null && text.LinkPreview.HasPhoto();
            }

            return false;
        }

        private static async void CopyImage(MessageFileActions actions)
        {
            var message = actions._message;

            var photo = message.Content.GetPhoto();
            if (photo == null)
            {
                return;
            }

            var big = photo.GetBig();
            if (big == null)
            {
                return;
            }

            var cached = await message.ClientService.GetFileAsync(big.Photo);
            if (cached != null)
            {
                var dataPackage = new DataPackage();
                dataPackage.SetBitmap(RandomAccessStreamReference.CreateFromFile(await cached.ToStorageFileAsync()));
                ClipboardEx.TrySetContent(dataPackage);

                ToastPopup.Show(actions._xamlRoot, Strings.ImageCopied, ToastPopupIcon.Copied);
            }
        }

        #endregion

        #region Copy path

        private static bool CanCopyPath(MessageFileActions actions)
        {
            var message = actions._message;
            if (message.SelfDestructType is not null || !Tau.UI.TauProtectionUi.CanBeSaved(message)) // Regram
            {
                return false;
            }

            var file = message.GetFile();
            if (file != null)
            {
                return file.Local.IsDownloadingCompleted;
            }

            return false;
        }

        private static async void CopyPath(MessageFileActions actions)
        {
            var file = actions._message.GetFile();
            if (file != null)
            {
                await actions._storageService.CopyFilePathAsync(actions._xamlRoot, file);
            }
        }

        #endregion

        #region Save to GIFs

        private static bool CanSaveAnimation(MessageFileActions actions)
        {
            var message = actions._message;
            if (!Tau.UI.TauProtectionUi.CanBeSaved(message)) // Regram
            {
                return false;
            }

            if (message.Content is MessageText text)
            {
                return text.LinkPreview != null && text.LinkPreview.Type is LinkPreviewTypeAnimation;
            }
            else if (message.Content is MessageAnimation)
            {
                return true;
            }

            return false;
        }

        private static void SaveAnimation(MessageFileActions actions)
        {
            var message = actions._message;

            if (message.Content is MessageAnimation animation)
            {
                message.ClientService.Send(new AddSavedAnimation(new InputFileId(animation.Animation.AnimationValue.Id)));
            }
            else if (message.Content is MessageText text && text.LinkPreview != null && text.LinkPreview.Type is LinkPreviewTypeAnimation previewAnimation)
            {
                message.ClientService.Send(new AddSavedAnimation(new InputFileId(previewAnimation.Animation.AnimationValue.Id)));
            }

            ToastPopup.Show(actions._xamlRoot, ClientEx.ParseMarkdown(Strings.GifSavedHint), ToastPopupIcon.Gif);
        }

        #endregion

        #region Save for notifications

        private static bool CanSaveNotificationSound(MessageFileActions actions)
        {
            var message = actions._message;
            if (!Tau.UI.TauProtectionUi.CanBeSaved(message)) // Regram
            {
                return false;
            }

            var options = message.ClientService.Options;

            // TODO: max count
            if (message.Content is MessageText text)
            {
                if (text.LinkPreview?.Type is LinkPreviewTypeAudio previewAudio)
                {
                    return previewAudio.Audio.Duration <= options.NotificationSoundDurationMax
                        && previewAudio.Audio.AudioValue.Size <= options.NotificationSoundSizeMax;
                }
                else if (text.LinkPreview?.Type is LinkPreviewTypeVoiceNote previewVoiceNote)
                {
                    return previewVoiceNote.VoiceNote.Duration <= options.NotificationSoundDurationMax
                        && previewVoiceNote.VoiceNote.Voice.Size <= options.NotificationSoundSizeMax;
                }
            }
            else if (message.Content is MessageAudio audio)
            {
                return audio.Audio.Duration <= options.NotificationSoundDurationMax
                    && audio.Audio.AudioValue.Size <= options.NotificationSoundSizeMax;
            }
            else if (message.Content is MessageVoiceNote voiceNote)
            {
                return voiceNote.VoiceNote.Duration <= options.NotificationSoundDurationMax
                    && voiceNote.VoiceNote.Voice.Size <= options.NotificationSoundSizeMax;
            }

            return false;
        }

        private static void SaveNotificationSound(MessageFileActions actions)
        {
            var message = actions._message;

            if (message.Content is MessageAudio audio)
            {
                message.ClientService.Send(new AddSavedNotificationSound(new InputFileId(audio.Audio.AudioValue.Id)));
            }
            else if (message.Content is MessageVoiceNote voiceNote)
            {
                message.ClientService.Send(new AddSavedNotificationSound(new InputFileId(voiceNote.VoiceNote.Voice.Id)));
            }
            else if (message.Content is MessageText text && text.LinkPreview != null)
            {
                if (text.LinkPreview.Type is LinkPreviewTypeAudio previewAudio)
                {
                    message.ClientService.Send(new AddSavedNotificationSound(new InputFileId(previewAudio.Audio.AudioValue.Id)));
                }
                else if (text.LinkPreview.Type is LinkPreviewTypeVoiceNote previewVoiceNote)
                {
                    message.ClientService.Send(new AddSavedNotificationSound(new InputFileId(previewVoiceNote.VoiceNote.Voice.Id)));
                }
            }

            var title = Strings.SoundAdded + Environment.NewLine + Strings.SoundAddedSubtitle;
            var entity = new TextEntity(0, Strings.SoundAdded.Length, new TextEntityTypeBold());

            var temp = new FormattedText(title, new[] { entity });
            var markdown = ClientEx.ParseMarkdown(temp);

            ToastPopup.Show(actions._xamlRoot, markdown, ToastPopupIcon.SoundDownload);
        }

        #endregion

        #region Save as

        // A file with a remote copy can be saved before it is downloaded: the save downloads it.
        private static bool CanSaveAs(MessageFileActions actions)
        {
            var message = actions._message;
            if (Tau.UI.TauProtectionUi.IsKeptExpired(message)) return true; // Regram
            if (!Tau.UI.TauProtectionUi.CanSaveFile(message)) // Regram
            {
                return false;
            }

            if (message.Content is MessageAlbum album)
            {
                foreach (var item in album.Messages)
                {
                    var temp = item.GetFile();
                    if (temp != null && string.IsNullOrEmpty(temp.Remote.UniqueId))
                    {
                        return false;
                    }
                }

                return true;
            }

            var file = message.GetFile();
            if (file != null)
            {
                return !string.IsNullOrEmpty(file.Remote.UniqueId);
            }

            return false;
        }

        private static async void SaveAs(MessageFileActions actions)
        {
            var message = actions._message;
            if (await Tau.UI.TauProtectionUi.TrySaveKeptAsync(actions._xamlRoot, message)) return; // Regram

            if (message.Content is MessageAlbum album)
            {
                await actions._storageService.SaveFilesAsync(actions._xamlRoot, album.Messages.Select(x => (x.GetFile(), x.ChatId, x.Id)));
            }
            else
            {
                var file = message.GetFile();
                if (file != null)
                {
                    await actions._storageService.SaveFileAsAsync(actions._xamlRoot, file, message.ChatId, message.Id);
                }
            }
        }

        #endregion

        #region Open with

        private static bool CanOpenWith(MessageFileActions actions)
        {
            var message = actions._message;
            if (message.SelfDestructType is not null || !Tau.UI.TauProtectionUi.CanBeSaved(message)) // Regram
            {
                return false;
            }

            return message.Content switch
            {
                MessageAudio audio => audio.Audio.AudioValue.Local.IsDownloadingCompleted,
                MessageDocument document => document.Document.DocumentValue.Local.IsDownloadingCompleted,
                MessageVideo video => video.Video.VideoValue.Local.IsDownloadingCompleted,
                _ => false
            };
        }

        private static async void OpenWith(MessageFileActions actions)
        {
            var file = actions._message.GetFile();
            if (file != null)
            {
                await actions._storageService.OpenFileWithAsync(file);
            }
        }

        #endregion

        #region Show in folder

        private static bool CanOpenFolder(MessageFileActions actions)
        {
            var message = actions._message;
            if (message.SelfDestructType is not null || !Tau.UI.TauProtectionUi.CanBeSaved(message)) // Regram
            {
                return false;
            }

            var storageService = actions._storageService;

            return message.Content switch
            {
                MessagePhoto photo => storageService.CheckAccessToFolder(photo.Photo.GetBig()?.Photo),
                MessageAudio audio => storageService.CheckAccessToFolder(audio.Audio.AudioValue),
                MessageDocument document => storageService.CheckAccessToFolder(document.Document.DocumentValue),
                MessageVideo video => storageService.CheckAccessToFolder(video.Video.VideoValue),
                _ => false
            };
        }

        private static async void OpenFolder(MessageFileActions actions)
        {
            var file = actions._message.GetFile();
            if (file != null)
            {
                await actions._storageService.OpenFolderAsync(file);
            }
        }

        #endregion
    }
}
