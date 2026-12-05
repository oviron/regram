//
// Copyright Regram contributors.
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//
using System;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Gallery;
using Windows.Foundation;

namespace Telegram.Tau.UI
{
    /// <summary>
    /// A view-once message TDLib has already expired, shown from its Kept copy. The Kept file
    /// stands in as a completed local file, so the gallery shows the photo and plays the video
    /// from disk the same way it does any downloaded media, without asking TDLib for anything.
    /// </summary>
    public sealed partial class GalleryKeptMessage : GalleryMessage
    {
        public GalleryKeptMessage(IClientService clientService, MessageWithOwner message, TauCopyItem content, string path, long size)
            : base(clientService, message, null)
        {
            var id = KeptFileId(message.ChatId, message.Id);
            var uniqueId = $"regram_kept_{message.ChatId}_{message.Id}";

            File = new File(id, size, size,
                new LocalFile(path, false, false, false, true, 0, size, size),
                new RemoteFile(string.Empty, uniqueId, false, true, size));

            Thumbnail = null;
            Minithumbnail = null;
            Constraint = content.Width > 0 && content.Height > 0
                ? (object)new Size(content.Width, content.Height)
                : null;

            IsMedia = true;
            IsVideo = content.Kind is TauCopyKind.Video or TauCopyKind.VideoNote;
            IsVideoNote = content.Kind is TauCopyKind.VideoNote;
            IsLoopingEnabled = content.Kind is TauCopyKind.VideoNote;
            Duration = content.Duration;
            HasStickers = false;

            // Never forwarded, copied, edited or opened elsewhere: Save As copies the Kept file.
            HasProtectedContent = true;
            CanBeSaved = true;
            CanBeShared = false;
            CanBeCopied = false;
            CanBeEdited = false;
        }

        // TDLib file ids are positive, so a negative one never meets a real file.
        private static int KeptFileId(long chatId, long messageId)
        {
            return -1 - (HashCode.Combine(chatId, messageId) & int.MaxValue);
        }
    }
}
