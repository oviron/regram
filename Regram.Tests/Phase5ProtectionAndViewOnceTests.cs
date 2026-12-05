using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Tau.Core;
using Xunit;

namespace Regram.Tests
{
    public sealed class Phase5ProtectionAndViewOnceTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "Regram-P5-" + Guid.NewGuid().ToString("N"));
        private TauSettingsSnapshot _snapshot = Settings(true, true, true, true);
        internal static TauSettingsSnapshot Settings(bool consent, bool bypass, bool once, bool secret) => new()
        {
            Consent = new(TauSettings.CurrentConsentVersion, consent ? ConsentDecision.Enabled : ConsentDecision.Disabled, DateTimeOffset.UtcNow),
            BypassContentProtectionRaw = bypass, IgnoreViewOnceMediaRaw = once, IgnoreViewOnceInSecretChatsRaw = secret
        };
        public Phase5ProtectionAndViewOnceTests() => Directory.CreateDirectory(_root);
        public void Dispose() => Directory.Delete(_root, true);
        private ViewOnceKeeper Keeper(long account = 0, string owner = "") => new(Path.Combine(_root, "Kept"), account, () => _snapshot, owner);
        private TauCopyItem Item(TauCopyKind kind = TauCopyKind.Photo, long id = 1, long album = 0, long chat = 10)
        {
            var file = Path.Combine(_root, "source" + id);
            File.WriteAllText(file, "complete-media-" + id);
            return new(chat, id, kind) { MediaAlbumId = album, Text = "caption", LocalPath = file,
                IsDownloadingCompleted = true, Size = new FileInfo(file).Length, Width = 100, Height = 200,
                Duration = 7, HasSpoiler = true, Entities = new[] { new TauCopyEntity(0, 3, "TextEntityTypeBold") } };
        }

        public static IEnumerable<object[]> Gates()
        {
            foreach (var consent in new[] { false, true })
            foreach (var bypass in new[] { false, true })
            foreach (var once in new[] { false, true })
            foreach (var secret in new[] { false, true }) yield return new object[] { consent, bypass, once, secret };
        }

        [Theory, MemberData(nameof(Gates))]
        public void AllGateTruthTables(bool consent, bool bypass, bool once, bool secret)
        {
            var s = Settings(consent, bypass, once, secret);
            Assert.Equal(consent && bypass, ContentProtectionGuard.CanBypassProtection(s));
            Assert.Equal(consent && once, ViewOnceKeeper.IsViewOnceEligible(s, false));
            Assert.Equal(consent && once && secret, ViewOnceKeeper.IsViewOnceEligible(s, true));
            Assert.False(ViewOnceKeeper.CanRetain(s, null));
            foreach (var permission in new[] { false, true })
            foreach (var protectedChat in new[] { false, true })
            foreach (var secretChat in new[] { false, true })
            {
                var expected = permission || (consent && bypass && protectedChat && !secretChat);
                Assert.Equal(expected, ContentProtectionGuard.EffectiveCanBeSaved(s, permission, protectedChat, secretChat));
                Assert.Equal(expected, ContentProtectionGuard.EffectiveCanBeForwarded(s, permission, protectedChat, secretChat));
                Assert.Equal(consent && bypass && (protectedChat || permission), ContentProtectionGuard.ShouldRouteForwardAsCopy(s, protectedChat, permission));
            }
        }

        [Fact]
        public void PendingOldAndCorruptConsentDoNotAuthorizeRawFlags()
        {
            foreach (var s in new[] { _snapshot with { Consent = null }, _snapshot with { Consent = new(0, ConsentDecision.Enabled, null) },
                _snapshot with { Consent = new(TauSettings.CurrentConsentVersion, ConsentDecision.Pending, null) } })
            {
                Assert.False(ContentProtectionGuard.CanBypassProtection(s));
                Assert.False(ViewOnceKeeper.IsViewOnceEligible(s, true));
                Assert.False(ViewOnceKeeper.IsViewOnceEligible(s, false));
            }
        }

        [Theory]
        [InlineData(TauCopyKind.Text)] [InlineData(TauCopyKind.Photo)] [InlineData(TauCopyKind.Video)]
        [InlineData(TauCopyKind.Audio)] [InlineData(TauCopyKind.VoiceNote)] [InlineData(TauCopyKind.VideoNote)]
        [InlineData(TauCopyKind.Animation)] [InlineData(TauCopyKind.Document)]
        public void EightContentPlansPreserveMetadata(TauCopyKind kind)
        {
            var item = Item(kind);
            var plan = Assert.Single(ForwardAsCopyBuilder.Build(_snapshot, new[] { item }));
            Assert.False(plan.IsAlbum); Assert.Equal(item, Assert.Single(plan.Items));
            Assert.Throws<InvalidOperationException>(() => ForwardAsCopyBuilder.Build(Settings(false, true, true, true), new[] { item }));
        }

        [Theory]
        [InlineData(2)] [InlineData(10)]
        public void AlbumOrderSourceChatAndCaptionPreserved(int count)
        {
            var items = Enumerable.Range(1, count).Select(i => Item(i % 2 == 0 ? TauCopyKind.Video : TauCopyKind.Photo, i, 99)).ToArray();
            var plan = Assert.Single(ForwardAsCopyBuilder.Build(_snapshot, items));
            Assert.True(plan.IsAlbum); Assert.Equal(items.Select(i => i.MessageId), plan.Items.Select(i => i.MessageId));
            var secondChat = items[0] with { ChatId = 20 };
            Assert.Equal(2, ForwardAsCopyBuilder.Build(_snapshot, items.Append(secondChat)).Count);
            Assert.Equal(count, ForwardAsCopyBuilder.Build(_snapshot, items.Select(i => i with { MediaAlbumId = 0 })).Count);
        }

        [Theory]
        [InlineData(TauCopyKind.Audio)] [InlineData(TauCopyKind.Document)]
        public void HomogeneousAlbumsOnly(TauCopyKind kind)
        {
            var a = Item(kind, 1, 99); var b = Item(kind, 2, 99);
            Assert.True(Assert.Single(ForwardAsCopyBuilder.Build(_snapshot, new[] { a, b })).IsAlbum);
            Assert.Throws<ArgumentException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a, b with { Kind = TauCopyKind.Photo } }));
            Assert.Throws<ArgumentException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a, b with { Kind = kind == TauCopyKind.Audio ? TauCopyKind.Document : TauCopyKind.Audio } }));
        }

        [Fact]
        public void InvalidAlbumUnsupportedDuplicatesAndDownloadsFailExplicitly()
        {
            var a = Item(album: 99); var b = Item(id: 2, album: 99);
            Assert.Throws<ArgumentException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a, b with { ShowCaptionAboveMedia = true } }));
            Assert.Throws<NotSupportedException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a, b with { Kind = TauCopyKind.Animation } }));
            Assert.Throws<ArgumentException>(() => ForwardAsCopyBuilder.Build(_snapshot, Enumerable.Range(1, 11).Select(i => Item(id: i, album: 99))));
            Assert.Throws<ArgumentException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a, Item(id: 3), b }));
            Assert.Throws<ArgumentException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a, a }));
            Assert.Throws<NotSupportedException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a with { Kind = (TauCopyKind)999 } }));
            Assert.Throws<IOException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a with { IsDownloadingCompleted = false } }));
            Assert.Throws<IOException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a with { LocalPath = null } }));
            Assert.Throws<FileNotFoundException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a with { LocalPath = Path.Combine(_root, "missing") } }));
            Assert.Throws<IOException>(() => ForwardAsCopyBuilder.Build(_snapshot, new[] { a with { Size = a.Size + 1 } }));
        }

        [Theory]
        [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
        public void GhostAndKeeperPrecedence(bool ghost, bool keeper)
        {
            Assert.Equal(ghost || keeper, ViewOnceKeeper.ShouldSuppressOpen(ghost, keeper));
            _snapshot = _snapshot with { IgnoreViewOnceMediaRaw = keeper };
            var store = Keeper(); var item = Item();
            if (keeper) { store.Preserve(item, false); Assert.NotNull(store.Resolve(10, 1)); }
            else Assert.Throws<InvalidOperationException>(() => store.Preserve(item, false));
        }

        [Fact]
        public void MediaAndMessageTtlClassifiersCoverVoiceNotes()
        {
            foreach (var secret in new[] { false, true })
            foreach (var immediately in new[] { false, true })
            foreach (var timer in new[] { false, true })
                Assert.Equal(secret || immediately || timer, ViewOnceKeeper.IsViewOnce(secret, immediately, timer));
        }

        [Theory]
        [InlineData("../outside")] [InlineData("..\\outside")] [InlineData("..")] [InlineData(".")]
        [InlineData("C:\\outside")] [InlineData("\\\\server\\file")] [InlineData("file:stream")]
        [InlineData("/outside")] [InlineData("file.")] [InlineData("file ")]
        public void TraversalRootedAndAdsNamesAreRejected(string attack) => Assert.Throws<IOException>(() => Keeper().ResolveRelativePath(attack));

        [Fact]
        public void AtomicCopyRestartAndAccountIsolationNeedNoTdlibFile()
        {
            var item = Item(TauCopyKind.VoiceNote) with { FileName = "../../unsafe:source.ogg", Waveform = new byte[] { 1, 2 } };
            var store = Keeper(); var entry = store.Preserve(item, false); var kept = store.Resolve(10, 1).Value;
            Assert.Equal(File.ReadAllBytes(item.LocalPath), File.ReadAllBytes(kept.Path));
            Assert.Null(entry.Content.LocalPath); Assert.DoesNotContain("unsafe", entry.RelativePath);
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(kept.Path), "*.tmp"));
            Assert.Equal(entry, store.Preserve(item, false));
            File.Delete(item.LocalPath); store.Close();
            var reopened = Keeper().Resolve(10, 1).Value;
            Assert.Equal(kept.Path, reopened.Path); Assert.Equal(item.Text, reopened.Entry.Content.Text);
            Assert.Equal(item.Entities, reopened.Entry.Content.Entities); Assert.Equal(item.Waveform, reopened.Entry.Content.Waveform);
            Assert.Null(Keeper(1).Resolve(10, 1)); Assert.Null(Keeper().Resolve(11, 1));
            Keeper().Close(true); Assert.Null(Keeper().Resolve(10, 1));
        }

        [Fact]
        public void ReusedSlotNeverExposesPreviousLogin()
        {
            var first = Keeper(owner: "user-a"); first.Preserve(Item(), false); first.Close();
            Assert.Null(Keeper(owner: "user-b").Resolve(10, 1));
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, "Kept", "0")));
        }

        [Fact]
        public void DisabledSecretUnknownAndClosedAccountsCannotWriteOrResolve()
        {
            var item = Item(); var store = Keeper();
            Assert.Throws<InvalidOperationException>(() => store.Preserve(item, null));
            _snapshot = _snapshot with { IgnoreViewOnceMediaRaw = false };
            Assert.Throws<InvalidOperationException>(() => store.Preserve(item, true));
            _snapshot = Settings(true, true, true, false);
            Assert.Throws<InvalidOperationException>(() => store.Preserve(item, true));
            store.Preserve(item, false);
            _snapshot = Settings(false, true, true, true); Assert.Null(store.Resolve(10, 1));
            _snapshot = Settings(true, true, true, true); store.Close(true);
            Assert.Throws<InvalidOperationException>(() => store.Preserve(item, false));
            Assert.Null(store.Resolve(10, 1));
        }

        [Fact]
        public void CopyFailuresLeaveNoPublishedEntryOrTemporaryFile()
        {
            var store = Keeper(); var item = Item();
            using (new FileStream(item.LocalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Throws<IOException>(() => store.Preserve(item, false));
            Assert.Null(store.Resolve(10, 1));
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, "Kept", "0")));
            Assert.Throws<IOException>(() => store.Preserve(item with { Size = 9999 }, false));
        }

        [Fact]
        public void RevocationAfterCopyValidationPreventsPublication()
        {
            int calls = 0;
            var store = new ViewOnceKeeper(Path.Combine(_root, "Kept"), 0,
                () => ++calls == 1 ? _snapshot : Settings(false, true, true, true));
            Assert.Throws<InvalidOperationException>(() => store.Preserve(Item(), false));
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, "Kept", "0")));
        }

        [Fact]
        public async Task ConcurrentDuplicateCopiesAndCloseCannotPublishStaleWork()
        {
            var item = Item(); var store = Keeper();
            var entries = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => store.Preserve(item, false))));
            Assert.Single(entries.Select(e => e.RelativePath).Distinct());
            Assert.Single(Directory.GetFiles(Path.Combine(_root, "Kept", "0"), "*.media"));
            store.Close(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Task.Run(() => store.Preserve(item, false)));
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, "Kept", "0")));
        }

        [Fact]
        public void TamperedPersistentIndexCannotEscapeOrChangeAccountIdentity()
        {
            var store = Keeper(); var entry = store.Preserve(Item(), false); store.Close();
            var index = Path.Combine(_root, "Kept", "0", "index.json");
            var text = File.ReadAllText(index);
            File.WriteAllText(index, text.Replace(entry.RelativePath, "../outside"));
            Assert.Throws<IOException>(() => Keeper());
            File.WriteAllText(index, text.Replace("\"AccountKey\":0", "\"AccountKey\":1"));
            Assert.Throws<System.Text.Json.JsonException>(() => Keeper());
        }

        [Fact]
        public void IndexFailureRollsBackMediaAndPreservesPreviousIndex()
        {
            var store = Keeper(); store.Preserve(Item(), false);
            var index = Path.Combine(_root, "Kept", "0", "index.json"); var bytes = File.ReadAllBytes(index);
            using (new FileStream(index, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = Record.Exception(() => store.Preserve(Item(id: 2), false));
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            Assert.Equal(bytes, File.ReadAllBytes(index));
            Assert.Null(store.Resolve(10, 2));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(index), "*.media"));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(index), "*.tmp"));
        }

        [Fact]
        public void JunctionEscapesAreRejected()
        {
            if (!OperatingSystem.IsWindows()) return;
            // Windows directory symbolic links may require elevation; junctions do not.
            var outside = Path.Combine(_root, "outside"); Directory.CreateDirectory(outside);
            var kept = Path.Combine(_root, "Kept"); Directory.CreateDirectory(kept);
            var link = Path.Combine(kept, "0");
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("/c"); start.ArgumentList.Add("mklink"); start.ArgumentList.Add("/J"); start.ArgumentList.Add(link); start.ArgumentList.Add(outside);
            using var process = System.Diagnostics.Process.Start(start); process.WaitForExit(); Assert.Equal(0, process.ExitCode);
            try { Assert.Throws<IOException>(() => Keeper()); }
            finally { Directory.Delete(link); }
        }

