// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using SQLitePCL;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Tau.Core;

#nullable enable

namespace Telegram.Tau.Database
{
    public sealed record TauSavedMessage(long ChatId, long MessageId, long SenderId = 0, int SenderKind = 0,
        long Date = 0, string? Text = null, string? EntitiesJson = null, string? ContentType = null,
        string? MediaMetadataJson = null, string? SavedMediaPath = null, long ReplyToMessageId = 0,
        bool IsDeleted = false, long? DeletedAt = null, long UpdatedAt = 0);

    public sealed record TauEditVersion(long Id, long ChatId, long MessageId, long Version, string? Text,
        string? EntitiesJson, string? ContentType, string? MediaMetadataJson, long EditedAt);

    /// <summary>FIFO, single-connection worker. All public calls complete after their operation commits.
    /// Settings are read on the worker, including for queries; clears are unconditional queue barriers.</summary>
    public sealed class RegramDatabase : IDisposable
    {
        private static readonly Lazy<bool> Initialized = new(() => { Batteries_V2.Init(); return true; },
            LazyThreadSafetyMode.ExecutionAndPublication);
        private readonly BlockingCollection<Action> _queue = new();
        private readonly object _lifetime = new();
        private readonly Thread _worker;
        private readonly Func<TauSettingsSnapshot> _settings;
        private readonly string? _sourceRoot;
        private sqlite3? _db;
        private bool _disposed;
        private long _captureEpoch;
        private bool _opened;
        private bool _deletedSavingWasAllowed = true;
        public const int MaxNonDeletedMessagesPerChat = 500;
        public const long MaxSavedMediaBytes = 16 * 1024 * 1024;
        public Exception? LastStorageError { get; private set; }
        private const string Columns = "chat_id,message_id,sender_id,sender_kind,date,text,entities_json,content_type,media_metadata_json,saved_media_path,reply_to_message_id,is_deleted,deleted_at,updated_at";

        public string DatabasePath { get; }
        public string SavedMediaDirectory { get; }
        public long CaptureEpoch => Interlocked.Read(ref _captureEpoch);
        public string JournalMode => Run(() => (string)Query("PRAGMA journal_mode")[0][0]!);

