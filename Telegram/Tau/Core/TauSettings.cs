// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Immutable;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

#nullable enable

namespace Telegram.Tau.Core
{
    public enum ConsentDecision { Pending = 0, Disabled = 1, Enabled = 2 }

    public sealed record DangerousConsentRecord(int Version, ConsentDecision Decision, DateTimeOffset? DateUtc);

    /// <summary>Raw per-account intent; GetGhostSettings returns a consent-gated snapshot.</summary>
    public sealed record GhostSettings
    {
        private bool? _enabled;
        private int _autoOfflineDelaySeconds = 5;

        // P1.1 stored only these four flags. Missing Enabled preserves that intent;
        // an explicit false always wins. New, empty settings remain entirely disabled.
        public bool Enabled
        {
            get => _enabled ?? (HideOnline || HideReadReceipts || HideTyping || HideContentOpened);
            init => _enabled = value;
        }
        public bool HideOnline { get; init; }
        public bool HideReadReceipts { get; init; }
        public bool HideTyping { get; init; }
        public bool HideContentOpened { get; init; }
        public bool HideStories { get; init; }
        public bool HideChannelViews { get; init; }
        public int AutoOfflineDelaySeconds
        {
            get => _autoOfflineDelaySeconds;
            init => _autoOfflineDelaySeconds = Math.Clamp(value, 0, 300);
        }
        public bool ReadOnReply { get; init; }
        public bool SendScheduledWithDelay { get; init; }

        // The serialized legacy migration makes Enabled explicit; compare effective values,
        // so old in-memory records and their persisted/reloaded equivalents stay equal.
        public bool Equals(GhostSettings? other) => other != null
            && Enabled == other.Enabled && HideOnline == other.HideOnline
            && HideReadReceipts == other.HideReadReceipts && HideTyping == other.HideTyping
            && HideContentOpened == other.HideContentOpened && HideStories == other.HideStories
            && HideChannelViews == other.HideChannelViews && AutoOfflineDelaySeconds == other.AutoOfflineDelaySeconds
            && ReadOnReply == other.ReadOnReply && SendScheduledWithDelay == other.SendScheduledWithDelay;
        public override int GetHashCode() => HashCode.Combine(
            HashCode.Combine(Enabled, HideOnline, HideReadReceipts, HideTyping, HideContentOpened),
            HashCode.Combine(HideStories, HideChannelViews, AutoOfflineDelaySeconds, ReadOnReply, SendScheduledWithDelay));
    }

    public sealed record TauSettingsSnapshot
    {
        public DangerousConsentRecord? Consent { get; init; }
        public bool ShowBotApiIdInProfile { get; init; }
        public bool ShowDcInProfile { get; init; }
        public bool ShowSecondsInMessageTime { get; init; }
        public bool HideStoriesInChatList { get; init; }
        public bool EnableExtendedAccountLimit { get; init; }
        public bool CheckGitHubUpdates { get; init; } = true;
        public bool OledModeEnabled { get; init; }
        public string? OledPreviousThemeSnapshot { get; init; }

        public ImmutableDictionary<long, GhostSettings> PerAccountGhostSettings { get; init; }
            = ImmutableDictionary<long, GhostSettings>.Empty;

        [JsonPropertyName("SaveDeletedMessages")]
        public bool SaveDeletedMessagesRaw { get; init; }
        [JsonPropertyName("SaveEditHistory")]
        public bool SaveEditHistoryRaw { get; init; }
        [JsonPropertyName("BypassContentProtection")]
        public bool BypassContentProtectionRaw { get; init; }
        [JsonPropertyName("IgnoreViewOnceMedia")]
        public bool IgnoreViewOnceMediaRaw { get; init; }
        [JsonPropertyName("IgnoreViewOnceInSecretChats")]
        public bool IgnoreViewOnceInSecretChatsRaw { get; init; }

        [JsonIgnore]
        public bool DangerousFeaturesAllowed => Consent != null
            && Consent.Version == TauSettings.CurrentConsentVersion
            && Consent.Decision == ConsentDecision.Enabled;