#if !TAU_REAL_SCHEMA
        // Keep the existing TD stubs isolated, but run the production gateway and real
        // schema constructors in the DEFAULT suite. Only pure .NET projects are built.
        [Fact]
        public async Task ProductionGatewayAndTdlibAdaptersRunInDefaultSuite()
        {
            static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
            var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(SourceFile()));
            var schemaRoot = projectRoot;
            while (schemaRoot != null && !File.Exists(Path.Combine(schemaRoot, "Libraries", "tdjson", "td_api.tl")))
                schemaRoot = Path.GetDirectoryName(schemaRoot);
            Assert.True(schemaRoot != null, "The prepared TDLib schema (Libraries/tdjson/td_api.tl) is required");
            var temp = Path.Combine(_root, "gateway-harness"); Directory.CreateDirectory(temp);
            async Task Run(params string[] args)
            {
                var start = new System.Diagnostics.ProcessStartInfo("dotnet")
                { WorkingDirectory = projectRoot, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
                foreach (var argument in args) start.ArgumentList.Add(argument);
                using var process = System.Diagnostics.Process.Start(start);
                var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch { process.Kill(true); throw; }
                Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
            }
            await Run("run", "--project", Path.Combine(projectRoot, "Telegram.Generators.Cli"), "--",
                "--schema", Path.Combine(schemaRoot, "Libraries", "tdjson", "td_api.tl"), "--out", temp);
            var full = File.ReadAllText(Path.Combine(temp, "TdDotNetApi.g.cs"));
            // Leave all generated class/property/constructor declarations unchanged;
            // transport parsers/serializers are outside this in-process fake transport.
            full = full[..full.IndexOf("public partial class ClientJson", StringComparison.Ordinal)];
            var models = new System.Text.StringBuilder(); bool serializer = false; int depth = 0;
            foreach (var line in full.Split('\n'))
            {
                if (line.StartsWith("    public override void ToJson(", StringComparison.Ordinal)) { serializer = true; depth = 0; continue; }
                if (serializer)
                {
                    depth += line.Count(c => c == '{') - line.Count(c => c == '}');
                    if (depth == 0 && line.StartsWith("    }", StringComparison.Ordinal)) serializer = false;
                    continue;
                }
                models.AppendLine(line);
            }
            models.AppendLine("}");
            var modelPath = Path.Combine(temp, "TdModels.cs"); File.WriteAllText(modelPath, models.ToString());
            await Run("test", Path.Combine(projectRoot, "Regram.Tests"), "-p:Phase5SchemaPath=" + modelPath,
                "-p:BaseIntermediateOutputPath=" + Path.Combine(temp, "obj") + Path.DirectorySeparatorChar,
                "-p:OutputPath=" + Path.Combine(temp, "bin") + Path.DirectorySeparatorChar);
        }