        public static string AccountKey(long userId, bool testDc)
        {
            // A slot/zero ID must never open the preceding login's database.
            if (userId <= 0) throw new ArgumentOutOfRangeException(nameof(userId));
            return (testDc ? "test_u" : "u") + userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string GetDatabaseFilePath(string rootDir, string accountKey)
        {
            if (string.IsNullOrEmpty(accountKey) || accountKey.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                throw new ArgumentException("Invalid account key", nameof(accountKey));
            return Path.Combine(Path.GetFullPath(rootDir), $"db_{accountKey}.sqlite");
        }

#if WINDOWS_UWP
        public RegramDatabase(string accountKey, string? mediaSourceRoot = null)
            : this(Path.Combine(Telegram.AppPaths.LocalPath, "Regram"), accountKey, null, mediaSourceRoot) { }
#endif

        public RegramDatabase(string rootDir, string accountKey, Func<TauSettingsSnapshot>? settings = null,
            string? mediaSourceRoot = null)
        {
            DatabasePath = GetDatabaseFilePath(rootDir, accountKey);
            rootDir = Path.GetFullPath(rootDir);
            Directory.CreateDirectory(rootDir);
            SavedMediaDirectory = Path.Combine(rootDir, "SavedMedia", accountKey);
            _sourceRoot = mediaSourceRoot == null ? null : Path.GetFullPath(mediaSourceRoot);
            _settings = settings ?? (() => TauSettings.Current);
            _worker = new Thread(() => { foreach (var action in _queue.GetConsumingEnumerable()) action(); })
                { IsBackground = true, Name = "Regram SQLite " + accountKey };
            _worker.Start();
            try { Run(() => { Open(); return 0; }); }
            catch { Dispose(); throw; }
            if (settings == null) TauSettings.Changed += OnSettingsChanged;
        }

        public static bool CanCapture(bool knownChat, bool secretChat, bool supportedContent,
            bool protectedContent = false, bool viewOnce = false) => knownChat && !secretChat
                && supportedContent && !protectedContent && !viewOnce;

        private bool SnapshotsAllowed()
        {
            var s = _settings();
            return s.DangerousFeaturesAllowed && (s.SaveDeletedMessages || s.SaveEditHistory);
        }
        private bool DeletesAllowed() { var s = _settings(); return s.DangerousFeaturesAllowed && s.SaveDeletedMessages; }
        private bool EditsAllowed() { var s = _settings(); return s.DangerousFeaturesAllowed && s.SaveEditHistory; }

        public void UpsertMessageSnapshot(TauSavedMessage snapshot, long? captureEpoch = null) => Run(() =>
        {
            if (!SnapshotsAllowed() || (captureEpoch.HasValue && captureEpoch != _captureEpoch)) return 0;
            var previous = Find(snapshot.ChatId, snapshot.MessageId);
            if (previous?.IsDeleted == true) return 0; // History/cache responses cannot resurrect a tombstone.
            var saved = previous != null && SameMedia(previous, snapshot) ? previous.SavedMediaPath : null;
            try
            {
                Transaction(() => Replace(snapshot with { SavedMediaPath = saved, IsDeleted = false, DeletedAt = null }));
            }
            catch { if (saved != previous?.SavedMediaPath) DeleteOwnedMedia(saved); throw; }
            if (previous?.SavedMediaPath != saved) DeleteOwnedMedia(previous?.SavedMediaPath);
            DeleteWhere("chat_id=? AND is_deleted=0 AND message_id NOT IN " +
                "(SELECT message_id FROM messages WHERE chat_id=? AND is_deleted=0 ORDER BY date DESC,message_id DESC LIMIT ?)",
                new[] { new object?[] { snapshot.ChatId, snapshot.ChatId, MaxNonDeletedMessagesPerChat } });
            return 0;
        });

        public void RecordEditAndReplace(TauSavedMessage content, long editedAtUnix) => Run(() =>
        {
            if (!SnapshotsAllowed()) return 0;
            var previous = Find(content.ChatId, content.MessageId);
            // A content-only update cannot establish sender, date or protection/view-once eligibility.
            if (previous == null || previous.IsDeleted) return 0;
            var same = SameContent(previous, content);
            string? saved = SameMedia(previous, content) ? previous.SavedMediaPath : null;
            try
            {
                Transaction(() =>
                {
                    if (!same && EditsAllowed())
                    {
                        Execute("INSERT INTO message_edits(chat_id,message_id,version,text,entities_json,content_type,media_metadata_json,edited_at) " +
                            "SELECT ?,?,COALESCE(MAX(version),0)+1,?,?,?,?,? FROM message_edits WHERE chat_id=? AND message_id=?",
                            previous.ChatId, previous.MessageId, previous.Text, previous.EntitiesJson, previous.ContentType,
                            previous.MediaMetadataJson, editedAtUnix, previous.ChatId, previous.MessageId);
                        Execute("DELETE FROM message_edits WHERE chat_id=? AND message_id=? AND id NOT IN " +
                            "(SELECT id FROM message_edits WHERE chat_id=? AND message_id=? ORDER BY version DESC LIMIT 50)",
                            previous.ChatId, previous.MessageId, previous.ChatId, previous.MessageId);
                    }
                    Replace(previous with { Text = content.Text, EntitiesJson = content.EntitiesJson, ContentType = content.ContentType,
                        MediaMetadataJson = content.MediaMetadataJson, SavedMediaPath = saved, UpdatedAt = editedAtUnix });
                });
            }
            catch { if (saved != previous.SavedMediaPath) DeleteOwnedMedia(saved); throw; }
            if (previous.SavedMediaPath != saved) DeleteOwnedMedia(previous.SavedMediaPath);
            return 0;
        });

        public void MarkMessagesDeleted(long chatId, IReadOnlyList<long> messageIds, long deletedAtUnix,
            Func<string, string?>? mediaCopyFunc = null) => Run(() =>
        {
            if (!DeletesAllowed()) return 0;
            var copies = new List<string>();
            try
            {
                var prepared = new List<(long Id, string? Saved)>();
                foreach (var id in messageIds.Distinct())
                {
                    var message = Find(chatId, id);
                    if (message == null || message.IsDeleted) continue;
                    var saved = message.SavedMediaPath;
                    if (saved != null && (!IsOwnedMedia(saved) || !File.Exists(saved))) saved = null;
                    // Copy bounded media on the worker BEFORE opening the SQLite transaction.
                    if (saved == null && mediaCopyFunc != null && message.MediaMetadataJson != null)
                    {
                        try { saved = mediaCopyFunc(message.MediaMetadataJson); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        if (saved != null && (!IsOwnedMedia(saved) || !File.Exists(saved))) saved = null;
                        if (saved != null) copies.Add(saved);
                    }
                    prepared.Add((id, saved));
                }
                if (!DeletesAllowed())
                {
                    foreach (var path in copies) DeleteOwnedMedia(path);
                    // This batch already observed a deletion. A mid-copy opt-out must not leave
                    // its content as live snapshots that could later be retained again.
                    DeleteWhere("chat_id=? AND message_id=?", prepared.Select(m => new object?[] { chatId, m.Id }));
                    return 0;
                }
                Transaction(() =>
                {
                    foreach (var (id, saved) in prepared)
                        Execute("UPDATE messages SET is_deleted=1,deleted_at=?,saved_media_path=? WHERE chat_id=? AND message_id=?",
                            deletedAtUnix, saved, chatId, id);
                });
            }
            catch { foreach (var path in copies) DeleteOwnedMedia(path); throw; }
            return 0;
        });

        /// <summary>Cache eviction never consumes intent. Own deletion is erased even when recording is disabled.</summary>
        public void ApplyDeleteUpdate(long chatId, IReadOnlyList<long> messageIds, bool fromCache, bool isPermanent,
            PendingDeleteTracker tracker, long deletedAtUnix, Func<string, string?>? mediaCopyFunc = null, bool eligiblePeer = true)
        {
            if (fromCache || !isPermanent) return;
            ApplyDeleteDecisions(chatId, messageIds.Select(id => tracker.CaptureDecision(chatId, id)).ToArray(),
                deletedAtUnix, mediaCopyFunc, eligiblePeer);
        }

        public void ApplyDeleteDecisions(long chatId, IReadOnlyList<PendingDeleteTracker.DeleteDecision> decisions,
            long deletedAtUnix, Func<string, string?>? mediaCopyFunc = null, bool eligiblePeer = true) => Run(() =>
        {
            var own = new List<long>();
            var peer = new List<long>();
            foreach (var decision in decisions) (decision.IsOwn ? own : peer).Add(decision.MessageId);
            if (own.Count != 0) Interlocked.Increment(ref _captureEpoch);
            DeleteWhere("chat_id=? AND message_id=?", own.Select(id => new object?[] { chatId, id }));
            if (eligiblePeer) MarkMessagesDeleted(chatId, peer, deletedAtUnix, mediaCopyFunc);
            return 0;
        });

        public void HardDeleteMessages(long chatId, IReadOnlyList<long> messageIds) => Run(() =>
        { Interlocked.Increment(ref _captureEpoch); DeleteWhere("chat_id=? AND message_id=?", messageIds.Select(id => new object?[] { chatId, id })); return 0; });
        public void HardDeleteChatHistory(long chatId, long maxMessageId = long.MaxValue) => Run(() =>
        { Interlocked.Increment(ref _captureEpoch); DeleteWhere("chat_id=? AND message_id<=?", new[] { new object?[] { chatId, maxMessageId } }); return 0; });
        public void ClearDeletedMessages(long chatId) => Run(() =>
        { Interlocked.Increment(ref _captureEpoch); DeleteWhere("chat_id=? AND is_deleted=1", new[] { new object?[] { chatId } }); return 0; });
        public void ClearAllDeletedMessages() => Run(() =>
        { PurgeDeletedData(); return 0; });

        public void PurgeAllData() => Run(() =>
        {
            Interlocked.Increment(ref _captureEpoch);
            DeleteWhere("1=1", new[] { Array.Empty<object?>() });
            PurgeOwnedMedia();
            return 0;
        });

        private void PurgeDeletedData()
        {
            Interlocked.Increment(ref _captureEpoch);
            DeleteWhere("is_deleted=1", new[] { Array.Empty<object?>() });
            Execute("UPDATE messages SET saved_media_path=NULL");
            PurgeOwnedMedia();
        }

        private void PurgeOwnedMedia()
        {
            if (!Directory.Exists(SavedMediaDirectory)) return;
            foreach (var path in Directory.EnumerateFiles(SavedMediaDirectory)) DeleteOwnedMedia(path);
        }

        private void SynchronizeSettings()
        {
            if (!_opened) return;
            var allowed = DeletesAllowed();
            if (!allowed && _deletedSavingWasAllowed) PurgeDeletedData();
            _deletedSavingWasAllowed = allowed;
        }

        private void OnSettingsChanged(TauSettingsSnapshot settings)
        {
            // Notification only enqueues work; settings/UI and Ghost never wait for SQLite or media I/O.
            lock (_lifetime)
            {
                if (_disposed) return;
                _queue.Add(() =>
                {
                    try
                    {
                        if (!settings.SaveDeletedMessages) PurgeDeletedData();
                        SynchronizeSettings();
                    }
                    catch (Exception error) { LastStorageError = error; }
                });
            }
        }

        public IReadOnlyList<TauSavedMessage> GetDeletedMessages(long chatId, int limit = 200, long? beforeMessageId = null) => Run(() =>
            DeletesAllowed() ? Query($"SELECT {Columns} FROM messages WHERE chat_id=? AND is_deleted=1 AND (? IS NULL OR message_id<?) ORDER BY message_id DESC LIMIT ?",
                chatId, beforeMessageId, beforeMessageId, Math.Clamp(limit, 1, 2000)).Select(ReadMessage).ToArray() : Array.Empty<TauSavedMessage>());
        public IReadOnlyList<TauEditVersion> GetEditHistory(long chatId, long messageId) => Run(() =>
            EditsAllowed() ? Query("SELECT id,chat_id,message_id,version,text,entities_json,content_type,media_metadata_json,edited_at FROM message_edits " +
                "WHERE chat_id=? AND message_id=? ORDER BY version", chatId, messageId)
                .Select(r => new TauEditVersion(L(r[0]), L(r[1]), L(r[2]), L(r[3]), S(r[4]), S(r[5]), S(r[6]), S(r[7]), L(r[8]))).ToArray()
                : Array.Empty<TauEditVersion>());

        public long GetLastMessageId(long chatId) => Run(() => L(Query("SELECT COALESCE(MAX(message_id),0) FROM messages WHERE chat_id=?", chatId)[0][0]));

        public void EnforceRetentionLimit(int maxMessagesPerChat) => Run(() =>
        {
            if (maxMessagesPerChat < 0) throw new ArgumentOutOfRangeException(nameof(maxMessagesPerChat));
            foreach (var chat in Query("SELECT DISTINCT chat_id FROM messages"))
                DeleteWhere("chat_id=? AND message_id NOT IN (SELECT message_id FROM messages WHERE chat_id=? ORDER BY date DESC,message_id DESC LIMIT ?)",
                    new[] { new object?[] { chat[0], chat[0], maxMessagesPerChat } });
            return 0;
        });

        public string? CopyCompletedMedia(string sourcePath)
        {
            // Also used on the worker. Direct callers must serialize lifecycle through Run.
            if (Thread.CurrentThread != _worker) return Run(() => CopyCompletedMedia(sourcePath));
            if (!DeletesAllowed() || _sourceRoot == null) return null;
            string? temp = null;
            try
            {
                var source = Path.GetFullPath(sourcePath);
                if (!ContainedFile(_sourceRoot, source) || !File.Exists(source)) return null;
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length > MaxSavedMediaBytes) return null;
                Directory.CreateDirectory(SavedMediaDirectory);
                var destination = Path.Combine(SavedMediaDirectory, Guid.NewGuid().ToString("N") + ".media");
                if (!IsOwnedMedia(destination)) return null;
                temp = destination + ".tmp";
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    long copied = 0;
                    int count;
                    while ((count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, MaxSavedMediaBytes - copied + 1))) != 0)
                    {
                        copied += count;
                        if (copied > MaxSavedMediaBytes) return null;
                        output.Write(buffer, 0, count);
                    }
                    output.Flush(true);
                }
                File.Move(temp, destination); // Same-directory atomic rename; never overwrite another message.
                return destination;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
            finally { if (temp != null) TryDelete(temp); }
        }

