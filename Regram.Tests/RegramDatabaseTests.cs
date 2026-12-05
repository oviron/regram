using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Tau.Database;
using Telegram.Td.Api;
using Xunit;
using IOFile = System.IO.File;

namespace Regram.Tests
{
    [Collection("Tau settings")]
    public sealed class RegramDatabaseTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "Regram-db-tests-" + Guid.NewGuid().ToString("N"));
        private TauSettingsSnapshot _settings = Enabled;
        private readonly List<IDisposable> _stores = new();
        private static TauSettingsSnapshot Enabled => new()
        {
            Consent = new(TauSettings.CurrentConsentVersion, ConsentDecision.Enabled, DateTimeOffset.UtcNow),
            SaveDeletedMessagesRaw = true, SaveEditHistoryRaw = true
        };
        private string Cache => Path.Combine(_root, "0");
        public RegramDatabaseTests()
        {
            Directory.CreateDirectory(Cache);
            TauSettings.ResetForTests();
            TauSettings.Initialize(Path.Combine(_root, "settings.json"));
            TauSettings.TryUpdate(_ => Enabled);
        }
        public void Dispose()
        {
            foreach (var store in _stores.AsEnumerable().Reverse()) store.Dispose();
            TauSettings.ResetForTests();
            Directory.Delete(_root, true);
        }
        private RegramDatabase Open(string key = "u1")
        {
            var db = new RegramDatabase(Path.Combine(_root, "Regram"), key, () => Volatile.Read(ref _settings), Cache);
            _stores.Add(db);
            return db;
        }
        private static TauSavedMessage Snapshot(long id = 1, long chat = 10, string text = "v0") =>
            new(chat, id, SenderId: 99, SenderKind: 2, Date: id, Text: text, ContentType: "MessageText");
        private static void Delete(RegramDatabase db, long id = 1, long chat = 10) =>
            db.MarkMessagesDeleted(chat, new[] { id }, 12345);
        private string Media(string name = "video.mp4")
        { var path = Path.Combine(Cache, name); IOFile.WriteAllText(path, "complete bytes"); return path; }
        private ClientService Client()
        { var client = new ClientService(_root); _stores.Add(client); return client; }
        private static Message Message(long id = 1, long chat = 10, MessageContent content = null) => new()
        {
            Id = id, ChatId = chat, SenderId = new MessageSenderUser { UserId = 7 }, CanBeSaved = true,
            Content = content ?? new MessageText { Text = new() { Text = "hello" } }
        };

        [Fact]
        public void DiskWalAndReopenPreserveSnapshotsEditsAndDeletionTime()
        {
            var db = Open();
            Assert.Equal("wal", db.JournalMode);
            db.UpsertMessageSnapshot(Snapshot());
            db.RecordEditAndReplace(Snapshot(text: "v1"), 100);
            Delete(db);
            db.Dispose();
            var reopened = Open();
            Assert.Equal("wal", reopened.JournalMode);
            var saved = Assert.Single(reopened.GetDeletedMessages(10));
            Assert.Equal("v1", saved.Text);
            Assert.Equal(12345L, saved.DeletedAt);
            Assert.Equal(99, saved.SenderId);
            Assert.Equal(2, saved.SenderKind);
            Assert.Equal("v0", Assert.Single(reopened.GetEditHistory(10, 1)).Text);
        }

        [Fact]
        public void FiftyOneEditsPruneOldestAndKeepMonotonicVersions()
        {
            var db = Open(); db.UpsertMessageSnapshot(Snapshot());
            for (var i = 1; i <= 51; i++) db.RecordEditAndReplace(Snapshot(text: "v" + i), i);
            var versions = db.GetEditHistory(10, 1);
            Assert.Equal(50, versions.Count);
            Assert.Equal("v1", versions[0].Text);
            Assert.Equal(2, versions[0].Version);
            Assert.Equal("v50", versions[^1].Text);
            Assert.Equal(51, versions[^1].Version);
        }

        [Fact]
        public void NormalizedEntityOrderAndMediaProgressDoNotCreateDuplicateVersions()
        {
            var db = Open();
            var media = new TauMediaMetadata("document", "stable", "file", 12, 1, "old path");
            var old = Snapshot() with { EntitiesJson = "[{\"Offset\":0,\"Length\":1,\"Kind\":\"bold\"},{\"Offset\":2,\"Length\":1,\"Kind\":\"italic\"}]",
                MediaMetadataJson = JsonSerializer.Serialize(media, RegramDatabaseJsonContext.Default.TauMediaMetadata) };
            db.UpsertMessageSnapshot(old);
            db.RecordEditAndReplace(old with { EntitiesJson = "[ {\"Kind\":\"italic\",\"Length\":1,\"Offset\":2}, {\"Length\":1,\"Offset\":0,\"Kind\":\"bold\"} ]",
                MediaMetadataJson = JsonSerializer.Serialize(media with { FileId = 2, CompletedLocalPath = "new path" }, RegramDatabaseJsonContext.Default.TauMediaMetadata) }, 123);
            Assert.Empty(db.GetEditHistory(10, 1));
            db.RecordEditAndReplace(old with { Text = "changed" }, 124);
            db.RecordEditAndReplace(old with { Text = "changed" }, 125);
            Assert.Single(db.GetEditHistory(10, 1));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, false)]
        public void EvictionAndNonPermanentUpdatesNeitherMarkNorConsume(bool cache, bool permanent)
        {
            var db = Open(); var tracker = new PendingDeleteTracker();
            db.UpsertMessageSnapshot(Snapshot()); tracker.RegisterMessages(10, new[] { 1L });
            db.ApplyDeleteUpdate(10, new[] { 1L }, cache, permanent, tracker, 50);
            Assert.Empty(db.GetDeletedMessages(10)); Assert.Equal(1, tracker.Count);
            db.ApplyDeleteUpdate(10, new[] { 1L }, false, true, tracker, 51);
            Assert.Equal(0, db.GetLastMessageId(10)); Assert.Equal(0, tracker.Count);
        }

        [Fact]
        public void PeerDeletionRetainsAndSelfDeletionErasesSnapshotEditsAndMedia()
        {
            var db = Open(); var tracker = new PendingDeleteTracker(); var source = Media();
            db.UpsertMessageSnapshot(Snapshot() with { MediaMetadataJson = "{}" });
            db.RecordEditAndReplace(Snapshot(text: "changed") with { MediaMetadataJson = "{}" }, 1);
            tracker.RegisterMessages(11, new[] { 1L }); // Same message ID in another chat is not own intent.
            db.ApplyDeleteUpdate(10, new[] { 1L }, false, true, tracker, 777, _ => db.CopyCompletedMedia(source));
            var saved = Assert.Single(db.GetDeletedMessages(10));
            Assert.True(saved.IsDeleted); Assert.Equal(777L, saved.DeletedAt); Assert.True(IOFile.Exists(saved.SavedMediaPath));
            tracker.RegisterMessages(10, new[] { 1L });
            db.ApplyDeleteUpdate(10, new[] { 1L }, false, true, tracker, 778);
            Assert.Empty(db.GetDeletedMessages(10)); Assert.Empty(db.GetEditHistory(10, 1));
            Assert.False(IOFile.Exists(saved.SavedMediaPath)); Assert.True(IOFile.Exists(source));
        }

        [Fact]
        public void ChatHistoryIntentCoversMultipleUpdatesOnlyUpToWatermark()
        {
            var tracker = new PendingDeleteTracker();
            tracker.RegisterChatHistory(10, 100);
            Assert.True(tracker.Consume(10, 1)); Assert.True(tracker.Consume(10, 100));
            Assert.False(tracker.Consume(10, 101)); Assert.False(tracker.Consume(11, 1));
            var db = Open();
            foreach (var id in new[] { 1L, 100L, 101L }) db.UpsertMessageSnapshot(Snapshot(id));
            db.ApplyDeleteUpdate(10, new[] { 1L, 100L, 101L }, false, true, tracker, 2);
            Assert.Equal(101, Assert.Single(db.GetDeletedMessages(10)).MessageId);
        }

        [Fact]
        public void PendingTrackerSupportsTtlFailureOverlapsAndBounds()
        {
            long now = 0;
            var tracker = new PendingDeleteTracker(3, 30, () => now);
            var first = tracker.RegisterMessages(1, new[] { 2L });
            tracker.RegisterMessages(1, new[] { 2L }); tracker.Cancel(first);
            Assert.True(tracker.Consume(1, 2)); Assert.False(tracker.Consume(1, 2));
            tracker.RegisterChatHistory(1, 10); now = 30; Assert.False(tracker.Consume(1, 5));
            tracker.RegisterMessages(1, new[] { 1L, 2L, 3L });
            Assert.Throws<InvalidOperationException>(() => tracker.RegisterMessages(1, new[] { 4L }));
            Assert.Equal(3, tracker.Count); tracker.Clear(); Assert.Equal(0, tracker.Count);
        }

        [Fact]
        public void PendingTrackerIsThreadSafeAndExact()
        {
            var tracker = new PendingDeleteTracker();
            Parallel.For(0, 1000, i => tracker.RegisterMessages(i % 2, new[] { (long)i }));
            Parallel.For(0, 1000, i => Assert.True(tracker.Consume(i % 2, i)));
            Assert.Equal(0, tracker.Count);
        }

        [Theory]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, false)]
        public void EffectiveFlagsGateRecordingAndExposureButClearStillWorks(bool consent, bool deleted, bool edits)
        {
            var db = Open(); db.UpsertMessageSnapshot(Snapshot());
            db.RecordEditAndReplace(Snapshot(text: "changed"), 1); Delete(db);
            _settings = Enabled with { Consent = consent ? Enabled.Consent : null, SaveDeletedMessagesRaw = deleted, SaveEditHistoryRaw = edits };
            Assert.Equal(consent && deleted ? 1 : 0, db.GetDeletedMessages(10).Count);
            Assert.Equal(consent && deleted && edits ? 1 : 0, db.GetEditHistory(10, 1).Count);
            db.ClearDeletedMessages(10);
            _settings = Enabled;
            Assert.Empty(db.GetDeletedMessages(10)); Assert.Empty(db.GetEditHistory(10, 1));
            _settings = new() { SaveDeletedMessagesRaw = true, SaveEditHistoryRaw = true };
            db.UpsertMessageSnapshot(Snapshot(2));
            _settings = Enabled;
            Assert.Equal(0, db.GetLastMessageId(10));
        }

        [Fact]
        public void EachFeatureRecordsOnlyItsOwnArtifacts()
        {
            var db = Open();
            _settings = Enabled with { SaveDeletedMessagesRaw = false };
            db.UpsertMessageSnapshot(Snapshot()); db.RecordEditAndReplace(Snapshot(text: "edit"), 2); Delete(db);
            Assert.Single(db.GetEditHistory(10, 1));
            _settings = Enabled; Assert.Empty(db.GetDeletedMessages(10));
            _settings = Enabled with { SaveEditHistoryRaw = false };
            db.UpsertMessageSnapshot(Snapshot(2)); db.RecordEditAndReplace(Snapshot(2, text: "edit"), 3); Delete(db, 2);
            _settings = Enabled;
            Assert.Empty(db.GetEditHistory(10, 2)); Assert.Single(db.GetDeletedMessages(10));
        }

        [Fact]
        public void ClearBarrierRejectsPreviouslyDispatchedHistoryResponse()
        {
            var db = Open(); var epoch = db.CaptureEpoch;
            db.UpsertMessageSnapshot(Snapshot()); Delete(db);
            _settings = new(); db.ClearAllDeletedMessages(); _settings = Enabled;
            db.UpsertMessageSnapshot(Snapshot(), captureEpoch: epoch); Delete(db);
            Assert.Empty(db.GetDeletedMessages(10));
        }

        [Fact]
        public async Task QueuedOperationsRecheckFlagsAndClearCannotBeOvertaken()
        {
            var db = Open(); db.UpsertMessageSnapshot(Snapshot() with { MediaMetadataJson = "{}" });
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var blocking = Task.Run(() => db.MarkMessagesDeleted(10, new[] { 1L }, 1, _ => { entered.Set(); release.Wait(); return null; }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var queued = Task.Run(() => db.UpsertMessageSnapshot(Snapshot(2)));
            _settings = new(); release.Set(); await Task.WhenAll(blocking, queued);
            db.ClearAllDeletedMessages(); _settings = Enabled;
            Assert.Equal(0, db.GetLastMessageId(10)); Assert.Empty(db.GetDeletedMessages(10));
        }

        [Fact]
        public void SavedMediaCopyIsAtomicContainedAndMissingSafe()
        {
            var db = Open(); var source = Media();
            var saved = db.CopyCompletedMedia(source);
            Assert.NotNull(saved); Assert.Equal("complete bytes", IOFile.ReadAllText(saved));
            Assert.StartsWith(db.SavedMediaDirectory + Path.DirectorySeparatorChar, saved);
            Assert.Empty(Directory.GetFiles(db.SavedMediaDirectory, "*.tmp"));
            var outside = Path.Combine(_root, "outside"); IOFile.WriteAllText(outside, "private");
            Assert.Null(db.CopyCompletedMedia(Path.Combine(Cache, "..", "outside")));
            Assert.Null(db.CopyCompletedMedia(Path.Combine(Cache, "missing")));
            using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Null(db.CopyCompletedMedia(source));
            db.UpsertMessageSnapshot(Snapshot()); Delete(db);
            Assert.Null(Assert.Single(db.GetDeletedMessages(10)).SavedMediaPath);
        }

        [Fact]
        public void ExternalMediaCallbackAndForgedSnapshotCannotClaimOtherAccountsFiles()
        {
            var a = Open(); var b = Open("u2"); var other = b.CopyCompletedMedia(Media());
            a.UpsertMessageSnapshot(Snapshot() with { SavedMediaPath = other, MediaMetadataJson = "{}" });
            a.MarkMessagesDeleted(10, new[] { 1L }, 2, _ => other);
            Assert.Null(Assert.Single(a.GetDeletedMessages(10)).SavedMediaPath);
            a.HardDeleteMessages(10, new[] { 1L }); Assert.True(IOFile.Exists(other));
        }

        [Fact]
        public void CaptionEditAndReplacementDoNotCopyMediaUntilPeerDeletion()
        {
            var db = Open(); var source = Media();
            var media = new TauMediaMetadata("document", "original", "file", 12);
            var snapshot = Snapshot() with { MediaMetadataJson = JsonSerializer.Serialize(media, RegramDatabaseJsonContext.Default.TauMediaMetadata) };
            db.UpsertMessageSnapshot(snapshot);
            db.RecordEditAndReplace(snapshot with { Text = "new caption" }, 2);
            Assert.False(Directory.Exists(db.SavedMediaDirectory));
            db.UpsertMessageSnapshot(snapshot with { MediaMetadataJson = JsonSerializer.Serialize(media with { RemoteId = "replacement" }, RegramDatabaseJsonContext.Default.TauMediaMetadata) });
            db.MarkMessagesDeleted(10, new[] { 1L }, 3, _ => db.CopyCompletedMedia(source));
            Assert.NotNull(Assert.Single(db.GetDeletedMessages(10)).SavedMediaPath);
        }

        [Fact]
        public void SelfDeletionInvalidatesHistoryAlreadyInFlightEvenWhenRecordingDisabled()
        {
            var db = Open(); var tracker = new PendingDeleteTracker();
            db.UpsertMessageSnapshot(Snapshot()); var epoch = db.CaptureEpoch;
            _settings = new(); tracker.RegisterMessages(10, new[] { 1L });
            db.ApplyDeleteUpdate(10, new[] { 1L }, false, true, tracker, 1);
            _settings = Enabled; db.UpsertMessageSnapshot(Snapshot(), captureEpoch: epoch); Delete(db);
            Assert.Empty(db.GetDeletedMessages(10)); Assert.Equal(0, db.GetLastMessageId(10));
        }

        [Fact]
        public void AccountsAndTestDcHaveSeparateDurableDatabasesAndMedia()
        {
            var a = Open(RegramDatabase.AccountKey(7, false)); var b = Open(RegramDatabase.AccountKey(8, false));
            var test = Open(RegramDatabase.AccountKey(7, true));
            a.UpsertMessageSnapshot(Snapshot()); Delete(a);
            Assert.Single(a.GetDeletedMessages(10)); Assert.Empty(b.GetDeletedMessages(10)); Assert.Empty(test.GetDeletedMessages(10));
            Assert.NotEqual(a.DatabasePath, test.DatabasePath); Assert.NotEqual(a.SavedMediaDirectory, b.SavedMediaDirectory);
            Assert.Throws<ArgumentOutOfRangeException>(() => RegramDatabase.AccountKey(0, false));
            Assert.Throws<ArgumentException>(() => Open("../u7"));
        }

        [Fact]
        public void RetentionRemovesSnapshotsEditsAndMediaTogetherAndKeepsLatest()
        {
            var db = Open(); var source = Media();
            for (var id = 1; id <= 3; id++)
            {
                db.UpsertMessageSnapshot(Snapshot(id) with { MediaMetadataJson = "{}" });
                db.RecordEditAndReplace(Snapshot(id, text: "edit") with { MediaMetadataJson = "{}" }, 4);
                db.MarkMessagesDeleted(10, new[] { (long)id }, 5, _ => db.CopyCompletedMedia(source));
            }
            var oldMedia = db.GetDeletedMessages(10).Where(m => m.MessageId < 3).Select(m => m.SavedMediaPath).ToArray();
            db.EnforceRetentionLimit(1);
            Assert.Equal(3, Assert.Single(db.GetDeletedMessages(10)).MessageId); Assert.Empty(db.GetEditHistory(10, 1));
            Assert.All(oldMedia, path => Assert.False(IOFile.Exists(path)));
            Assert.Empty(db.GetDeletedMessages(10, beforeMessageId: 3));
            db.EnforceRetentionLimit(0); Assert.Empty(db.GetEditHistory(10, 3));
        }

        [Fact]
        public void InvalidEditRollsBackAndConnectionRemainsUsable()
        {
            var db = Open(); db.UpsertMessageSnapshot(Snapshot());
            Assert.Throws<JsonException>(() => db.RecordEditAndReplace(Snapshot() with { EntitiesJson = "broken" }, 1));
            db.RecordEditAndReplace(Snapshot(text: "valid"), 2);
            Assert.Equal("v0", Assert.Single(db.GetEditHistory(10, 1)).Text);
        }

        [Fact]
        public void FailedDeletionBatchRollsBackEarlierTombstonesAndCanRetry()
        {
            var db = Open();
            db.UpsertMessageSnapshot(Snapshot() with { MediaMetadataJson = "{}" });
            db.UpsertMessageSnapshot(Snapshot(2) with { MediaMetadataJson = "{}" });
            var calls = 0;
            Assert.Throws<InvalidOperationException>(() => db.MarkMessagesDeleted(10, new[] { 1L, 2L }, 1,
                _ => ++calls == 2 ? throw new InvalidOperationException("failed copy callback") : null));
            Assert.Empty(db.GetDeletedMessages(10));
            db.MarkMessagesDeleted(10, new[] { 1L, 2L }, 2);
            Assert.Equal(2, db.GetDeletedMessages(10).Count);
        }

        [Fact]
        public void AdapterCopiesLaterCompletedMediaOnlyAtPeerDeletion()
        {
            var client = Client(); var source = Media();
            var file = new TestMediaFile { Id = 5, Remote = new() { UniqueId = "remote" }, Local = new() { Path = source } };
            client.Incoming(new UpdateNewMessage { Message = Message(content: new MessageDocument { MediaFile = file }) });
            file.Local.IsDownloadingCompleted = true;
            client.Incoming(new UpdateFile { File = file });
            Assert.False(Directory.Exists(Path.Combine(_root, "Regram", "SavedMedia", "u7")));
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            var saved = Assert.Single(client.GetTauDeletedMessages(10));
            Assert.NotNull(saved.SavedMediaPath); Assert.Equal("complete bytes", IOFile.ReadAllText(saved.SavedMediaPath));
        }

        [Fact]
        public void AdapterDeleteTimeCopyChecksCurrentCompletedFileAndStableRemoteIdentity()
        {
            var client = Client(); var source = Media();
            var file = new TestMediaFile { Id = 5, Remote = new() { UniqueId = "original" }, Local = new() { Path = source } };
            client.Incoming(new UpdateNewMessage { Message = Message(content: new MessageDocument { MediaFile = file }) });
            file.Local.IsDownloadingCompleted = true; // Parser state may already be complete before the deletion update.
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            Assert.NotNull(Assert.Single(client.GetTauDeletedMessages(10)).SavedMediaPath);
            file.Local.IsDownloadingCompleted = false;
            client.Incoming(new UpdateNewMessage { Message = Message(2, content: new MessageDocument { MediaFile = file }) });
            file.Local.IsDownloadingCompleted = true; file.Remote.UniqueId = "different-file-same-id";
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 2L }, IsPermanent = true });
            Assert.Null(client.GetTauDeletedMessages(10).Single(m => m.MessageId == 2).SavedMediaPath);
        }

        [Fact]
        public void ConcurrentWritesAreSerializedAndDisposeDrains()
        {
            var db = Open();
            Parallel.For(1, 101, i => db.UpsertMessageSnapshot(Snapshot(i)));
            Parallel.For(1, 101, i => Delete(db, i));
            Assert.Equal(100, db.GetDeletedMessages(10).Count);
            db.Dispose(); Assert.Throws<ObjectDisposedException>(() => db.ClearAllDeletedMessages());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AdapterHistoryCutoffIncludesTdlibMessageWhoseSnapshotArrivesAfterArming(bool deleteUpdateBeforeResponse)
        {
            var client = Client();
            client.Incoming(new UpdateNewMessage { Message = Message() }); // dbMax = 1
            var inFlight = Message(2);
            client.CachedChat.LastMessage = inFlight; // TDLib knows X before sidecar UpdateNewMessage capture.
            client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
            client.Incoming(new UpdateNewMessage { Message = inFlight }); // Exact arm -> capture -> delete race.
            if (deleteUpdateBeforeResponse)
                client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L, 2L }, IsPermanent = true });
            client.Transport.Respond(new Ok());
            // Success must erase X even if TDLib never sends an individual delete update.
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L, 2L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10));
            // A genuinely later arrival lies beyond the frozen TDLib watermark.
            client.Incoming(new UpdateNewMessage { Message = Message(3) });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 3L }, IsPermanent = true });
            Assert.Equal(3, Assert.Single(client.GetTauDeletedMessages(10)).MessageId);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void HistoryFlightCoversIdsUnknownToBothDatabaseAndChatAtSend(bool newMessageDelivered)
        {
            var client = Client();
            client.Incoming(new UpdateNewMessage { Message = Message() });
            Assert.Equal(1, client.DatabaseForTests.GetLastMessageId(10));
            Assert.Null(client.CachedChat.LastMessage);
            client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
            // TDLib already knew 50 internally, but neither C# cache did when Send was called.
            if (newMessageDelivered) client.Incoming(new UpdateNewMessage { Message = Message(50) });
            else client.DatabaseForTests.UpsertMessageSnapshot(Snapshot(50));
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 50L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10));
            Assert.Equal(1, client.DatabaseForTests.GetLastMessageId(10));
            client.Transport.Respond(new Ok());
            // The delete update alone must also raise maxSeenDuringFlight for the Ok grace period.
            client.Incoming(new UpdateNewMessage { Message = Message(50) });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 50L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10));
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
            client.Incoming(new UpdateNewMessage { Message = Message(51) });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 51L }, IsPermanent = true });
            Assert.Equal(51, Assert.Single(client.GetTauDeletedMessages(10)).MessageId);
        }

        [Fact]
        public void FailedHistoryFlightCancelsInsteadOfBecomingGraceIntent()
        {
            var client = Client();
            client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
            client.Incoming(new UpdateNewMessage { Message = Message(50) });
            client.Transport.Respond(new Error(400, "failed history deletion"));
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 50L }, IsPermanent = true });
            Assert.Equal(50, Assert.Single(client.GetTauDeletedMessages(10)).MessageId);
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public void HistoryFlightObservesIgnoredDeleteUpdatesWithoutConsumingIntent(bool fromCache, bool permanent)
        {
            var client = Client();
            client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 70L }, FromCache = fromCache, IsPermanent = permanent });
            client.Transport.Respond(new Ok());
            client.Incoming(new UpdateNewMessage { Message = Message(70) });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 70L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10));
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
        }

        [Fact]
        public void HistoryFlightDoesNotExpireAndGraceHasAFrozenBoundAndExpiry()
        {
            long now = 0;
            var tracker = new PendingDeleteTracker(ttlMilliseconds: 30, clock: () => now);
            var token = tracker.RegisterChatHistoryInFlight(10);
            now = 100;
            Assert.True(tracker.Consume(10, 50));
            tracker.ObserveMessage(10, 60);
            var cutoff = tracker.CompleteChatHistory(token, 70);
            Assert.Equal(70, cutoff.Maximum);
            cutoff.ResolveDatabaseMaximum(80);
            Assert.True(tracker.Consume(10, 80));
            Assert.False(tracker.Consume(10, 81));
            now = 130;
            Assert.False(tracker.Consume(10, 80));
            var cancelled = tracker.RegisterChatHistoryInFlight(10);
            tracker.Cancel(cancelled);
            Assert.False(tracker.Consume(10, 1));
        }

        [Fact]
        public async Task HistoryOkResolvesPersistedDbMaximumBeforeQueuedGraceDeletesWithoutBlockingResponse()
        {
            var client = Client();
            client.DatabaseForTests.UpsertMessageSnapshot(Snapshot(90));
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            client.QueueDatabaseWork(() => { entered.Set(); release.Wait(); });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            try
            {
                await Task.Run(() =>
                {
                    client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
                    client.Transport.Respond(new Ok());
                    client.Incoming(new UpdateNewMessage { Message = Message(90) }); // Queued behind Ok, still inside grace.
                    client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 90L }, IsPermanent = true });
                    client.Incoming(new UpdateNewMessage { Message = Message(100) });
                    client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 100L }, IsPermanent = true });
                }).WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally { release.Set(); }
            Assert.Equal(100, Assert.Single(client.GetTauDeletedMessages(10)).MessageId);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DisabledCaptureAndCleanupNeverCreateMissingDatabaseOrSqliteWorker(bool declinedConsent)
        {
            TauSettings.TryUpdate(_ => declinedConsent ? new()
            {
                Consent = new(TauSettings.CurrentConsentVersion, ConsentDecision.Disabled, DateTimeOffset.UtcNow),
                SaveDeletedMessagesRaw = true, SaveEditHistoryRaw = true
            } : Enabled with { SaveDeletedMessagesRaw = false, SaveEditHistoryRaw = false });
            var client = Client();
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            client.QueueDatabaseWork(() => { entered.Set(); release.Wait(); });
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var calls = Task.Run(() =>
            {
                client.Incoming(new UpdateNewMessage { Message = Message() });
                client.Incoming(new UpdateMessageContent { ChatId = 10, MessageId = 1,
                    NewContent = new MessageText { Text = new() { Text = "edit" } } });
                client.Incoming(new UpdateMessageSendSucceeded { OldMessageId = -1, Message = Message(2) });
                client.Dispatch(new DeleteMessages { ChatId = 10, MessageIds = new[] { 1L } }, null);
                client.Transport.Respond(new Ok());
                client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
                client.Transport.Respond(new Ok());
                client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L, 2L }, IsPermanent = true });
                client.ClearTauDeletedMessages(10); client.ClearAllTauDeletedMessages();
            });
            try { await calls.WaitAsync(TimeSpan.FromSeconds(2)); }
            finally { release.Set(); await calls; }
            client.FlushDatabase();
            Assert.False(client.HasDatabaseForTests);
            Assert.False(IOFile.Exists(RegramDatabase.GetDatabaseFilePath(Path.Combine(_root, "Regram"), "u7")));
            Assert.False(Directory.Exists(Path.Combine(_root, "Regram")));
            Assert.Empty(client.GetTauDeletedMessages(10)); Assert.Empty(client.GetTauEditHistory(10, 1));
        }

        [Fact]
        public void DisabledCleanupCanEraseExistingClosedDatabaseWithoutCreatingAnotherAccountDatabase()
        {
            var db = Open("u7"); db.UpsertMessageSnapshot(Snapshot(90)); db.Dispose();
            TauSettings.TryUpdate(_ => new());
            var client = Client();
            client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
            client.Transport.Respond(new Ok());
            client.FlushDatabase();
            Assert.True(client.HasDatabaseForTests);
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
            client.Incoming(new UpdateOption { Name = "my_id", Value = new OptionValueInteger { Value = 8 } });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 90L }, IsPermanent = true });
            client.FlushDatabase();
            Assert.False(client.HasDatabaseForTests);
            Assert.False(IOFile.Exists(RegramDatabase.GetDatabaseFilePath(Path.Combine(_root, "Regram"), "u8")));
        }

        [Fact]
        public async Task StalledSqliteCannotBlockAnyCaptureSendOrCompletionAndDtosAreImmutable()
        {
            var client = Client(); var db = client.DatabaseForTests;
            db.UpsertMessageSnapshot(Snapshot() with { MediaMetadataJson = "{}" });
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var blocked = Task.Run(() => db.MarkMessagesDeleted(10, new[] { 1L }, 1,
                _ => { entered.Set(); release.Wait(); return null; }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var capture = Task.Run(() =>
            {
                var text = new FormattedText { Text = "captured" };
                var message = Message(20, content: new MessageText { Text = text });
                client.Incoming(new UpdateNewMessage { Message = message });
                message.Id = 999; text.Text = "mutated";
                client.Incoming(new UpdateMessageSendSucceeded { OldMessageId = -1, Message = Message(21) });
                client.Incoming(new UpdateMessageContent { ChatId = 10, MessageId = 21,
                    NewContent = new MessageText { Text = new() { Text = "edit" } } });
                var ids = new[] { 20L, 21L };
                client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = ids, IsPermanent = true });
                ids[0] = 999;
                var completions = 0;
                foreach (var request in new Function[] { new GetChatHistory { ChatId = 10 },
                    new DeleteMessages { ChatId = 11, MessageIds = new[] { 1L } }, new DeleteChatHistory { ChatId = 11 } })
                {
                    Assert.True(client.Dispatch(request, _ => completions++));
                    if (request is GetChatHistory)
                    {
                        var history = Message(22);
                        client.Transport.Respond(new Messages { MessagesValue = new[] { history } });
                        history.Content = new MessageText { Text = new() { Text = "mutated history" } };
                        client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 22L }, IsPermanent = true });
                    }
                    else client.Transport.Respond(new Ok());
                }
                Assert.Equal(3, completions);
            });
            try { await capture.WaitAsync(TimeSpan.FromSeconds(2)); }
            finally { release.Set(); await Task.WhenAll(blocked, capture); }
            var saved = client.GetTauDeletedMessages(10);
            Assert.Equal("captured", saved.Single(m => m.MessageId == 20).Text);
            Assert.Equal("edit", saved.Single(m => m.MessageId == 21).Text);
            Assert.Equal("hello", saved.Single(m => m.MessageId == 22).Text);
        }

        [Fact]
        public void MediaCopyHasSizeCapAndRunsOutsideSqliteTransaction()
        {
            var db = Open(); var source = Media();
            using (var large = new FileStream(Path.Combine(Cache, "large"), FileMode.Create))
                large.SetLength(RegramDatabase.MaxSavedMediaBytes + 1);
            Assert.Null(db.CopyCompletedMedia(Path.Combine(Cache, "large")));
            Assert.False(Directory.Exists(db.SavedMediaDirectory));
            db.UpsertMessageSnapshot(Snapshot() with { MediaMetadataJson = "{}" });
            db.MarkMessagesDeleted(10, new[] { 1L }, 1, _ =>
            {
                SQLitePCL.raw.sqlite3_open(db.DatabasePath, out var other);
                try
                {
                    Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_exec(other, "BEGIN IMMEDIATE"));
                    SQLitePCL.raw.sqlite3_exec(other, "ROLLBACK");
                }
                finally { SQLitePCL.raw.sqlite3_close(other); }
                return db.CopyCompletedMedia(source);
            });
            Assert.NotNull(Assert.Single(db.GetDeletedMessages(10)).SavedMediaPath);
        }

        [Fact]
        public void AdapterSkipsTemporarySnapshotsAndSendSuccessUsesRealIdForEditsAndDeletion()
        {
            var client = Client();
            var pending = Message(-1); pending.SendingState = new MessageSendingStatePending();
            var failed = Message(-2); failed.SendingState = new MessageSendingStateFailed();
            client.Incoming(new UpdateNewMessage { Message = pending });
            client.Incoming(new UpdateNewMessage { Message = failed });
            client.Dispatch(new GetChatHistory { ChatId = 10 }, null);
            client.Transport.Respond(new Messages { MessagesValue = new[] { pending, failed } });
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
            // Also clean up a temporary row left by an older client version.
            client.DatabaseForTests.UpsertMessageSnapshot(Snapshot(-1));
            client.DatabaseForTests.RecordEditAndReplace(Snapshot(-1, text: "legacy edit"), 1);
            client.Incoming(new UpdateMessageSendSucceeded { OldMessageId = -1, Message = Message(10) });
            Assert.Empty(client.DatabaseForTests.GetEditHistory(10, -1));
            client.Incoming(new UpdateMessageContent { ChatId = 10, MessageId = 10, NewContent = new MessageText { Text = new() { Text = "sent edit" } } });
            Assert.Equal("hello", Assert.Single(client.GetTauEditHistory(10, 10)).Text);
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 10L }, IsPermanent = true });
            Assert.Equal("sent edit", Assert.Single(client.GetTauDeletedMessages(10)).Text);
            client.ClearAllTauDeletedMessages();
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10)); // No orphaned temporary row.
            client.Incoming(new UpdateMessageSendSucceeded { OldMessageId = -3, Message = Message(11) });
            client.Dispatch(new DeleteMessages { ChatId = 10, MessageIds = new[] { 11L } }, null);
            client.Transport.Respond(new Ok());
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
        }

        [Theory]
        [InlineData("history")]
        [InlineData("messages")]
        [InlineData("chat")]
        public void AdapterOpenFailureStillSendsToTdlibAndDeliversOriginalResult(string kind)
        {
            var client = Client();
            IOFile.WriteAllText(Path.Combine(_root, "Regram"), "blocks database directory creation");
            Function request = kind switch
            {
                "history" => new GetChatHistory { ChatId = 10 },
                "messages" => new DeleteMessages { ChatId = 10, MessageIds = new[] { 1L } },
                _ => new DeleteChatHistory { ChatId = 10 }
            };
            var completions = 0;
            var original = new Ok();
            Assert.True(client.Dispatch(request, result => { Assert.Same(original, result); completions++; }));
            Assert.Equal(1, client.Transport.SendCount);
            client.Transport.Respond(original);
            Assert.Equal(1, completions);
            // Opening is deferred; a history response must contain a message to need the store.
            if (kind == "history") client.Incoming(new UpdateNewMessage { Message = Message() });
            client.FlushDatabase();
            Assert.IsAssignableFrom<IOException>(client.LastTauDatabaseError);
        }

        [Fact]
        public async Task AdapterTrackerOverflowFailsOpenAndDoesNotSaveUncertainSelfDeletion()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            var response = new TaskCompletionSource<Telegram.Td.Api.Object>();
            Assert.False(client.Dispatch(new DeleteMessages { ChatId = 10,
                MessageIds = Enumerable.Range(1, 10001).Select(i => (long)i).ToArray() }, response.SetResult));
            Assert.IsType<InvalidOperationException>(client.LastTauDatabaseError);
            client.Transport.Respond(new Ok()); Assert.IsType<Ok>(await response.Task);
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            Assert.Empty(client.DatabaseForTests.GetDeletedMessages(10));
            Assert.Equal(0, client.DatabaseForTests.GetLastMessageId(10));
        }

        [Fact]
        public async Task AdapterSqliteBusyResponseCannotReplaceTdlibResult()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            Telegram.Td.Api.Object completed = null;
            client.Dispatch(new DeleteMessages { ChatId = 10, MessageIds = new[] { 1L } }, result => completed = result);
            SQLitePCL.raw.sqlite3_open(client.DatabaseForTests.DatabasePath, out var other);
            try
            {
                Assert.Equal(SQLitePCL.raw.SQLITE_OK, SQLitePCL.raw.sqlite3_exec(other, "BEGIN IMMEDIATE"));
                var original = new Ok();
                await Task.Run(() => client.Transport.Respond(original)).WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Same(original, completed);
                client.FlushDatabase();
                Assert.IsType<IOException>(client.LastTauDatabaseError);
                Assert.Contains("SQLite error 5", client.LastTauDatabaseError.Message);
            }
            finally { SQLitePCL.raw.sqlite3_exec(other, "ROLLBACK"); SQLitePCL.raw.sqlite3_close(other); }
        }

        [Fact]
        public async Task DatabaseWorkerStallDoesNotHoldGhostLockOrBlockStop()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            var db = client.DatabaseForTests;
            db.UpsertMessageSnapshot(Snapshot(2) with { MediaMetadataJson = "{}" });
            using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
            var blocking = Task.Run(() => db.MarkMessagesDeleted(10, new[] { 2L }, 1,
                _ => { entered.Set(); release.Wait(); return null; }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var update = Task.Run(() => client.Incoming(new UpdateNewMessage { Message = Message(3) }));
            try
            {
                await Task.Run(client.StopUnderGhostLock).WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally { release.Set(); await Task.WhenAll(blocking, update); }
            client.DrainDatabase();
        }

        [Fact]
        public void AutomaticRetentionBoundsLiveSnapshotsAndKeepsDeletedRowsAndOtherChats()
        {
            var db = Open();
            db.UpsertMessageSnapshot(Snapshot()); Delete(db);
            db.UpsertMessageSnapshot(Snapshot(1, chat: 11));
            for (var id = 2; id <= 502; id++)
            {
                db.UpsertMessageSnapshot(Snapshot(id));
                if (id == 2) db.RecordEditAndReplace(Snapshot(id, text: "old edit"), 1);
            }
            Assert.Empty(db.GetEditHistory(10, 2));
            db.MarkMessagesDeleted(10, Enumerable.Range(2, 501).Select(i => (long)i).ToArray(), 3);
            var retained = db.GetDeletedMessages(10, 1000);
            Assert.Equal(501, retained.Count); // 500 live-window snapshots + the earlier deletion.
            Assert.DoesNotContain(retained, m => m.MessageId == 2);
            Assert.Contains(retained, m => m.MessageId == 1);
            Assert.Equal(1, db.GetLastMessageId(11));
        }

        [Fact]
        public void DisablingSavingAndClearAllPurgeDeletedRowsAndSavedMediaWhileFullWipeAlsoErasesLiveData()
        {
            var client = Client(); var source = Media();
            var file = new TestMediaFile { Id = 5, Remote = new() { UniqueId = "remote" },
                Local = new() { Path = source, IsDownloadingCompleted = true } };
            var db = client.DatabaseForTests;
            void SaveDeleted()
            {
                client.Incoming(new UpdateNewMessage { Message = Message(content: new MessageDocument { MediaFile = file }) });
                client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
                Assert.NotNull(Assert.Single(client.GetTauDeletedMessages(10)).SavedMediaPath);
            }
            SaveDeleted();
            // A settings notification queues the purge even with no later TDLib updates.
            TauSettings.TryUpdate(s => s with { SaveDeletedMessagesRaw = false });
            _ = db.GetLastMessageId(10); // Worker barrier.
            Assert.Empty(Directory.GetFiles(db.SavedMediaDirectory));
            TauSettings.TryUpdate(_ => Enabled);
            Assert.Empty(client.GetTauDeletedMessages(10));
            SaveDeleted();
            client.Incoming(new UpdateNewMessage { Message = Message(2) });
            client.ClearAllTauDeletedMessages();
            client.FlushDatabase();
            Assert.Empty(Directory.GetFiles(db.SavedMediaDirectory)); Assert.Equal(2, db.GetLastMessageId(10));
            db.PurgeAllData();
            Assert.Equal(0, db.GetLastMessageId(10)); Assert.Empty(db.GetEditHistory(10, 2));
            Assert.True(IOFile.Exists(source));
        }

        [Fact]
        public void AdapterCapturesNewAndHistoryAndCompletesCallbackExactlyOnce()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            client.Incoming(new UpdateMessageContent { ChatId = 10, MessageId = 1, NewContent = new MessageText { Text = new() { Text = "edited" } } });
            client.Incoming(new UpdateMessageContent { ChatId = 10, MessageId = 1, NewContent = new MessageText { Text = new() { Text = "edited" } } });
            Assert.Equal("hello", Assert.Single(client.GetTauEditHistory(10, 1)).Text);
            var completions = 0;
            Assert.True(client.Dispatch(new GetChatHistory { ChatId = 10 }, _ => completions++));
            client.Transport.Respond(new Messages { MessagesValue = new[] { Message(2) } });
            client.Transport.Respond(new Messages { MessagesValue = new[] { Message(3) } });
            Assert.Equal(1, completions);
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L, 2L, 3L }, IsPermanent = true });
            Assert.Equal(new[] { 2L, 1L }, client.GetTauDeletedMessages(10).Select(m => m.MessageId));
        }

        [Fact]
        public void AdapterExcludesUnknownSecretServiceProtectedAndViewOnceOnEveryCapturePath()
        {
            var client = Client();
            foreach (var id in new[] { 11L, 12L, 13L, 14L }) client.Incoming(new UpdateNewMessage { Message = Message(chat: id) });
            client.Incoming(new UpdateNewMessage { Message = Message(2, content: new MessageChatAddMembers()) });
            var viewOnce = Message(3); viewOnce.SelfDestructType = new object(); client.Incoming(new UpdateNewMessage { Message = viewOnce });
            var protectedMessage = Message(4); protectedMessage.CanBeSaved = false; client.Incoming(new UpdateNewMessage { Message = protectedMessage });
            client.Dispatch(new GetChatHistory { ChatId = 11 }, null);
            client.Transport.Respond(new Messages { MessagesValue = new[] { Message(chat: 11) } });
            client.Incoming(new UpdateMessageContent { ChatId = 10, MessageId = 2, NewContent = new MessageText { Text = new() { Text = "late" } } });
            foreach (var chat in new[] { 10L, 11L, 12L, 13L, 14L })
            {
                client.Incoming(new UpdateDeleteMessages { ChatId = chat, MessageIds = new[] { 1L, 2L, 3L, 4L }, IsPermanent = true });
                Assert.Empty(client.GetTauDeletedMessages(chat));
            }
            Assert.Empty(client.GetTauEditHistory(10, 2));
        }

        [Fact]
        public void AdapterRegistersBeforeTransportHandlesFailedSendAndHistorySuccessPreservesNewArrivals()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            client.Transport.OnSend = () => client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            client.Dispatch(new DeleteMessages { ChatId = 10, MessageIds = new[] { 1L } }, null);
            client.Transport.Respond(new Ok()); Assert.Empty(client.GetTauDeletedMessages(10));
            client.Transport.OnSend = null;
            client.Incoming(new UpdateNewMessage { Message = Message(2) });
            client.Dispatch(new DeleteMessages { ChatId = 10, MessageIds = new[] { 2L } }, null);
            client.Transport.Respond(new Error(400, "failed"));
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 2L }, IsPermanent = true });
            Assert.Single(client.GetTauDeletedMessages(10));
            client.Dispatch(new DeleteChatHistory { ChatId = 10 }, null);
            client.Incoming(new UpdateNewMessage { Message = Message(3) });
            client.Transport.Respond(new Ok());
            Assert.Empty(client.GetTauDeletedMessages(10));
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 3L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10)); // Arrival during the flight belongs to the clear.
            client.Incoming(new UpdateNewMessage { Message = Message(4) });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 4L }, IsPermanent = true });
            Assert.Equal(4, Assert.Single(client.GetTauDeletedMessages(10)).MessageId);
        }

        [Fact]
        public async Task AdapterFailureCompletesAsyncCallerAndCancelsIntent()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            client.Transport.ThrowOnSend = true;
            var response = new TaskCompletionSource<Telegram.Td.Api.Object>();
            client.Dispatch(new DeleteMessages { ChatId = 10, MessageIds = new[] { 1L } }, response.SetResult);
            Assert.IsType<Error>(await response.Task);
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            Assert.Single(client.GetTauDeletedMessages(10));
        }

        [Fact]
        public void AdapterSuccessUsesImmutableDeleteIntentAfterCallerMutatesFunction()
        {
            var client = Client();
            client.Incoming(new UpdateNewMessage { Message = Message() });
            client.Incoming(new UpdateNewMessage { Message = Message(2) });
            var ids = new[] { 1L };
            var request = new DeleteMessages { ChatId = 10, MessageIds = ids };
            client.Dispatch(request, null); ids[0] = 2; request.ChatId = 11;
            client.Transport.Respond(new Ok());
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L, 2L }, IsPermanent = true });
            Assert.Equal(2, Assert.Single(client.GetTauDeletedMessages(10)).MessageId);
        }

        [Fact]
        public void AdapterOldHistoryCannotResurrectClearedOrSwitchAccounts()
        {
            var client = Client(); client.Incoming(new UpdateNewMessage { Message = Message() });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            client.Dispatch(new GetChatHistory { ChatId = 10 }, null);
            TauSettings.TryUpdate(_ => new()); client.ClearAllTauDeletedMessages(); TauSettings.TryUpdate(_ => Enabled);
            client.Transport.Respond(new Messages { MessagesValue = new[] { Message() } });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 1L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10));
            client.Dispatch(new GetChatHistory { ChatId = 10 }, null);
            client.Incoming(new UpdateOption { Name = "my_id", Value = new OptionValueInteger { Value = 8 } });
            client.Transport.Respond(new Messages { MessagesValue = new[] { Message(2) } });
            client.Incoming(new UpdateDeleteMessages { ChatId = 10, MessageIds = new[] { 2L }, IsPermanent = true });
            Assert.Empty(client.GetTauDeletedMessages(10));
        }
    }
}

