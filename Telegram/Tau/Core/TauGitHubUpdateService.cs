// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Services;
using Telegram.Services.Settings;
using Telegram.Services.Updates;
using Windows.System;

namespace Telegram.Tau.Core
{
    public sealed class TauGitHubUpdateService : ICloudUpdateService
    {
        private const string Latest = "https://api.github.com/repos/oviron/regram/releases/latest";
        private const string LastCheckKey = "RegramGitHubLastCheckUtc";
        private static readonly HttpClient Client = new()
        {
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };

        // The resolver creates one service per session. All accounts share the same package.
        private sealed record AvailableUpdate(TauRelease Release, CloudUpdate Cloud);
        private static readonly SemaphoreSlim CheckLock = new(1, 1);
        private static readonly SemaphoreSlim LaunchLock = new(1, 1);
        private static volatile AvailableUpdate _available;
        private static long _lastCheck;
        private readonly IEventAggregator _aggregator;
        private AvailableUpdate _announced;

        static TauGitHubUpdateService()
        {
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("Regram-Updater");
        }

        public TauGitHubUpdateService(IEventAggregator aggregator)
        {
            _aggregator = aggregator;
        }

        public CloudUpdate NextUpdate => _available?.Cloud;
        public string ReleaseTag => _available?.Release.TagName;
        public bool LastCheckFailed { get; private set; }

        public async Task UpdateAsync(bool force)
        {
            await CheckLock.WaitAsync();
            try
            {
                if (!force && !TauSettings.CheckGitHubUpdates) return;

                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!force && _lastCheck == 0)
                {
                    try { _lastCheck = SettingsStore.Local.GetValueOrDefault(LastCheckKey, 0L); }
                    catch (Exception ex) { Logger.Error(ex); }
                }

                if (force || now < _lastCheck || now - _lastCheck >= 6 * 60 * 60)
                {
                    _lastCheck = now;
                    try { SettingsStore.Local.SetValue(LastCheckKey, now); }
                    catch (Exception ex) { Logger.Error(ex); }

                    var json = await Client.GetStringAsync(Latest);
                    var release = TauUpdateChecker.ParseRelease(json);
                    _available = GetUpdate(release);
                    LastCheckFailed = false;
                }

                if (_available != null && _announced != _available)
                {
                    _announced = _available;
                    _aggregator.Publish(new UpdateAppVersion(_available.Cloud));
                }
            }
            catch (Exception ex)
            {
                // App activation and other upstream callers do not handle failed HTTP requests.
                LastCheckFailed = true;
                Logger.Error(ex);
            }
            finally
            {
                CheckLock.Release();
            }
        }

        private static AvailableUpdate GetUpdate(TauRelease release)
        {
            if (release == null) return null;
            var current = AppIdentity.Version.ToVersion().ToString();
            if (!TauUpdateChecker.IsNewerVersion(current, release.TagName, out var version)) return null;

            return new AvailableUpdate(release, new CloudUpdate
            {
                Version = version,
                Changelog = release.Body ?? string.Empty,
                // CloudUpdate.IsReady uses this flag for an actionable update with no TDLib document.
                IsStorePackage = true
            });
        }

        public async Task<bool> LaunchAsync()
        {
            var update = _available;
            if (update == null || !LaunchLock.Wait(0)) return false;
            try
            {
                var release = update.Release;
                var asset = TauUpdateChecker.SelectAsset(release.Assets, AppIdentity.Architecture.ToString());
                if (asset == null)
                    return await Launcher.LaunchUriAsync(ReleaseUri(release.HtmlUrl, "tag"));

                var sums = TauUpdateChecker.SelectChecksums(release.Assets);
                var path = await DownloadAsync(asset, sums, update.Cloud.Version);
                var item = await FileItem.GetFileFromPathAsync(path);
                var file = await item.ToStorageFileAsync();
                return await Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                return false;
            }
            finally
            {
                LaunchLock.Release();
            }
        }

        private static Uri ReleaseUri(string url, string kind)
        {
            var root = new Uri($"https://github.com/oviron/regram/releases/{kind}/");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !root.IsBaseOf(uri))
                throw new InvalidDataException("Invalid GitHub release URL.");
            return uri;
        }

        private static async Task<string> DownloadAsync(TauReleaseAsset asset, TauReleaseAsset sums, Version version)
        {
            var checksums = sums == null ? null
                : await Client.GetStringAsync(ReleaseUri(sums.BrowserDownloadUrl, "download")).ConfigureAwait(false);

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            using var response = await Client.GetAsync(ReleaseUri(asset.BrowserDownloadUrl, "download"),
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // AppPaths maps to ApplicationData.Current.LocalCacheFolder for packaged builds.
            var folder = Directory.CreateDirectory(Path.Combine(AppPaths.LocalCachePath, "RegramUpdates"));
            var path = Path.Combine(folder.FullName, $"Regram-{version}{Path.GetExtension(asset.Name)}");
            var temporary = Path.Combine(folder.FullName, $"{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 81920, useAsync: true))
                {
                    await response.Content.CopyToAsync(stream, timeout.Token).ConfigureAwait(false);
                    stream.Position = 0;
                    if (sums != null && !TauUpdateChecker.VerifySha256(stream, checksums, asset.Name))
                        throw new InvalidDataException("GitHub release SHA-256 verification failed.");
                }
                File.Move(temporary, path, overwrite: true);
                return path;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }
}