#endif
    }
}

#if TAU_REAL_SCHEMA
// The optional Phase5SchemaPath harness uses class/property/constructor declarations from
// the application's generated TdDotNetApi.g.cs (transport JSON parsers/serializers omitted).
// Policy, gateway, copy adaptation and retention below are linked production sources.
namespace Regram.Tests
{
    [CollectionDefinition("Phase5 gateway", DisableParallelization = true)]
    public sealed class Phase5GatewayCollection { }

    [Collection("Phase5 gateway")]
    public sealed class Phase5GatewayTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "Regram-P5-gateway-" + Guid.NewGuid().ToString("N"));
        private readonly List<Telegram.Services.ClientService> _clients = new();
        public Phase5GatewayTests()
        {
            Directory.CreateDirectory(_root);
            TauSettings.ResetForTests(); TauSettings.Initialize(Path.Combine(_root, "settings.json"));
            Configure(false, true);
        }
        private void Configure(bool ghost, bool keeper, bool secret = true, bool bypass = true) => TauSettings.TryUpdate(_ =>
            Phase5ProtectionAndViewOnceTests.Settings(true, bypass, keeper, secret) with
            {
                PerAccountGhostSettings = ImmutableDictionary<long, GhostSettings>.Empty.Add(0,
                    new GhostSettings { Enabled = ghost, HideContentOpened = true, SendScheduledWithDelay = ghost })
            });
        private Telegram.Services.ClientService Client(int account = 0, long owner = 7)
        {
            var client = new Telegram.Services.ClientService(_root, account, owner); _clients.Add(client); return client;
        }
        private Telegram.Td.Api.File MediaFile(int id = 1, bool completed = true)
        {
            var path = Path.Combine(_root, "download-" + id); System.IO.File.WriteAllText(path, "complete bytes");
            return new() { Id = id, Size = new FileInfo(path).Length, Local = new() { Path = path, IsDownloadingCompleted = completed } };
        }
        private Telegram.Td.Api.Message Message(TauCopyKind kind, bool once = true, long id = 1, long album = 0, long chat = 10)
        {
            var file = MediaFile((int)id);
            var caption = new Telegram.Td.Api.FormattedText("hello", new[] { new Telegram.Td.Api.TextEntity(0, 5, new Telegram.Td.Api.TextEntityTypeBold()) });
            Telegram.Td.Api.MessageContent content = kind switch
            {
                TauCopyKind.Text => new Telegram.Td.Api.MessageText { Text = caption },
                TauCopyKind.Photo => new Telegram.Td.Api.MessagePhoto { IsSecret = once, Caption = caption, HasSpoiler = true, ShowCaptionAboveMedia = true,
                    Photo = new() { Sizes = new[] { new Telegram.Td.Api.PhotoSize { Photo = file, Width = 100, Height = 200 } } } },
                TauCopyKind.Video => new Telegram.Td.Api.MessageVideo { IsSecret = once, Caption = caption, HasSpoiler = true, ShowCaptionAboveMedia = true,
                    Video = new() { VideoValue = file, Duration = 7, Width = 100, Height = 200, SupportsStreaming = true } },
                TauCopyKind.Audio => new Telegram.Td.Api.MessageAudio { Caption = caption, Audio = new() { AudioValue = file, Duration = 7, Title = "title", Performer = "performer" } },
                TauCopyKind.VoiceNote => new Telegram.Td.Api.MessageVoiceNote { Caption = caption, VoiceNote = new() { Voice = file, Duration = 7, Waveform = new byte[] { 1, 2, 3 } } },
                TauCopyKind.VideoNote => new Telegram.Td.Api.MessageVideoNote { IsSecret = once, VideoNote = new() { Video = file, Duration = 7, Length = 100 } },
                TauCopyKind.Animation => new Telegram.Td.Api.MessageAnimation { Caption = caption, Animation = new() { AnimationValue = file, Duration = 7, Width = 100, Height = 200 } },
                TauCopyKind.Document => new Telegram.Td.Api.MessageDocument { Caption = caption, Document = new() { DocumentValue = file, FileName = "document.pdf" } },
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            return new() { Id = id, ChatId = chat, Content = content, MediaAlbumId = album,
                SelfDestructType = once ? new Telegram.Td.Api.MessageSelfDestructTypeImmediately() : null };
        }
        public void Dispose()
        {
            foreach (var client in _clients) client.Dispose();
            TauSettings.ResetForTests(); Directory.Delete(_root, true);
        }

        [Theory]
        [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
        public async Task BothGatewaysSuppressExactlyOnceAndKeeperPrecedesGhost(bool ghost, bool keeper)
        {
            Configure(ghost, keeper); var client = Client();
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Photo) });
            var before = client.Requests.Count; int callbacks = 0;
            client.Send(new Telegram.Td.Api.OpenMessageContent(10, 1), result => { Assert.IsType<Telegram.Td.Api.Ok>(result); callbacks++; });
            Assert.IsType<Telegram.Td.Api.Ok>(await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1)));
            Assert.Equal(1, callbacks);
            Assert.Equal(ghost || keeper ? before : before + 2, client.Requests.Count);
            Assert.Equal(keeper, client.GetTauKeptMedia(10, 1).HasValue);
        }

        [Theory]
        [InlineData(TauCopyKind.Photo)] [InlineData(TauCopyKind.Video)] [InlineData(TauCopyKind.VoiceNote)] [InlineData(TauCopyKind.VideoNote)]
        public void AllExpiredContentsOpenedAndWholeMessageDeletionResolveByIdentity(TauCopyKind kind)
        {
            var client = Client(); var message = Message(kind); client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            var kept = client.GetTauKeptMedia(10, 1).Value;
            System.IO.File.Delete(Path.Combine(_root, "download-1"));
            client.Incoming(new Telegram.Td.Api.UpdateMessageContentOpened(10, 1));
            Telegram.Td.Api.MessageContent expired = kind switch
            {
                TauCopyKind.Photo => new Telegram.Td.Api.MessageExpiredPhoto(), TauCopyKind.Video => new Telegram.Td.Api.MessageExpiredVideo(),
                TauCopyKind.VoiceNote => new Telegram.Td.Api.MessageExpiredVoiceNote(), _ => new Telegram.Td.Api.MessageExpiredVideoNote()
            };
            client.Incoming(new Telegram.Td.Api.UpdateMessageContent(10, 1, expired));
            client.Incoming(new Telegram.Td.Api.UpdateDeleteMessages { ChatId = 10, MessageIds = new long[] { 1 }, IsPermanent = true });
            Assert.Equal(kept.Path, client.GetTauKeptMedia(10, 1).Value.Path);
            Assert.Equal(kind, client.GetTauKeptMedia(10, 1).Value.Entry.Content.Kind);
            Assert.Equal("complete bytes", System.IO.File.ReadAllText(kept.Path));
        }

        [Theory]
        [InlineData("opened", false)] [InlineData("photo", false)] [InlineData("video", false)]
        [InlineData("voice", false)] [InlineData("videoNote", false)] [InlineData("opened", true)]
        public void OpenedAndExpiredUpdatesPreserveCompletedDownloadAfterLateEnable(string update, bool cachedFile)
        {
            Configure(false, false);
            var client = Client(); var message = Message(TauCopyKind.Photo);
            var file = ((Telegram.Td.Api.MessagePhoto)message.Content).Photo.Sizes[0].Photo;
            if (cachedFile) file.Local.IsDownloadingCompleted = false;
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            if (cachedFile) client.ParserFile(MediaFile());
            client.DrainKeeperForTest(); // All earlier attempts ran with the flag disabled.
            Configure(false, true);
            if (update == "opened") client.Incoming(new Telegram.Td.Api.UpdateMessageContentOpened(10, 1));
            else client.Incoming(new Telegram.Td.Api.UpdateMessageContent(10, 1, update switch
            {
                "photo" => new Telegram.Td.Api.MessageExpiredPhoto(),
                "video" => new Telegram.Td.Api.MessageExpiredVideo(),
                "voice" => new Telegram.Td.Api.MessageExpiredVoiceNote(),
                _ => new Telegram.Td.Api.MessageExpiredVideoNote()
            }));
            // Ingress only queues preservation; the worker must finish before the source is removed.
            client.DrainKeeperForTest();
            System.IO.File.Delete(file.Local.Path);
            var kept = Assert.NotNull(client.GetTauKeptMedia(10, 1));
            Assert.Equal("complete bytes", System.IO.File.ReadAllText(kept.Path));
            Assert.Empty(client.Requests);
        }

        [Fact]
        public void OpenedUpdateRetriesEarlierPreserveFailure()
        {
            var client = Client(); var message = Message(TauCopyKind.Photo);
            var source = Path.Combine(_root, "download-1");
            System.IO.File.Delete(source);
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            client.DrainKeeperForTest(); Assert.NotNull(client.LastTauProtectionError);
            System.IO.File.WriteAllText(source, "complete bytes");
            client.Incoming(new Telegram.Td.Api.UpdateMessageContentOpened(10, 1));
            client.DrainKeeperForTest();
            System.IO.File.Delete(source);
            Assert.NotNull(client.GetTauKeptMedia(10, 1));
        }

        [Theory]
        [InlineData(false, false)] [InlineData(true, false)] [InlineData(true, true)]
        public void LateEnableFallbackHonorsSecretChatGate(bool keeper, bool secret)
        {
            Configure(false, false); var client = Client();
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Photo, chat: 11) });
            client.DrainKeeperForTest(); Configure(false, keeper, secret);
            client.Incoming(new Telegram.Td.Api.UpdateMessageContentOpened(11, 1));
            client.DrainKeeperForTest();
            System.IO.File.Delete(Path.Combine(_root, "download-1"));
            Assert.Equal(keeper && secret, client.GetTauKeptMedia(11, 1).HasValue);
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task CommitFileAndOpenReturnWhileCopyIsBlockedWithoutTrackingLock(bool openedUpdate)
        {
            var client = Client(); var message = Message(TauCopyKind.Photo);
            ((Telegram.Td.Api.MessagePhoto)message.Content).Photo.Sizes[0].Photo.Local.IsDownloadingCompleted = false;
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            client.DrainKeeperForTest();
            using var copying = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var copyThread = 0;
            var store = new ViewOnceKeeper(Path.Combine(_root, "Regram", "Kept"), 0, () =>
            {
                copyThread = Environment.CurrentManagedThreadId;
                copying.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Copy not released");
                return TauSettings.Current;
            }, "7:production");
            client.InstallKeeperForTest(store);
            var parserThread = 0;
            var completedFile = MediaFile();
            var commit = Task.Factory.StartNew(() =>
            {
                parserThread = Environment.CurrentManagedThreadId; client.ParserFile(completedFile);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Task open = Task.CompletedTask;
            try
            {
                await commit.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(copying.Wait(TimeSpan.FromSeconds(5)));
                Assert.NotEqual(parserThread, copyThread);
                // Later receive updates and UI tracking access must still work during actual Keeper work.
                await Task.Run(() =>
                {
                    Assert.True(client.CanEnterProtectionLockForTest());
                    client.ParserFile(completedFile);
                    client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Text, false, 2) });
                }).WaitAsync(TimeSpan.FromSeconds(5));
                using var opening = new ManualResetEventSlim();
                open = Task.Run(async () =>
                {
                    opening.Set();
                    if (openedUpdate) client.Incoming(new Telegram.Td.Api.UpdateMessageContentOpened(10, 1));
                    else Assert.IsType<Telegram.Td.Api.Ok>(await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1)));
                });
                Assert.True(opening.Wait(TimeSpan.FromSeconds(5)));
                await open.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(client.CanEnterProtectionLockForTest());
            }
            finally { release.Set(); await Task.WhenAll(commit, open).WaitAsync(TimeSpan.FromSeconds(10)); }
            client.DrainKeeperForTest();
            System.IO.File.Delete(completedFile.Local.Path);
            Assert.NotNull(client.GetTauKeptMedia(10, 1));
            Assert.Empty(client.Requests);
        }

        [Theory]
        [InlineData("opened", false)] [InlineData("opened", true)]
        [InlineData("photo", false)] [InlineData("photo", true)]
        [InlineData("video", false)] [InlineData("video", true)]
        [InlineData("voice", false)] [InlineData("voice", true)]
        [InlineData("videoNote", false)] [InlineData("videoNote", true)]
        [InlineData("send", false)] [InlineData("send", true)]
        [InlineData("sendAsync", false)] [InlineData("sendAsync", true)]
        [InlineData("metadata", false)] [InlineData("metadata", true)]
        public async Task KeeperIngressReturnsWhileQueueIsStalledAndPreservesFallbackInFifoOrder(string ingress, bool cachedFile)
        {
            Configure(false, false);
            var client = Client(); var message = Message(TauCopyKind.Photo);
            var file = ((Telegram.Td.Api.MessagePhoto)message.Content).Photo.Sizes[0].Photo;
            if (cachedFile) file.Local.IsDownloadingCompleted = false;
            if (ingress != "metadata") client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            if (cachedFile) client.ParserFile(MediaFile());
            client.DrainKeeperForTest(); // No earlier copy can satisfy the preservation assertion.
            Configure(false, true);
            var store = new ViewOnceKeeper(Path.Combine(_root, "Regram", "Kept"), 0, () => TauSettings.Current, "7:production");
            client.InstallKeeperForTest(store);
            using var paused = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var order = new List<string>();
            (KeptMediaEntry Entry, string Path)? kept = null;
            client.EnqueueKeeperForTest(() =>
            {
                order.Add("busy"); paused.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Queue not released");
                order.Add("released");
            });
            Task dispatch = Task.CompletedTask;
            int callbacks = 0;
            try
            {
                Assert.True(paused.Wait(TimeSpan.FromSeconds(5)));
                client.Response = _ => message;
                dispatch = Task.Factory.StartNew(async () =>
                {
                    if (ingress == "opened") client.Incoming(new Telegram.Td.Api.UpdateMessageContentOpened(10, 1));
                    else if (ingress == "send") client.Send(new Telegram.Td.Api.OpenMessageContent(10, 1), result =>
                    {
                        Assert.IsType<Telegram.Td.Api.Ok>(result); callbacks++;
                    });
                    else if (ingress is "sendAsync" or "metadata")
                    {
                        Assert.IsType<Telegram.Td.Api.Ok>(await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1)));
                        callbacks++;
                    }
                    else client.Incoming(new Telegram.Td.Api.UpdateMessageContent(10, 1, ingress switch
                    {
                        "photo" => new Telegram.Td.Api.MessageExpiredPhoto(),
                        "video" => new Telegram.Td.Api.MessageExpiredVideo(),
                        "voice" => new Telegram.Td.Api.MessageExpiredVoiceNote(),
                        _ => new Telegram.Td.Api.MessageExpiredVideoNote()
                    }));
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
                await dispatch.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(release.IsSet);
                Assert.Equal(new[] { "busy" }, order);
                Assert.Null(store.Resolve(10, 1));
                Assert.True(client.CanEnterProtectionLockForTest());
                // Later receive updates may delete tracking before this queued retry can run.
                file.Local.Path = "mutated TDLib object";
                client.Incoming(new Telegram.Td.Api.UpdateDeleteMessages { ChatId = 10, MessageIds = new long[] { 1 } });
                client.EnqueueKeeperForTest(() =>
                {
                    // This checkpoint follows preservation in the same FIFO. A query facade
                    // must not be used here: it could hide a missing retry by preserving itself.
                    kept = store.Resolve(10, 1);
                    order.Add(kept.HasValue ? "preserved" : "missing");
                    System.IO.File.Delete(Path.Combine(_root, "download-1"));
                });
            }
            finally
            {
                release.Set();
                await dispatch.WaitAsync(TimeSpan.FromSeconds(10));
                client.DrainKeeperForTest();
            }
            Assert.Equal(new[] { "busy", "released", "preserved" }, order);
            Assert.NotNull(kept);
            Assert.Equal("complete bytes", System.IO.File.ReadAllText(kept.Value.Path));
            Assert.Null(client.LastTauProtectionError);
            Assert.Equal(ingress is "send" or "sendAsync" or "metadata" ? 1 : 0, callbacks);
            if (ingress == "metadata") Assert.IsType<Telegram.Td.Api.GetMessage>(Assert.Single(client.Requests));
            else Assert.Empty(client.Requests);
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public void QueuedCopyOwnsMetadataEvenWhenMessageIsDeletedBeforeWorkerRuns(bool completedOnCapture)
        {
            var client = Client(); var message = Message(TauCopyKind.Photo);
            ((Telegram.Td.Api.MessagePhoto)message.Content).Photo.Sizes[0].Photo.Local.IsDownloadingCompleted = completedOnCapture;
            using var paused = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            client.EnqueueKeeperForTest(() =>
            {
                paused.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Queue not released");
            });
            try
            {
                Assert.True(paused.Wait(TimeSpan.FromSeconds(5)));
                client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
                if (!completedOnCapture)
                {
                    var file = MediaFile(); client.ParserFile(file);
                    file.Local.Path = "mutated TDLib object"; // A queued job must own its path too.
                }
                message.Id = 99;
                client.Incoming(new Telegram.Td.Api.UpdateDeleteMessages { ChatId = 10, MessageIds = new long[] { 1 } });
            }
            finally { release.Set(); client.DrainKeeperForTest(); }
            System.IO.File.Delete(Path.Combine(_root, "download-1"));
            Assert.NotNull(client.GetTauKeptMedia(10, 1));
            Assert.Null(client.GetTauKeptMedia(10, 99));
        }

        [Theory]
        [InlineData(TauCopyKind.Photo)] [InlineData(TauCopyKind.Video)] [InlineData(TauCopyKind.VideoNote)]
        public void ContentSecretFlagsAloneAreClassified(TauCopyKind kind)
        {
            var client = Client(); var message = Message(kind); message.SelfDestructType = null;
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            Assert.NotNull(client.GetTauKeptMedia(10, 1));
        }

        [Fact]
        public void TimerOnVoiceNoteAndDirectParserDownloadAreCapturedBeforeOpen()
        {
            var client = Client(); var message = Message(TauCopyKind.VoiceNote);
            message.SelfDestructType = new Telegram.Td.Api.MessageSelfDestructTypeTimer(15);
            ((Telegram.Td.Api.MessageVoiceNote)message.Content).VoiceNote.Voice.Local.IsDownloadingCompleted = false;
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message }); Assert.Null(client.GetTauKeptMedia(10, 1));
            client.ParserFile(MediaFile()); // Same direct parser hook as CommitFile; no UpdateFile update.
            Assert.NotNull(client.GetTauKeptMedia(10, 1)); Assert.Empty(client.Requests);
        }

        [Fact]
        public async Task OrdinaryMediaIsNotSuppressedAndUnknownTypeNeverRetains()
        {
            var client = Client(); client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.VoiceNote, false) });
            await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1));
            Assert.IsType<Telegram.Td.Api.OpenMessageContent>(Assert.Single(client.Requests));
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Photo, chat: 12) });
            Assert.Null(client.GetTauKeptMedia(12, 1));
            client.Requests.Clear(); await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(12, 1)); Assert.Empty(client.Requests);
        }

        [Theory]
        [InlineData(false)] [InlineData(true)]
        public async Task EditedOrInitiallyUnknownOrdinaryMediaSendsOneReceiptThroughCurrentGhostPolicy(bool ghost)
        {
            Configure(ghost, true); var client = Client(); var message = Message(TauCopyKind.VoiceNote, false);
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            client.Incoming(new Telegram.Td.Api.UpdateMessageContent(10, 1, message.Content));
            client.Response = function => function is Telegram.Td.Api.GetMessage ? message : new Telegram.Td.Api.Ok();
            int callbacks = 0;
            await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1));
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.Send(new Telegram.Td.Api.OpenMessageContent(10, 99), _ => { callbacks++; completed.SetResult(true); });
            await completed.Task;
            Assert.Equal(ghost ? 0 : 1, client.Requests.Count(f => f is Telegram.Td.Api.OpenMessageContent));
            Assert.Equal(1, callbacks);
        }

        [Fact]
        public async Task RepliedAndDateFetchedOrdinaryMessagesRetainNormalReceiptBehavior()
        {
            var client = Client(); var message = Message(TauCopyKind.VoiceNote, false); client.Response = _ => message;
            await client.SendAsync(new Telegram.Td.Api.GetRepliedMessage(10, 9));
            client.Response = _ => new Telegram.Td.Api.Ok(); await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1));
            Assert.IsType<Telegram.Td.Api.OpenMessageContent>(client.Requests.Last());
            message.Id = 2; client.Response = _ => message;
            await client.SendAsync(new Telegram.Td.Api.GetChatMessageByDate(10, 123));
            client.Response = _ => new Telegram.Td.Api.Ok(); await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 2));
            Assert.IsType<Telegram.Td.Api.OpenMessageContent>(client.Requests.Last());
        }

        [Fact]
        public async Task DeferredOrdinaryClassificationRechecksGhostAndClosedGeneration()
        {
            var client = Client(); client.Defer = true;
            var pending = client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1));
            Configure(true, true); client.Defer = false; client.Reply(Message(TauCopyKind.VoiceNote, false));
            Assert.IsType<Telegram.Td.Api.Ok>(await pending);
            Assert.IsType<Telegram.Td.Api.GetMessage>(Assert.Single(client.Requests));
            client.Requests.Clear(); client.Defer = true;
            var closing = client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 2));
            client.StopWithoutAuthorizationUpdate(); client.Defer = false; client.Reply(Message(TauCopyKind.VoiceNote, false, 2));
            Assert.IsType<Telegram.Td.Api.Ok>(await closing);
            Assert.IsType<Telegram.Td.Api.GetMessage>(Assert.Single(client.Requests));
        }

        [Fact]
        public async Task HistoryFetchedMessagesAndMissingMetadataFailClosed()
        {
            var client = Client(); var message = Message(TauCopyKind.Photo);
            client.Response = _ => new Telegram.Td.Api.Messages(1, new[] { message });
            await client.SendAsync(new Telegram.Td.Api.GetChatHistory(10, 0, 0, 50, false));
            Assert.NotNull(client.GetTauKeptMedia(10, 1));
            client.Response = _ => new Telegram.Td.Api.Error(404, "not found"); client.Requests.Clear();
            Assert.IsType<Telegram.Td.Api.Ok>(await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 999)));
            Assert.IsType<Telegram.Td.Api.GetMessage>(Assert.Single(client.Requests));
        }

        [Fact]
        public async Task CopyFailureStillSuppressesOpenWithGhostOff()
        {
            var client = Client(); var message = Message(TauCopyKind.Photo);
            System.IO.File.Delete(Path.Combine(_root, "download-1")); client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            Assert.IsType<Telegram.Td.Api.Ok>(await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1)));
            client.DrainKeeperForTest();
            Assert.NotNull(client.LastTauProtectionError); Assert.Empty(client.Requests);
        }

        [Theory]
        [InlineData(false, false)] [InlineData(false, true)] [InlineData(true, false)] [InlineData(true, true)]
        public async Task SecretTripleGateAtRealGateway(bool once, bool secret)
        {
            Configure(false, once, secret); var client = Client();
            client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.VoiceNote, chat: 11) });
            await client.SendAsync(new Telegram.Td.Api.OpenMessageContent(11, 1));
            Assert.Equal(once && secret, client.GetTauKeptMedia(11, 1).HasValue);
            Assert.Equal(once && secret ? 0 : 1, client.Requests.Count);
        }

        [Theory]
        [InlineData(TauCopyKind.Text)] [InlineData(TauCopyKind.Photo)] [InlineData(TauCopyKind.Video)] [InlineData(TauCopyKind.Audio)]
        [InlineData(TauCopyKind.VoiceNote)] [InlineData(TauCopyKind.VideoNote)] [InlineData(TauCopyKind.Animation)] [InlineData(TauCopyKind.Document)]
        public async Task EightAdaptersUseNestedLocalInputsAndReturnRealMessage(TauCopyKind kind)
        {
            Configure(false, false); var client = Client(); var result = new Telegram.Td.Api.Message { Id = 123 };
            client.Response = _ => result;
            Assert.Same(result, Assert.Single(await client.SendForwardAsCopyAsync(new[] { Message(kind, false) }, 20)));
            var send = Assert.IsType<Telegram.Td.Api.SendMessage>(Assert.Single(client.Requests));
            var content = send.InputMessageContent;
            Telegram.Td.Api.InputFile file = content switch
            {
                Telegram.Td.Api.InputMessagePhoto p => p.Photo.Photo, Telegram.Td.Api.InputMessageVideo v => v.Video.Video,
                Telegram.Td.Api.InputMessageAudio a => a.Audio.Audio, Telegram.Td.Api.InputMessageVoiceNote v => v.VoiceNote.VoiceNote,
                Telegram.Td.Api.InputMessageVideoNote v => v.VideoNote.VideoNote, Telegram.Td.Api.InputMessageAnimation a => a.Animation.Animation,
                Telegram.Td.Api.InputMessageDocument d => d.Document.Document, _ => null
            };
            if (kind == TauCopyKind.Text) Assert.IsType<Telegram.Td.Api.InputMessageText>(content);
            else Assert.Equal(Path.Combine(_root, "download-1"), Assert.IsType<Telegram.Td.Api.InputFileLocal>(file).Path);
            var caption = content switch
            {
                Telegram.Td.Api.InputMessageText t => t.Text, Telegram.Td.Api.InputMessagePhoto p => p.Caption,
                Telegram.Td.Api.InputMessageVideo v => v.Caption, Telegram.Td.Api.InputMessageAudio a => a.Caption,
                Telegram.Td.Api.InputMessageVoiceNote v => v.Caption, Telegram.Td.Api.InputMessageAnimation a => a.Caption,
                Telegram.Td.Api.InputMessageDocument d => d.Caption, _ => null
            };
            if (caption != null) { Assert.Equal("hello", caption.Text); Assert.IsType<Telegram.Td.Api.TextEntityTypeBold>(Assert.Single(caption.Entities).Type); }
            if (content is Telegram.Td.Api.InputMessageVoiceNote voice) { Assert.Equal(7, voice.VoiceNote.Duration); Assert.Equal(new byte[] { 1, 2, 3 }, voice.VoiceNote.Waveform); }
            if (content is Telegram.Td.Api.InputMessageAudio audio) { Assert.Equal("title", audio.Audio.Title); Assert.Equal("performer", audio.Audio.Performer); }
            if (content is Telegram.Td.Api.InputMessagePhoto photo) { Assert.True(photo.HasSpoiler); Assert.True(photo.ShowCaptionAboveMedia); Assert.Equal(100, photo.Photo.Width); }
            Assert.DoesNotContain(client.Requests, f => f is Telegram.Td.Api.ForwardMessages);
        }

        [Fact]
        public async Task AlbumPreservesDestinationOptionsResultsAndStopsAfterError()
        {
            Configure(false, false); var client = Client(); var result = new Telegram.Td.Api.Messages(); client.Response = _ => result;
            var a = Message(TauCopyKind.Photo, false, 1, 99); var b = Message(TauCopyKind.Video, false, 2, 99);
            var options = new Telegram.Td.Api.MessageSendOptions { DisableNotification = true };
            var topic = new Telegram.Td.Api.MessageTopicForum(123); var reply = new Telegram.Td.Api.InputMessageReplyToMessage();
            Assert.Same(result, Assert.Single(await client.SendForwardAsCopyAsync(new[] { a, b }, 20, topic, reply, options)));
            var album = Assert.IsType<Telegram.Td.Api.SendMessageAlbum>(Assert.Single(client.Requests));
            Assert.Equal(20, album.ChatId); Assert.Same(topic, album.TopicId); Assert.Same(reply, album.ReplyTo); Assert.Same(options, album.Options);
            Assert.IsType<Telegram.Td.Api.InputMessagePhoto>(album.InputMessageContents[0]); Assert.IsType<Telegram.Td.Api.InputMessageVideo>(album.InputMessageContents[1]);
            client.Requests.Clear(); var error = new Telegram.Td.Api.Error(400, "rejected"); client.Response = _ => error;
            a.MediaAlbumId = 0; b.MediaAlbumId = 0;
            Assert.Same(error, Assert.Single(await client.SendForwardAsCopyAsync(new[] { a, b }, 20)));
            Assert.Single(client.Requests);
        }

        [Fact]
        public async Task CopyUsesPhase3SchedulingAndRechecksConsentBetweenSends()
        {
            Configure(true, false); var client = Client(); client.Response = _ => new Telegram.Td.Api.Message { Id = 9 };
            await client.SendForwardAsCopyAsync(new[] { Message(TauCopyKind.Text, false) }, 20);
            Assert.IsType<Telegram.Td.Api.MessageSchedulingStateSendAtDate>(Assert.IsType<Telegram.Td.Api.SendMessage>(Assert.Single(client.Requests)).Options.SchedulingState);
            client.Requests.Clear(); Configure(false, false);
            client.Response = _ => { Configure(false, false, bypass: false); return new Telegram.Td.Api.Message(); };
            var results = await client.SendForwardAsCopyAsync(new[] { Message(TauCopyKind.Text, false), Message(TauCopyKind.Text, false, 2) }, 20);
            Assert.Equal(2, results.Count); Assert.IsType<Telegram.Td.Api.Error>(results[1]); Assert.Single(client.Requests);
        }

        [Fact]
        public async Task TwoAccountsRestartLogoutAndStaleHistoryAreIsolated()
        {
            var first = Client(); first.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Photo) });
            var path = first.GetTauKeptMedia(10, 1).Value.Path;
            Assert.Null(Client(1, 8).GetTauKeptMedia(10, 1));
            first.Incoming(new Telegram.Td.Api.UpdateAuthorizationState(new Telegram.Td.Api.AuthorizationStateClosing()));
            var second = Client(); Assert.Equal(path, second.GetTauKeptMedia(10, 1).Value.Path);
            second.Defer = true; var pending = second.SendAsync(new Telegram.Td.Api.GetChatHistory(10, 0, 0, 50, false));
            second.Incoming(new Telegram.Td.Api.UpdateAuthorizationState(new Telegram.Td.Api.AuthorizationStateLoggingOut()));
            second.Reply(new Telegram.Td.Api.Messages(1, new[] { Message(TauCopyKind.Photo, id: 2) })); await pending;
            var reused = Client(owner: 8); Assert.Null(reused.GetTauKeptMedia(10, 1)); Assert.Null(reused.GetTauKeptMedia(10, 2));
            Assert.False(System.IO.File.Exists(path));
        }

        [Fact]
        public async Task DirectCloseInvalidatesBeforeAuthorizationUpdateAndRestartKeepsFiles()
        {
            var client = Client(); client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Photo) });
            var path = client.GetTauKeptMedia(10, 1).Value.Path;
            client.Defer = true; var pending = client.SendAsync(new Telegram.Td.Api.GetChatHistory(10, 0, 0, 50, false));
            client.StopWithoutAuthorizationUpdate();
            Assert.Null(client.GetTauKeptMedia(10, 1));
            client.Reply(new Telegram.Td.Api.Messages(1, new[] { Message(TauCopyKind.Photo, id: 2) })); await pending;
            client.RestartWithoutAuthorizationUpdate();
            Assert.Equal(path, client.GetTauKeptMedia(10, 1).Value.Path);
            Assert.Null(client.GetTauKeptMedia(10, 2));
        }

        [Fact]
        public async Task TwoAccountReceiptPoliciesDoNotBleedBetweenSlots()
        {
            Configure(true, false); var first = Client(); var second = Client(1, 8);
            var message = Message(TauCopyKind.Photo);
            first.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            second.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = message });
            await first.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1));
            await second.SendAsync(new Telegram.Td.Api.OpenMessageContent(10, 1));
            Assert.Empty(first.Requests);
            Assert.IsType<Telegram.Td.Api.OpenMessageContent>(Assert.Single(second.Requests));
        }

        [Fact]
        public async Task ExplicitLogoutClearsKeptBeforeAuthorizationNotification()
        {
            var client = Client(); client.Incoming(new Telegram.Td.Api.UpdateNewMessage { Message = Message(TauCopyKind.Photo) });
            var path = client.GetTauKeptMedia(10, 1).Value.Path;
            await client.SendAsync(new Telegram.Td.Api.LogOut());
            Assert.False(System.IO.File.Exists(path)); Assert.Null(client.GetTauKeptMedia(10, 1));
            Assert.Null(Client().GetTauKeptMedia(10, 1));
        }
    }
}