// Test transport shapes only: all capture, policy, account lifetime, callback wrapping and SQL logic
// above execute the linked production sources. Real TD schema compatibility is checked separately.
namespace Telegram.Services
{
    public partial class ClientService : IDisposable
    {
        private readonly object _tauGhostSync = new();
        private bool _tauGhostRunning = true;
        private readonly TestSettings _settings = new();
        private readonly TestSession _session = new();
        private readonly TestTransport _client = new();
        private readonly Dictionary<int, TestMediaFile> _files = new();
        private readonly string _testLocalPath;
        public Chat CachedChat { get; } = new() { Type = new ChatTypePrivate() };
        public RegramDatabase DatabaseForTests => _tauDatabaseWork.Read(() => GetTauDatabase(cleanup: true));
        public bool HasDatabaseForTests => _tauDatabaseWork.Read(() => _tauDatabase != null);
        public void FlushDatabase() => _tauDatabaseWork.Read(() => 0);
        public void QueueDatabaseWork(Action work) => _tauDatabaseWork.Enqueue(work, RecordTauDatabaseError);
        public void StopUnderGhostLock() { lock (_tauGhostSync) { _tauGhostRunning = false; StopTauDatabase(); } }
        public void DrainDatabase() => _tauDatabaseWork.Read(() => { ResetTauDatabase(); return 0; });
        private string TauLocalPath => _testLocalPath;
        public TestTransport Transport => _client;
        public ClientService(string root) { _testLocalPath = root; InitializeTauDatabase(); }
        private bool TryGetChat(long id, out Chat chat)
        { chat = id switch { 10 => CachedChat, 11 => new() { Type = new ChatTypeSecret() }, 12 => new() { Type = null }, 14 => new() { Type = new ChatTypePrivate(), HasProtectedContent = true }, _ => null }; return chat != null; }
        private static void CompleteTau(Action<Telegram.Td.Api.Object> callback, Telegram.Td.Api.Object result) => callback?.Invoke(result);
        public void Incoming(Telegram.Td.Api.Object update)
        {
            // TDLib's parser interns files before delivering an update.
            if (update is UpdateFile f) _files[f.File.Id] = f.File;
            else if (update is UpdateNewMessage n && n.Message.Content.GetFile() is TestMediaFile file) _files[file.Id] = file;
            OnTauDatabaseUpdate(update);
        }
        public bool Dispatch(Function function, Action<Telegram.Td.Api.Object> callback)
        {
            if (TryDispatchTauDatabase(function, callback)) return true;
            _client.Send(function, result => CompleteTau(callback, result));
            return false;
        }
        public void Dispose() { lock (_tauGhostSync) { _tauGhostRunning = false; StopTauDatabase(); } DrainDatabase(); }
        private sealed class TestSettings { public long UserId = 7; public bool UseTestDC = false; }
        private sealed class TestSession { public int Id = 0; }
        public sealed class TestTransport
        {
            private Action<Telegram.Td.Api.Object> _callback;
            public Action OnSend;
            public bool ThrowOnSend;
            public int SendCount;
            public void Send(Function function, Action<Telegram.Td.Api.Object> callback)
            { SendCount++; if (ThrowOnSend) throw new IOException("transport failure"); _callback = callback; OnSend?.Invoke(); }
            public void Respond(Telegram.Td.Api.Object result) => _callback(result);
        }
    }
}