        private bool IsOwnedMedia(string path)
        {
            try { return ContainedFile(SavedMediaDirectory, Path.GetFullPath(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        }
        private static bool ContainedFile(string root, string path)
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            // Reject junctions/symlinks in every existing component, including the account/root directories.
            for (var current = path; current != null; current = Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        private void DeleteOwnedMedia(string? path) { if (path != null && IsOwnedMedia(path)) TryDelete(path); }
        private static void TryDelete(string path)
        { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        private void DeleteWhere(string predicate, IEnumerable<object?[]> arguments)
        {
            var paths = new List<string>();
            Transaction(() =>
            {
                foreach (var args in arguments)
                {
                    paths.AddRange(Query("SELECT saved_media_path FROM messages WHERE " + predicate, args).Select(r => S(r[0])).OfType<string>());
                    Execute("DELETE FROM message_edits WHERE (chat_id,message_id) IN (SELECT chat_id,message_id FROM messages WHERE " + predicate + ")", args);
                    Execute("DELETE FROM messages WHERE " + predicate, args);
                }
            });
            foreach (var path in paths) DeleteOwnedMedia(path);
        }

        private TauSavedMessage? Find(long chatId, long messageId) => Query($"SELECT {Columns} FROM messages WHERE chat_id=? AND message_id=?", chatId, messageId)
            .Select(ReadMessage).FirstOrDefault();
        private static TauSavedMessage ReadMessage(object?[] r) => new(L(r[0]), L(r[1]), L(r[2]), (int)L(r[3]), L(r[4]), S(r[5]), S(r[6]),
            S(r[7]), S(r[8]), S(r[9]), L(r[10]), L(r[11]) != 0, r[12] == null ? null : L(r[12]), L(r[13]));
        private static long L(object? value) => (long)(value ?? 0L);
        private static string? S(object? value) => (string?)value;
        private void Replace(TauSavedMessage m) => Execute($"INSERT OR REPLACE INTO messages({Columns}) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
            m.ChatId, m.MessageId, m.SenderId, m.SenderKind, m.Date, m.Text, m.EntitiesJson, m.ContentType,
            m.MediaMetadataJson, m.SavedMediaPath, m.ReplyToMessageId, m.IsDeleted ? 1 : 0, m.DeletedAt, m.UpdatedAt);

        private static bool SameContent(TauSavedMessage a, TauSavedMessage b) => (a.Text ?? "") == (b.Text ?? "")
            && (a.ContentType ?? "") == (b.ContentType ?? "") && NormalizeEntities(a.EntitiesJson) == NormalizeEntities(b.EntitiesJson)
            && SameMedia(a, b);
        private static bool SameMedia(TauSavedMessage a, TauSavedMessage b) => NormalizeMedia(a.MediaMetadataJson) == NormalizeMedia(b.MediaMetadataJson);
        private static string NormalizeEntities(string? json)
        {
            var entities = string.IsNullOrWhiteSpace(json) ? Array.Empty<TauTextEntity>()
                : JsonSerializer.Deserialize(json, RegramDatabaseJsonContext.Default.TauTextEntityArray) ?? Array.Empty<TauTextEntity>();
            return JsonSerializer.Serialize(entities.OrderBy(x => x.Offset).ThenBy(x => x.Length).ThenBy(x => x.Kind, StringComparer.Ordinal)
                .ThenBy(x => x.Value, StringComparer.Ordinal).ToArray(), RegramDatabaseJsonContext.Default.TauTextEntityArray);
        }
        private static string NormalizeMedia(string? json)
        {
            var media = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize(json, RegramDatabaseJsonContext.Default.TauMediaMetadata);
            return media == null ? "" : JsonSerializer.Serialize(media with { FileId = 0, CompletedLocalPath = null }, RegramDatabaseJsonContext.Default.TauMediaMetadata);
        }

        private void Open()
        {
            _ = Initialized.Value;
            Check(raw.sqlite3_open(DatabasePath, out _db));
            Execute("PRAGMA busy_timeout=5000");
            if (!string.Equals(S(Query("PRAGMA journal_mode=WAL")[0][0]), "wal", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Regram SQLite WAL mode could not be enabled");
            var version = L(Query("PRAGMA user_version")[0][0]);
            if (version > 1) throw new IOException("Unsupported Regram database schema");
            Transaction(() =>
            {
                Execute("CREATE TABLE IF NOT EXISTS messages(chat_id INTEGER,message_id INTEGER,sender_id INTEGER,sender_kind INTEGER,date INTEGER,text TEXT,entities_json TEXT,content_type TEXT,media_metadata_json TEXT,saved_media_path TEXT,reply_to_message_id INTEGER,is_deleted INTEGER NOT NULL DEFAULT 0,deleted_at INTEGER,updated_at INTEGER,PRIMARY KEY(chat_id,message_id))");
                Execute("CREATE INDEX IF NOT EXISTS messages_deleted ON messages(chat_id,is_deleted,date)");
                Execute("CREATE TABLE IF NOT EXISTS message_edits(id INTEGER PRIMARY KEY AUTOINCREMENT,chat_id INTEGER NOT NULL,message_id INTEGER NOT NULL,version INTEGER NOT NULL,text TEXT,entities_json TEXT,content_type TEXT,media_metadata_json TEXT,edited_at INTEGER NOT NULL)");
                Execute("CREATE INDEX IF NOT EXISTS message_edits_versions ON message_edits(chat_id,message_id,version)");
                Execute("PRAGMA user_version=1");
            });
            _opened = true;
            SynchronizeSettings();
        }

        private void Transaction(Action action)
        {
            Execute("BEGIN IMMEDIATE");
            try { action(); Execute("COMMIT"); }
            catch (Exception error)
            {
                try { Execute("ROLLBACK"); }
                catch (Exception rollback) { throw new AggregateException(error, rollback); }
                throw;
            }
        }
        private void Execute(string sql, params object?[] args) => Query(sql, args);
        private List<object?[]> Query(string sql, params object?[] args)
        {
            sqlite3_stmt? statement = null;
            try
            {
                Check(raw.sqlite3_prepare_v2(_db, sql, out statement));
                for (var i = 0; i < args.Length; i++)
                    Check(args[i] switch
                    {
                        null => raw.sqlite3_bind_null(statement, i + 1),
                        string s => raw.sqlite3_bind_text(statement, i + 1, s),
                        long l => raw.sqlite3_bind_int64(statement, i + 1, l),
                        int n => raw.sqlite3_bind_int(statement, i + 1, n),
                        _ => throw new ArgumentException("Unsupported SQLite parameter")
                    });
                var rows = new List<object?[]>();
                int result;
                while ((result = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
                {
                    var row = new object?[raw.sqlite3_column_count(statement)];
                    for (var i = 0; i < row.Length; i++) row[i] = raw.sqlite3_column_type(statement, i) switch
                    {
                        raw.SQLITE_NULL => null,
                        raw.SQLITE_INTEGER => raw.sqlite3_column_int64(statement, i),
                        raw.SQLITE_TEXT => raw.sqlite3_column_text(statement, i).utf8_to_string(),
                        _ => throw new IOException("Unsupported SQLite column type")
                    };
                    rows.Add(row);
                }
                if (result != raw.SQLITE_DONE) Check(result);
                return rows;
            }
            finally { if (statement != null) Check(raw.sqlite3_finalize(statement)); }
        }
        private void Check(int result)
        {
            if (result != raw.SQLITE_OK) throw new IOException($"SQLite error {result}: {(_db == null ? "opening" : raw.sqlite3_errmsg(_db).utf8_to_string())}");
        }

        private T Run<T>(Func<T> operation)
        {
            if (Thread.CurrentThread == _worker) return operation();
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lifetime)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _queue.Add(() => { try { SynchronizeSettings(); completion.SetResult(operation()); } catch (Exception error) { completion.SetException(error); } });
            }
            return completion.Task.GetAwaiter().GetResult();
        }
        public void Dispose()
        {
            if (Thread.CurrentThread == _worker) throw new InvalidOperationException("Cannot dispose the database from its worker callback");
            Task close;
            lock (_lifetime)
            {
                if (_disposed) return;
                _disposed = true;
                TauSettings.Changed -= OnSettingsChanged;
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                close = completion.Task;
                _queue.Add(() =>
                {
                    try { if (_db != null) { Check(raw.sqlite3_close(_db)); _db = null; } completion.SetResult(); }
                    catch (Exception error) { completion.SetException(error); }
                });
                _queue.CompleteAdding();
            }
            try { close.GetAwaiter().GetResult(); }
            finally { _worker.Join(); _queue.Dispose(); }
        }
    }
}