        [JsonIgnore]
        public bool IsPendingConsent => Consent == null || Consent.Version != TauSettings.CurrentConsentVersion
            || Consent.Decision is not (ConsentDecision.Disabled or ConsentDecision.Enabled);

        [JsonIgnore]
        public bool SaveDeletedMessages => DangerousFeaturesAllowed && SaveDeletedMessagesRaw;
        [JsonIgnore]
        public bool SaveEditHistory => DangerousFeaturesAllowed && SaveEditHistoryRaw;
        [JsonIgnore]
        public bool BypassContentProtection => DangerousFeaturesAllowed && BypassContentProtectionRaw;
        [JsonIgnore]
        public bool IgnoreViewOnceMedia => DangerousFeaturesAllowed && IgnoreViewOnceMediaRaw;
        [JsonIgnore]
        public bool IgnoreViewOnceInSecretChats => DangerousFeaturesAllowed && IgnoreViewOnceInSecretChatsRaw;
        [JsonIgnore]
        public bool CorruptSettingsDetected { get; init; }

        // Account keys are (long)Session.Id, including 0, never Options.MyId/UserId.
        // P3.2/UI must use the same namespace. Remove the entry on logout/slot reuse.
        public GhostSettings GetGhostSettings(long accountKey) => DangerousFeaturesAllowed
            && PerAccountGhostSettings.TryGetValue(accountKey, out var settings) && settings.Enabled
                ? settings : new GhostSettings();
    }

    /// <summary>
    /// Synchronous, process-wide settings. Capture Current once for a coherent decision.
    /// Raw flags express intent only; dangerous actions must use the effective getters.
    /// </summary>
    public static class TauSettings
    {
        public const int CurrentConsentVersion = 1;
        public const int ConsentVersion = CurrentConsentVersion;

        private static readonly object Sync = new();
        private static TauSettingsSnapshot _current = new();
        private static string? _settingsFilePath;
        private static Exception? _lastStorageError;
        private static int _initialized;

        public static TauSettingsSnapshot Current
        {
            get { EnsureInitialized(); return Volatile.Read(ref _current); }
        }

        public static bool DangerousFeaturesAllowed => Current.DangerousFeaturesAllowed;
        public static bool CheckGitHubUpdates => Current.CheckGitHubUpdates;
        public static bool IsPendingConsent => Current.IsPendingConsent;
        public static bool CorruptSettingsDetected => Current.CorruptSettingsDetected;
        public static Exception? LastStorageError => Volatile.Read(ref _lastStorageError);
        public static event Action<TauSettingsSnapshot>? Changed;
        public static GhostSettings GetGhostSettings(long accountKey) => Current.GetGhostSettings(accountKey);

