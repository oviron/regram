using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Tau.Core;
using Xunit;

namespace Regram.Tests;

// All tests using this process-wide store belong to one non-parallel collection.
[CollectionDefinition("Tau settings", DisableParallelization = true)]
public class TauSettingsCollection { }

[Collection("Tau settings")]
public class TauSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Regram-settings-tests-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_directory, "settings.json");

    public TauSettingsTests()
    {
        Directory.CreateDirectory(_directory);
        TauSettings.ResetForTests();
    }

    public void Dispose()
    {
        TauSettings.ResetForTests();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void MissingFileUsesSafeDefaults()
    {
        TauSettings.Initialize(SettingsPath);
        var current = TauSettings.Current;
        Assert.Null(current.Consent);
        Assert.False(current.DangerousFeaturesAllowed);
        Assert.True(current.IsPendingConsent);
        Assert.False(current.CorruptSettingsDetected);
        Assert.Null(TauSettings.LastStorageError);
        Assert.False(current.ShowBotApiIdInProfile);
        Assert.False(current.ShowDcInProfile);
        Assert.False(current.ShowSecondsInMessageTime);
        Assert.False(current.HideStoriesInChatList);
        Assert.False(current.EnableExtendedAccountLimit);
        Assert.False(current.OledModeEnabled);
        Assert.Null(current.OledPreviousThemeSnapshot);
        AssertDangerousOff(current);
        Assert.Empty(current.PerAccountGhostSettings);
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void MissingDirectoryUsesSafeDefaultsAndCanBeSaved()
    {
        var nestedPath = Path.Combine(_directory, "new", "settings.json");
        TauSettings.Initialize(nestedPath);
        Assert.True(TauSettings.IsPendingConsent);
        Assert.Null(TauSettings.LastStorageError);
        Assert.True(TauSettings.SetConsent(ConsentDecision.Disabled));
        Assert.True(File.Exists(nestedPath));
    }

    [Theory]
    [InlineData(ConsentDecision.Enabled, true)]
    [InlineData(ConsentDecision.Disabled, false)]
    public void ExplicitDecisionRecordsUtcAndIsNotPending(ConsentDecision decision, bool allowed)
    {
        TauSettings.Initialize(SettingsPath);
        var before = DateTimeOffset.UtcNow;
        Assert.True(TauSettings.SetConsent(decision));
        var snapshot = TauSettings.Current;
        Assert.Equal(allowed, snapshot.DangerousFeaturesAllowed);
        Assert.False(snapshot.IsPendingConsent);
        Assert.Equal(TauSettings.CurrentConsentVersion, snapshot.Consent.Version);
        Assert.Equal(decision, snapshot.Consent.Decision);
        Assert.InRange(snapshot.Consent.DateUtc.Value, before, DateTimeOffset.UtcNow);
        Assert.Equal(TimeSpan.Zero, snapshot.Consent.DateUtc.Value.Offset);
        Reload();
        Assert.Equal(snapshot, TauSettings.Current);
    }

    [Fact]
    public void PendingDecisionClearsDateAndPermission()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.SetConsent(ConsentDecision.Enabled));
        Assert.True(TauSettings.SetConsent(ConsentDecision.Pending));
        Assert.True(TauSettings.IsPendingConsent);
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.Null(TauSettings.Current.Consent.DateUtc);
    }

    [Fact]
    public void CurrentVersionExplicitDisableIsNotPendingEvenWithoutOptionalDate()
    {
        File.WriteAllText(SettingsPath, "{\"Consent\":{\"Version\":1,\"Decision\":1,\"DateUtc\":null}}");
        TauSettings.Initialize(SettingsPath);
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.False(TauSettings.IsPendingConsent);
        Assert.False(TauSettings.CorruptSettingsDetected);
    }

    [Theory]
    [InlineData(0, ConsentDecision.Enabled)]
    [InlineData(0, ConsentDecision.Disabled)]
    [InlineData(2, ConsentDecision.Enabled)]
    [InlineData(2, ConsentDecision.Disabled)]
    public void ConsentVersionMismatchRequiresNewDecision(int version, ConsentDecision decision)
    {
        WriteSnapshot(AllRawFlags() with { Consent = new(version, decision, DateTimeOffset.UtcNow) });
        TauSettings.Initialize(SettingsPath);
        Assert.Equal(version, TauSettings.Current.Consent.Version);
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.True(TauSettings.IsPendingConsent);
        AssertDangerousOff(TauSettings.Current);
    }

    [Theory]
    [InlineData(ConsentDecision.Pending)]
    [InlineData((ConsentDecision)42)]
    public void PendingAndUnknownDecisionsNeverAllowDangerousFeatures(ConsentDecision decision)
    {
        var snapshot = AllRawFlags() with { Consent = new(1, decision, null) };
        Assert.False(snapshot.DangerousFeaturesAllowed);
        Assert.True(snapshot.IsPendingConsent);
        AssertDangerousOff(snapshot);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{\"Consent\":{\"Version\":1,\"Decision\":2,\"DateUtc\":\"2026-12-05T19:35:00Z\"},")]
    [InlineData("[]")]
    [InlineData("{\"Consent\":{\"Version\":1,\"Decision\":99}}")]
    [InlineData("{\"Consent\":{\"Version\":1,\"Decision\":2,\"DateUtc\":\"invalid\"}}")]
    [InlineData("{\"Consent\":{\"Version\":-1,\"Decision\":0}}")]
    [InlineData("{\"Consent\":{\"Version\":1,\"Decision\":\"Enabled\"}}")]
    [InlineData("{\"PerAccountGhostSettings\":null}")]
    [InlineData("{\"PerAccountGhostSettings\":{\"100\":null}}")]
    [InlineData("{\"SaveDeletedMessages\":1}")]
    public void CorruptJsonFailsClosedAndIsBackedUp(string json)
    {
        File.WriteAllText(SettingsPath, json);
        TauSettings.Initialize(SettingsPath);
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.True(TauSettings.IsPendingConsent);
        Assert.True(TauSettings.CorruptSettingsDetected);
        Assert.Null(TauSettings.Current.Consent);
        AssertDangerousOff(TauSettings.Current);
        Assert.IsType<JsonException>(TauSettings.LastStorageError);
        var backup = Assert.Single(Directory.GetFiles(_directory, "settings.json.corrupt.*"));
        Assert.Equal(json, File.ReadAllText(backup));
        Assert.Equal(json, File.ReadAllText(SettingsPath));
        Assert.True(TauSettings.SetConsent(ConsentDecision.Disabled));
        Assert.True(TauSettings.CorruptSettingsDetected); // Session diagnostic survives saves.
        Assert.Null(TauSettings.LastStorageError);
        Reload();
        Assert.False(TauSettings.CorruptSettingsDetected);
        Assert.False(TauSettings.IsPendingConsent);
        Assert.Equal(json, File.ReadAllText(backup));
    }

    [Fact]
    public void UnreadableFileIsDistinguishedFromMissingAndCorrupt()
    {
        WriteSnapshot(AllRawFlags() with { Consent = new(1, ConsentDecision.Enabled, DateTimeOffset.UtcNow) });
        using var locked = new FileStream(SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        TauSettings.Initialize(SettingsPath);
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.True(TauSettings.IsPendingConsent);
        Assert.False(TauSettings.CorruptSettingsDetected);
        Assert.IsAssignableFrom<IOException>(TauSettings.LastStorageError);
        Assert.Empty(Directory.GetFiles(_directory, "*.corrupt.*"));
    }

    [Theory]
    [InlineData(ConsentDecision.Pending)]
    [InlineData(ConsentDecision.Disabled)]
    [InlineData(ConsentDecision.Enabled)]
    public void EveryDangerousFlagIsGatedByConsent(ConsentDecision decision)
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.TryUpdate(_ => AllRawFlags()));
        AssertDangerousOff(TauSettings.Current);
        Assert.True(TauSettings.SetConsent(decision));
        var current = TauSettings.Current;
        var expected = decision == ConsentDecision.Enabled;
        Assert.True(current.SaveDeletedMessagesRaw);
        Assert.True(current.SaveEditHistoryRaw);
        Assert.True(current.BypassContentProtectionRaw);
        Assert.True(current.IgnoreViewOnceMediaRaw);
        Assert.True(current.IgnoreViewOnceInSecretChatsRaw);
        Assert.Equal(expected, current.SaveDeletedMessages);
        Assert.Equal(expected, current.SaveEditHistory);
        Assert.Equal(expected, current.BypassContentProtection);
        Assert.Equal(expected, current.IgnoreViewOnceMedia);
        Assert.Equal(expected, current.IgnoreViewOnceInSecretChats);
        var ghost = TauSettings.GetGhostSettings(123);
        Assert.Equal(expected, ghost.HideOnline);
        Assert.Equal(expected, ghost.HideReadReceipts);
        Assert.Equal(expected, ghost.HideTyping);
        Assert.Equal(expected, ghost.HideContentOpened);
        Assert.Equal(new GhostSettings(), TauSettings.GetGhostSettings(456));
    }

    [Fact]
    public void ConsentAloneDoesNotEnableAnyFeature()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.SetConsent(ConsentDecision.Enabled));
        Assert.True(TauSettings.DangerousFeaturesAllowed);
        AssertDangerousOff(TauSettings.Current);
    }

    [Fact]
    public void PersistenceRoundTripsAllSettingsWithoutJsonReflection()
    {
        Assert.False(JsonSerializer.IsReflectionEnabledByDefault);
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.TryUpdate(_ => AllRawFlags() with
        {
            ShowBotApiIdInProfile = true,
            ShowDcInProfile = true,
            ShowSecondsInMessageTime = true,
            HideStoriesInChatList = true,
            EnableExtendedAccountLimit = true,
            OledModeEnabled = true,
            OledPreviousThemeSnapshot = "{\"theme\":\"dark\"}",
        }));
        Assert.True(TauSettings.SetConsent(ConsentDecision.Enabled));
        var expectedJson = JsonSerializer.Serialize(TauSettings.Current, TauSettingsJsonContext.Default.TauSettingsSnapshot);
        var ghost = TauSettings.GetGhostSettings(123);
        Reload();
        Assert.Equal(expectedJson, JsonSerializer.Serialize(TauSettings.Current, TauSettingsJsonContext.Default.TauSettingsSnapshot));
        Assert.Equal(ghost, TauSettings.GetGhostSettings(123));
        Assert.True(TauSettings.Current.SaveDeletedMessages);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp.*"));
        Assert.DoesNotContain("DangerousFeaturesAllowed", expectedJson);
        Assert.DoesNotContain("CorruptSettingsDetected", expectedJson);
    }

    [Fact]
    public void PersistedBypassBooleanCannotGrantConsent()
    {
        File.WriteAllText(SettingsPath, "{\"DangerousFeaturesAllowed\":true,\"SaveDeletedMessages\":true}");
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.Current.SaveDeletedMessagesRaw);
        Assert.False(TauSettings.Current.SaveDeletedMessages);
        Assert.False(TauSettings.DangerousFeaturesAllowed);
    }

    [Fact]
    public void PublishedSnapshotsAndAccountMapsStayImmutable()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.TryUpdate(_ => AllRawFlags()));
        Assert.True(TauSettings.SetConsent(ConsentDecision.Enabled));
        var before = TauSettings.Current;
        var ghost = before.GetGhostSettings(123);
        var changedMap = before.PerAccountGhostSettings.SetItem(123, new GhostSettings());
        Assert.True(TauSettings.TryUpdate(s => s with { PerAccountGhostSettings = changedMap }));
        Assert.True(ghost.HideOnline);
        Assert.True(before.GetGhostSettings(123).HideOnline);
        Assert.False(TauSettings.GetGhostSettings(123).HideOnline);
    }

    [Fact]
    public void InitializeAndEnsureInitializedDoNotReloadOrSwitchStores()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.SetConsent(ConsentDecision.Enabled));
        File.WriteAllText(SettingsPath, "null");
        TauSettings.Initialize(SettingsPath);
        TauSettings.Initialize(Path.Combine(_directory, "other.json"));
        TauSettings.Initialize();
        TauSettings.EnsureInitialized();
        Assert.True(TauSettings.DangerousFeaturesAllowed);
        Assert.False(TauSettings.CorruptSettingsDetected);
    }

    [Fact]
    public void RevocationIsImmediateWhenAtomicReplaceFailsAndOriginalFileSurvives()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.TryUpdate(_ => AllRawFlags()));
        Assert.True(TauSettings.SetConsent(ConsentDecision.Enabled));
        var original = File.ReadAllBytes(SettingsPath);
        using (var locked = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(TauSettings.SetConsent(ConsentDecision.Disabled));
            Assert.False(TauSettings.DangerousFeaturesAllowed);
            Assert.False(TauSettings.IsPendingConsent);
            AssertDangerousOff(TauSettings.Current);
            Assert.NotNull(TauSettings.LastStorageError);
            Assert.Equal(original, File.ReadAllBytes(SettingsPath));
            Assert.Empty(Directory.GetFiles(_directory, "*.tmp.*"));
        }
        Assert.True(TauSettings.SetConsent(ConsentDecision.Disabled));
        Assert.Null(TauSettings.LastStorageError);
        Reload();
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.False(TauSettings.IsPendingConsent);
    }

    [Fact]
    public void InterruptedTemporaryFileIsIgnoredOnStartup()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.SetConsent(ConsentDecision.Disabled));
        File.WriteAllText(SettingsPath + ".tmp.interrupted", "{\"Consent\":");
        Reload();
        Assert.False(TauSettings.DangerousFeaturesAllowed);
        Assert.False(TauSettings.IsPendingConsent);
        Assert.False(TauSettings.CorruptSettingsDetected);
    }

    [Fact]
    public async Task ConcurrentMemoryReadersAndWritersPersistAllChanges()
    {
        TauSettings.Initialize(SettingsPath);
        using var start = new ManualResetEventSlim();
        var writers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            start.Wait();
            for (var i = 0; i < 10; i++)
            {
                Assert.True(TauSettings.TryUpdate(s => s with
                {
                    OledPreviousThemeSnapshot = (int.Parse(s.OledPreviousThemeSnapshot ?? "0") + 1).ToString(),
                    ShowBotApiIdInProfile = !s.ShowBotApiIdInProfile,
                    ShowDcInProfile = !s.ShowDcInProfile,
                }));
            }
        })).ToArray();
        var reader = Task.Run(() =>
        {
            start.Wait();
            for (var i = 0; i < 1000; i++)
            {
                var snapshot = TauSettings.Current;
                Assert.Equal(snapshot.ShowBotApiIdInProfile, snapshot.ShowDcInProfile);
            }
        });
        start.Set();
        await Task.WhenAll(writers.Append(reader));
        Assert.Equal("30", TauSettings.Current.OledPreviousThemeSnapshot);
        Assert.Null(TauSettings.LastStorageError);
        Reload();
        Assert.Equal("30", TauSettings.Current.OledPreviousThemeSnapshot);
    }

    [Fact]
    public async Task ConcurrentReadersAndWritersSeeCoherentSnapshotsAndCompleteJson()
    {
        TauSettings.Initialize(SettingsPath);
        Assert.True(TauSettings.SetConsent(ConsentDecision.Disabled));
        using var start = new ManualResetEventSlim();
        var writes = 0;
        var writers = Enumerable.Range(0, 3).Select(worker => Task.Run(() =>
        {
            start.Wait();
            for (var i = 0; i < 20; i++)
            {
                // Windows may refuse replacement while an external reader holds a handle.
                // The bool reports this; memory updates must still be serialized and coherent.
                TauSettings.TryUpdate(s => s with
                {
                    ShowBotApiIdInProfile = !s.ShowBotApiIdInProfile,
                    ShowDcInProfile = !s.ShowDcInProfile,
                    OledPreviousThemeSnapshot = (int.Parse(s.OledPreviousThemeSnapshot ?? "0") + 1).ToString(),
                    Consent = new(1, i % 2 == 0 ? ConsentDecision.Enabled : ConsentDecision.Disabled, DateTimeOffset.UtcNow),
                    SaveDeletedMessagesRaw = true,
                });
                Interlocked.Increment(ref writes);
            }
        })).ToArray();
        var readers = Enumerable.Range(0, 2).Select(worker => Task.Run(() =>
        {
            start.Wait();
            for (var i = 0; i < 200; i++)
            {
                var snapshot = TauSettings.Current;
                Assert.Equal(snapshot.ShowBotApiIdInProfile, snapshot.ShowDcInProfile);
                Assert.Equal(snapshot.DangerousFeaturesAllowed && snapshot.SaveDeletedMessagesRaw, snapshot.SaveDeletedMessages);
                using var stream = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var persisted = JsonSerializer.Deserialize(stream, TauSettingsJsonContext.Default.TauSettingsSnapshot);
                Assert.NotNull(persisted);
                Assert.Equal(persisted.ShowBotApiIdInProfile, persisted.ShowDcInProfile);
            }
        })).ToArray();
        start.Set();
        await Task.WhenAll(writers.Concat(readers));
        Assert.Equal(60, writes);
        Assert.Equal("60", TauSettings.Current.OledPreviousThemeSnapshot);
        Assert.True(TauSettings.TryUpdate(s => s)); // Retry once external readers have finished.
        var latest = JsonSerializer.Serialize(TauSettings.Current, TauSettingsJsonContext.Default.TauSettingsSnapshot);
        Reload();
        Assert.Equal(latest, JsonSerializer.Serialize(TauSettings.Current, TauSettingsJsonContext.Default.TauSettingsSnapshot));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp.*"));
    }

    [Fact]
    public void StartupAndGatewayHooksCoverBothIndependentSendPaths()
    {
        // These upstream files cannot be linked without UWP/TDLib. Check their integration
        // boundaries directly; this does not assert future Ghost network protection.
        var root = FindRepositoryRoot();
        var app = File.ReadAllText(Path.Combine(root, "Telegram", "App.xaml.cs"));
        Assert.True(app.IndexOf("AppSettings.Initialize();") < app.IndexOf("Tau.Core.TauSettings.Initialize();"));
        Assert.True(app.IndexOf("Tau.Core.TauSettings.Initialize();") < app.IndexOf("LifetimeService.Initialize();"));
        var client = File.ReadAllText(Path.Combine(root, "Telegram", "Services", "ClientService.cs"));
        var initialize = client[client.IndexOf("private void Initialize(bool online")..client.IndexOf("private static void InitializeDiagnostics()")];
        Assert.True(initialize.IndexOf("TauSettings.EnsureInitialized();") < initialize.IndexOf("_client = new Client(this);"));
        Assert.True(initialize.IndexOf("new SetOption(\"online\", new OptionValueBoolean(false))") < initialize.IndexOf("new SetTdlibParameters("));
        var send = client[client.IndexOf("public void Send(Function function")..client.IndexOf("public Task<Object> SendAsync(Function function)")];
        Assert.True(send.IndexOf("if (TryInterceptTauOutgoing(function, handler)) return;") < send.IndexOf("_client.Send(function, handler);"));
        Assert.Contains("if (TryInterceptTauOutgoing(function, handler)) return;", send);
        var sendAsync = client[client.IndexOf("public Task<Object> SendAsync(Function function)")..client.IndexOf("public async Task<Object> SendPaymentAsync")];
        Assert.Contains("if (TryInterceptTauOutgoing(function, tsc.SetResult)) return tsc.Task;", sendAsync);
        Assert.True(sendAsync.IndexOf("TryInterceptTauOutgoing(") < sendAsync.IndexOf("_client.Send(function, tsc.SetResult);"));
        Assert.Contains("TaskCreationOptions.RunContinuationsAsynchronously", sendAsync);
        var incoming = client[client.IndexOf("public void OnResult(Object update)")..];
        Assert.True(incoming.IndexOf("OnTauIncomingUpdate(update);") < incoming.IndexOf("switch (update)"));
        var scaffold = File.ReadAllText(Path.Combine(root, "Telegram", "Services", "ClientService.Tau.cs"));
        Assert.Contains("return false;", scaffold);
        Assert.Contains("catch (Exception error)", scaffold);
    }

    private void Reload()
    {
        TauSettings.ResetForTests();
        TauSettings.Initialize(SettingsPath);
    }

    private void WriteSnapshot(TauSettingsSnapshot snapshot) => File.WriteAllText(SettingsPath,
        JsonSerializer.Serialize(snapshot, TauSettingsJsonContext.Default.TauSettingsSnapshot));

    private static TauSettingsSnapshot AllRawFlags() => new()
    {
        SaveDeletedMessagesRaw = true,
        SaveEditHistoryRaw = true,
        BypassContentProtectionRaw = true,
        IgnoreViewOnceMediaRaw = true,
        IgnoreViewOnceInSecretChatsRaw = true,
        PerAccountGhostSettings = ImmutableDictionary<long, GhostSettings>.Empty.Add(123,
            new GhostSettings { HideOnline = true, HideReadReceipts = true, HideTyping = true, HideContentOpened = true }),
    };

    private static void AssertDangerousOff(TauSettingsSnapshot snapshot)
    {
        Assert.False(snapshot.SaveDeletedMessages);
        Assert.False(snapshot.SaveEditHistory);
        Assert.False(snapshot.BypassContentProtection);
        Assert.False(snapshot.IgnoreViewOnceMedia);
        Assert.False(snapshot.IgnoreViewOnceInSecretChats);
        Assert.Equal(new GhostSettings(), snapshot.GetGhostSettings(123));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Telegram", "App.xaml.cs")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository source files required for integration contract tests.");
    }
}