namespace Telegram.Td.Api
{
    // Superset of GhostViewTdStubs.cs, shared by the view and database adapter tests.
    public abstract class ChatType;
    public sealed class ChatTypePrivate : ChatType;
    public sealed class ChatTypeSecret : ChatType;
    public sealed class ChatTypeBasicGroup : ChatType;
    public sealed class ChatTypeSupergroup : ChatType { public bool IsChannel { get; set; } }
    public sealed class Chat { public Message LastMessage { get; set; } public ChatType Type { get; set; } public bool HasProtectedContent { get; set; } }
    public abstract class MessageSource;
    public sealed class MessageSourceChatHistory : MessageSource;
    public sealed class MessageSourceMessageThreadHistory : MessageSource;
    public sealed class MessageSourceForumTopicHistory : MessageSource;
    public sealed class MessageSourceDirectMessagesChatTopicHistory : MessageSource;
    public sealed class MessageSourceOther : MessageSource;
    public sealed class MessageSourceSearch : MessageSource;
    public sealed class ViewMessages
    {
        public long ChatId { get; set; }
        public IReadOnlyList<long> MessageIds { get; set; }
        public MessageSource Source { get; set; }
        public bool ForceRead { get; set; }
    }
    public class Object;
    public class Function : Object;
    public class GetChatHistory : Function { public long ChatId; }
    public class DeleteChatHistory : Function { public long ChatId; }
    public class DeleteMessages : Function { public long ChatId; public IReadOnlyList<long> MessageIds; }
    public class Ok : Object;
    public class Error(int code, string message) : Object { public int Code = code; public string Message = message; }
    public class Messages : Object { public IReadOnlyList<Message> MessagesValue; }
    public class UpdateNewMessage : Object { public Message Message; }
    public class UpdateMessageSendSucceeded : Object { public Message Message; public long OldMessageId; }
    public class UpdateFile : Object { public TestMediaFile File; }
    public class UpdateDeleteMessages : Object { public long ChatId; public IReadOnlyList<long> MessageIds; public bool FromCache; public bool IsPermanent; }
    public class UpdateMessageContent : Object { public long ChatId; public long MessageId; public MessageContent NewContent; }
    public class UpdateOption : Object { public string Name; public Object Value; }
    public class OptionValueInteger : Object { public long Value; }
    public class Message : Object
    {
        public long Id, ChatId, Date, EditDate; public bool CanBeSaved; public double SelfDestructIn;
        public object SendingState;
        public object SelfDestructType, ReplyTo; public Object SenderId; public MessageContent Content;
    }
    public class MessageSendingStatePending : Object;
    public class MessageSendingStateFailed : Object;
    public class MessageSenderUser : Object { public long UserId; }
    public class MessageSenderChat : Object { public long ChatId; }
    public class MessageReplyToMessage { public long MessageId; }
    public class FormattedText { public string Text; public IReadOnlyList<TextEntity> Entities; }
    public class TextEntity { public int Offset, Length; public Object Type; }
    public class TextEntityTypeTextUrl : Object { public string Url; }
    public class TextEntityTypePreCode : Object { public string Language; }
    public class TextEntityTypeMentionName : Object { public long UserId; }
    public class TextEntityTypeCustomEmoji : Object { public long CustomEmojiId; }
    public class TextEntityTypeMediaTimestamp : Object { public int MediaTimestamp; }
    public class TextEntityTypeDateTime : Object { public string ToUrl() => ""; }
    public class MessageContent : Object;
    public class MessageText : MessageContent { public FormattedText Text; }
    public class MessagePhoto : MessageContent { public bool IsSecret; public FormattedText Caption; }
    public class MessageVideo : MessageContent { public bool IsSecret; public FormattedText Caption; }
    public class MessageAnimation : MessageContent { public bool IsSecret; public FormattedText Caption; }
    public class MessageAudio : MessageContent { public FormattedText Caption; }
    public class MessageDocument : MessageContent { public FormattedText Caption; public TestMediaFile MediaFile; }
    public class MessageVoiceNote : MessageContent { public FormattedText Caption; }
    public class MessageVideoNote : MessageContent { public bool IsSecret; }
    public class MessageSticker : MessageContent;
    public class MessageChatAddMembers : MessageContent;
    public class TestMediaFile { public int Id; public long Size; public LocalFile Local; public RemoteFile Remote; }
    public class LocalFile { public bool IsDownloadingCompleted; public string Path; }
    public class RemoteFile { public string UniqueId; }
    public static class DatabaseTestMediaExtensions
    {
        public static TestMediaFile GetFile(this MessageContent content) => (content as MessageDocument)?.MediaFile;
        public static (TestMediaFile File, string FileName) GetFileAndThumbnailAndName(this MessageContent content) => (content.GetFile(), null);
    }
}