        public static void Initialize()
        {
            lock (Sync)
            {
                if (_initialized != 0) return;
#if WINDOWS_UWP
                Initialize(Path.Combine(Telegram.AppPaths.LocalPath, "Regram", "settings.json"));
#else
                Initialize(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Regram", "settings.json"));
#endif
            }
        }

        public static void EnsureInitialized()
        {
            if (Volatile.Read(ref _initialized) == 0) Initialize();
        }

        /// <summary>Loads once. ResetForTests is required before switching stores in tests.</summary>
        public static void Initialize(string settingsFilePath)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsFilePath);
            lock (Sync)
            {
                if (_initialized != 0) return;
                _settingsFilePath = Path.GetFullPath(settingsFilePath);
                var snapshot = new TauSettingsSnapshot();
                try
                {
                    using var stream = File.OpenRead(_settingsFilePath);
                    snapshot = JsonSerializer.Deserialize(stream, TauSettingsJsonContext.Default.TauSettingsSnapshot)
                        ?? throw new JsonException("Settings must be an object, not null.");
                    if (!IsValid(snapshot)) throw new JsonException("Invalid settings values.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                catch (JsonException error)
                {
                    snapshot = new TauSettingsSnapshot { CorruptSettingsDetected = true };
                    Volatile.Write(ref _lastStorageError, error);
                    try
                    {
                        // Keep the original until a later successful atomic save replaces it.
                        File.Copy(_settingsFilePath, _settingsFilePath + ".corrupt."
                            + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") + "." + Guid.NewGuid().ToString("N"));
                    }
                    catch (Exception backupError) when (IsStorageError(backupError))
                    {
                        Volatile.Write(ref _lastStorageError, backupError);
                    }
                }
                catch (Exception error) when (IsStorageError(error))
                {
                    // Unreadable storage is distinct from missing or malformed settings.
                    snapshot = new TauSettingsSnapshot();
                    Volatile.Write(ref _lastStorageError, error);
                }

                Volatile.Write(ref _current, snapshot);
                Volatile.Write(ref _initialized, 1);
            }
        }

        public static bool SetConsent(ConsentDecision decision)
        {
            if (decision is not (ConsentDecision.Pending or ConsentDecision.Disabled or ConsentDecision.Enabled))
                throw new ArgumentOutOfRangeException(nameof(decision));
            return TryUpdate(snapshot => snapshot with
            {
                Consent = new DangerousConsentRecord(CurrentConsentVersion, decision,
                    decision == ConsentDecision.Pending ? null : DateTimeOffset.UtcNow)
            });
        }

        /// <summary>
        /// Mutates and publishes under one lock, then saves. False means memory changed but
        /// persistence failed (see LastStorageError). In particular, revocation is immediate.
        /// The transform must be pure and must not call back into TauSettings.
        /// </summary>
        public static bool TryUpdate(Func<TauSettingsSnapshot, TauSettingsSnapshot> transform)
        {
            ArgumentNullException.ThrowIfNull(transform);
            EnsureInitialized();
            TauSettingsSnapshot snapshot;
            bool saved;
            lock (Sync)
            {
                snapshot = transform(_current);
                if (snapshot == null || !IsValid(snapshot)) throw new ArgumentException("Invalid settings snapshot.", nameof(transform));
                Volatile.Write(ref _current, snapshot);
                saved = Save(snapshot);
            }
            // Observers run outside the settings lock and cannot prevent publishing/revoking consent.
            if (Changed is { } changed)
                foreach (Action<TauSettingsSnapshot> observer in changed.GetInvocationList())
                    try { observer(snapshot); } catch (Exception) { }
            return saved;
        }

        private static bool IsValid(TauSettingsSnapshot snapshot)
        {
            if (snapshot.PerAccountGhostSettings == null) return false;
            foreach (var pair in snapshot.PerAccountGhostSettings)
                if (pair.Value == null) return false;
            return snapshot.Consent == null || (snapshot.Consent.Version >= 0
                && snapshot.Consent.Decision is ConsentDecision.Pending or ConsentDecision.Disabled or ConsentDecision.Enabled);
        }

        private static bool Save(TauSettingsSnapshot snapshot)
        {
            string? temporaryPath = null;
            try
            {
                var directory = Path.GetDirectoryName(_settingsFilePath!)!;
                Directory.CreateDirectory(directory);
                temporaryPath = Path.Combine(directory, Path.GetFileName(_settingsFilePath) + ".tmp." + Guid.NewGuid().ToString("N"));
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, snapshot, TauSettingsJsonContext.Default.TauSettingsSnapshot);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporaryPath, _settingsFilePath!, overwrite: true);
                Volatile.Write(ref _lastStorageError, null);
                return true;
            }
            catch (Exception error) when (IsStorageError(error))
            {
                Volatile.Write(ref _lastStorageError, error);
                return false;
            }
            finally
            {
                if (temporaryPath != null)
                {
                    try { File.Delete(temporaryPath); }
                    catch (Exception error) when (IsStorageError(error)) { }
                }
            }
        }

        private static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException or SecurityException;

        /// <summary>Only use when no production readers or writers are active.</summary>
        public static void ResetForTests()
        {
            lock (Sync)
            {
                Volatile.Write(ref _initialized, 0);
                Volatile.Write(ref _current, new TauSettingsSnapshot());
                Volatile.Write(ref _lastStorageError, null);
                _settingsFilePath = null;
            }
        }
    }
}