namespace Telegram.Td.Api
{
    public abstract class Object { }
    public abstract class Function { }
}

namespace Telegram.Services
{
    public partial class ClientService : IDisposable
    {
        private readonly TestSession _session;
        private readonly TestSettings _settings;
        private readonly TestTransport _client;
        private readonly Dictionary<long, Telegram.Td.Api.Chat> _chats = new();
        private readonly string TauLocalPath;
        private readonly long _serverTimeAtSync = 1000;
        public double UnixTime => 1000;
        public List<Telegram.Td.Api.Function> Requests => _client.Requests;
        public Func<Telegram.Td.Api.Function, Telegram.Td.Api.Object> Response { get => _client.Response; set => _client.Response = value; }
        public bool Defer { get => _client.Defer; set => _client.Defer = value; }
        public ClientService(string root, int account = 0, long owner = 7)
        {
            TauLocalPath = root; _session = new() { Id = account }; _settings = new() { UserId = owner };
            _client = new();
            _chats[10] = new() { Type = new Telegram.Td.Api.ChatTypePrivate() };
            _chats[11] = new() { Type = new Telegram.Td.Api.ChatTypeSecret() };
            _chats[12] = new();
            InitializeTauGhost();
        }
        private bool TryGetChat(long id, out Telegram.Td.Api.Chat chat) => _chats.TryGetValue(id, out chat);
        private void InitializeTauDatabase() { }
        private void StopTauDatabase() { }
        private void OnTauDatabaseUpdate(Telegram.Td.Api.Object update) { }
        private bool TryDispatchTauDatabase(Telegram.Td.Api.Function function, Action<Telegram.Td.Api.Object> callback) => false;
        public void Send(Telegram.Td.Api.Function function, Action<Telegram.Td.Api.Object> callback = null)
        { if (!TryInterceptTauOutgoing(function, callback)) _client.Send(function, callback); }
        public Task<Telegram.Td.Api.Object> SendAsync(Telegram.Td.Api.Function function)
        {
            var completion = new TaskCompletionSource<Telegram.Td.Api.Object>(TaskCreationOptions.RunContinuationsAsynchronously);
            Send(function, completion.SetResult); return completion.Task;
        }
        public void Incoming(Telegram.Td.Api.Object update) => OnTauIncomingUpdate(update);
        public void ParserFile(Telegram.Td.Api.File file) => OnTauProtectionFile(file);
        public void DrainKeeperForTest() => _tauKeeperQueue.Read(() => true);
        public void EnqueueKeeperForTest(Action action) => _tauKeeperQueue.Enqueue(action, RecordTauProtectionError);
        public void InstallKeeperForTest(ViewOnceKeeper keeper) => _tauKeeperQueue.Read(() => { _tauKeeper = keeper; return true; });
        public bool CanEnterProtectionLockForTest()
        {
            if (!Monitor.TryEnter(_tauProtectionSync, TimeSpan.FromSeconds(1))) return false;
            Monitor.Exit(_tauProtectionSync); return true;
        }
        public void StopWithoutAuthorizationUpdate() => StopTauGhost();
        public void RestartWithoutAuthorizationUpdate() => InitializeTauGhost();
        public void Reply(Telegram.Td.Api.Object result) => _client.Callback(result);
        public void Dispose() { StopTauProtection(); StopTauGhost(); }
        private sealed class TestSession { public int Id; }
        private sealed class TestSettings { public long UserId; public bool UseTestDC = false; }
        private sealed class TestTransport
        {
            public readonly List<Telegram.Td.Api.Function> Requests = new();
            public Func<Telegram.Td.Api.Function, Telegram.Td.Api.Object> Response = _ => new Telegram.Td.Api.Ok();
            public bool Defer;
            public Action<Telegram.Td.Api.Object> Callback;
            public void Send(Telegram.Td.Api.Function function, Action<Telegram.Td.Api.Object> callback = null)
            {
                Requests.Add(function);
                if (Defer) { Callback = callback; return; }
                callback?.Invoke(Response(function));
            }
        }
    }
}
#endif
