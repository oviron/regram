//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Td.Api;

namespace Telegram.Services.Calls
{
    /// <summary>
    /// The neural weights Opus rebuilds lost audio with, which webrtc.lib comes without.
    /// </summary>
    public static class OpusDnnWeights
    {
        // Goes with the Opus inside webrtc.lib: the weights of another version do not fit it.
        private const int Version = 1;

        private static int _downloading;

        /// <summary>
        /// Empty while the weights are not there yet: a call starts without them rather than wait
        /// for the download, which is for the next one.
        /// </summary>
        public static string GetPath(IClientService clientService)
        {
            var path = System.IO.Path.Combine(AppPaths.LocalPath, $"call_packet_recovery_model_{Version}.bin");
            if (System.IO.File.Exists(path))
            {
                return path;
            }

            _ = DownloadAsync(clientService, path);
            return string.Empty;
        }

        private static async Task DownloadAsync(IClientService clientService, string path)
        {
            if (Interlocked.Exchange(ref _downloading, 1) == 1)
            {
                return;
            }

            try
            {
                var model = await clientService.SendAsync(new GetCallPacketRecoveryModel(Version));
                if (model is not CallPacketRecoveryModel recovery)
                {
                    Logger.Error("The Opus weights are not available");
                    return;
                }

                var file = await clientService.DownloadFileAsync(recovery.Model.DocumentValue, 16);
                if (!file.Local.IsDownloadingCompleted)
                {
                    Logger.Error("The Opus weights could not be downloaded");
                    return;
                }

                System.IO.File.Move(file.Local.Path, path);
                clientService.Send(new DeleteFile(file.Id));
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _downloading, 0);
            }
        }
    }
}
