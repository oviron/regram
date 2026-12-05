using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Telegram.Services;
using Telegram.Tau.Core;
using Telegram.Td.Api;
using Xunit;

namespace Regram.Tests;

public class GhostGuardTests
{
    private static GhostSettings AllFlags => new()
    {
        Enabled = true, HideOnline = true, HideReadReceipts = true, HideTyping = true,
        HideContentOpened = true, HideStories = true, HideChannelViews = true,
        ReadOnReply = true, SendScheduledWithDelay = true
    };

    private static TauSettingsSnapshot Snapshot(GhostSettings ghost = null, long accountKey = 0) => new()
    {
        Consent = new(TauSettings.CurrentConsentVersion, ConsentDecision.Enabled, DateTimeOffset.UtcNow),
        PerAccountGhostSettings = ImmutableDictionary<long, GhostSettings>.Empty.Add(accountKey, ghost ?? AllFlags)
    };

    public static IEnumerable<object[]> Actions => Enum.GetValues<GhostActionKind>().Select(kind => new object[] { kind });

    [Theory]
    [MemberData(nameof(Actions))]
    public void EveryActionRequiresConsentMasterAndItsOwnFlag(GhostActionKind kind)
    {
        var guard = new GhostGuard(0);
        var request = new GhostRequest(kind) { OnlineValue = GhostOnlineValue.True };
        var enabled = Snapshot();
        var decision = guard.Decide(enabled, request, 0);
        if (kind == GhostActionKind.SendMessage)
            Assert.Equal(new GhostDecision.ScheduleSend(15), decision);
        else Assert.Equal(GhostDecision.SuppressWithOk, decision);

        foreach (var snapshot in new[]
        {
            enabled with { Consent = null },
            enabled with { Consent = new(1, ConsentDecision.Disabled, null) },
            enabled with { Consent = new(1, ConsentDecision.Pending, null) },
            enabled with { Consent = new(0, ConsentDecision.Enabled, null) },
            enabled with { Consent = new(1, (ConsentDecision)42, null) },
            Snapshot(AllFlags with { Enabled = false }),
            Snapshot(new GhostSettings { Enabled = true }),
            new TauSettingsSnapshot()
        })
            Assert.Equal(GhostDecision.Allow, guard.Decide(snapshot, request, 0));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void FlagsDoNotSuppressUnrelatedActions(GhostActionKind kind)
    {
        var flags = new GhostSettings { Enabled = true };
        flags = kind switch
        {
            GhostActionKind.ViewMessages or GhostActionKind.ReadAllChatMentions or GhostActionKind.ReadAllForumTopicMentions
                => flags with { HideReadReceipts = true },
            GhostActionKind.OpenMessageContent => flags with { HideContentOpened = true },
            GhostActionKind.OpenStory => flags with { HideStories = true },
            GhostActionKind.SendChatAction => flags with { HideTyping = true },
            GhostActionKind.SetOnlineOption => flags with { HideOnline = true },
            _ => flags with { SendScheduledWithDelay = true }
        };
        var guard = new GhostGuard(0);
        foreach (var other in Enum.GetValues<GhostActionKind>())
        {
            var read = other is GhostActionKind.ViewMessages or GhostActionKind.ReadAllChatMentions or GhostActionKind.ReadAllForumTopicMentions;
            var sharedFlag = flags.HideReadReceipts && read;
            var decision = guard.Decide(Snapshot(flags), new(other) { OnlineValue = GhostOnlineValue.True }, 0);
            if (other == kind || sharedFlag) Assert.NotEqual(GhostDecision.Allow, decision);
            else Assert.Equal(GhostDecision.Allow, decision);
        }
    }

    [Theory]
    [InlineData(GhostOnlineValue.True, true)]
    [InlineData(GhostOnlineValue.Reset, true)] // OptionValueEmpty and null map here independently in the adapter.
    [InlineData(GhostOnlineValue.False, false)]
    [InlineData(GhostOnlineValue.Invalid, false)]
    public void OnlineResetLeaksAreBlockedButExplicitOfflineIsAlwaysAllowed(GhostOnlineValue value, bool suppressed)
    {
        var guard = new GhostGuard(0);
        var result = guard.Decide(Snapshot(), new(GhostActionKind.SetOnlineOption) { OnlineValue = value }, 0);
        Assert.Equal(suppressed ? GhostDecision.SuppressWithOk : GhostDecision.Allow, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForceReadCannotBypassReadSuppression(bool forceRead)
    {
        var guard = new GhostGuard(0);
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(Snapshot(),
            new(GhostActionKind.ViewMessages) { ChatId = 8, ForceRead = forceRead }, 0));
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    public void ChannelViewsHaveIndependentPolicy(bool channelView, bool hideReadReceipts, bool hideChannelViews, bool suppressed)
    {
        var snapshot = Snapshot(new GhostSettings
        {
            Enabled = true, HideReadReceipts = hideReadReceipts, HideChannelViews = hideChannelViews
        });
        var decision = new GhostGuard(0).Decide(snapshot, new(GhostActionKind.ViewMessages) { IsChannelView = channelView }, 0);
        Assert.Equal(suppressed ? GhostDecision.SuppressWithOk : GhostDecision.Allow, decision);
    }

    public static IEnumerable<object[]> ViewChats => new Chat[]
    {
        new() { Type = new ChatTypePrivate() },
        new() { Type = new ChatTypeBasicGroup() },
        new() { Type = new ChatTypeSupergroup { IsChannel = false } },
        new() { Type = new ChatTypeSecret() },
        null,
        new() { Type = new ChatTypeSupergroup { IsChannel = true } }
    }.Select((chat, index) => new object[] { chat, index == 5 });

    [Theory]
    [MemberData(nameof(ViewChats))]
    public void ChatHistorySuppressesOnlyChannelViewsWhenReadReceiptsAreEnabled(Chat chat, bool channel)
    {
        var view = new ViewMessages { ChatId = 8, MessageIds = new[] { 42L }, Source = new MessageSourceChatHistory(), ForceRead = true };
        var request = ClientService.CreateTauGhostViewRequest(view, chat);
        Assert.Equal(8, request.ChatId);
        Assert.Equal(42, request.ReadMessageId);
        Assert.True(request.ForceRead);
        Assert.Equal(channel, request.IsChannelView);
        var snapshot = Snapshot(new GhostSettings { Enabled = true, HideChannelViews = true, HideReadReceipts = false });
        Assert.Equal(channel ? GhostDecision.SuppressWithOk : GhostDecision.Allow, new GhostGuard(0).Decide(snapshot, request, 0));
        Assert.Equal(GhostDecision.SuppressWithOk, new GhostGuard(0).Decide(
            Snapshot(new GhostSettings { Enabled = true, HideReadReceipts = true }), request, 0));
    }

    public static IEnumerable<object[]> ChannelViewSources =>
        from chat in ViewChats
        from source in new MessageSource[]
        {
            new MessageSourceChatHistory(), new MessageSourceMessageThreadHistory(),
            new MessageSourceForumTopicHistory(), new MessageSourceDirectMessagesChatTopicHistory(),
            new MessageSourceOther(), null, new MessageSourceSearch()
        }
        select new[] { chat[0], source, (bool)chat[1] && source is not MessageSourceSearch };

    [Theory]
    [MemberData(nameof(ChannelViewSources))]
    public void ViewSourceClassificationRequiresAChannel(Chat chat, MessageSource source, bool channelView)
    {
        var request = ClientService.CreateTauGhostViewRequest(new ViewMessages { Source = source }, chat);
        Assert.Equal(channelView, request.IsChannelView);
    }

    [Fact]
    public void ReplyPermitIsExplicitScopedToChatAndWatermarkAndConsumedOnce()
    {
        var snapshot = Snapshot();
        var guard = new GhostGuard(0);
        var request = new GhostRequest(GhostActionKind.ViewMessages) { ChatId = 10, ReadMessageId = 100, ForceRead = true };
        var permit = guard.ArmReadOnReply(snapshot, 10, 100, 1000);
        Assert.NotNull(permit);
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot, request, 1001));
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot, request with { ChatId = 11 }, 1001, permit));
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot, request with { ReadMessageId = 101 }, 1001, permit));
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot, request with { ReadMessageId = 0 }, 1001, permit));
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot, new(GhostActionKind.ReadAllChatMentions), 1001, permit));
        Assert.Equal(GhostDecision.Allow, guard.Decide(snapshot, request, 1001, permit));
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot, request, 1002, permit));
    }

    [Fact]
    public void ReplyPermitDoesNotBypassChannelViewFlag()
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var permit = guard.ArmReadOnReply(snapshot, 10, 100, 0);
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(snapshot,
            new(GhostActionKind.ViewMessages) { ChatId = 10, ReadMessageId = 100, IsChannelView = true }, 1, permit));
    }

    [Theory]
    [InlineData(4999, false)]
    [InlineData(5000, true)]
    [InlineData(5001, true)]
    public void ReplyPermitExpiresAtShortTtl(long elapsed, bool expired)
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var permit = guard.ArmReadOnReply(snapshot, 10, 100, 1000);
        var result = guard.Decide(snapshot, new(GhostActionKind.ViewMessages) { ChatId = 10, ReadMessageId = 100 }, 1000 + elapsed, permit);
        Assert.Equal(expired ? GhostDecision.SuppressWithOk : GhostDecision.Allow, result);
    }

    [Fact]
    public async Task ConcurrentReadersCannotReuseSamePermit()
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var permit = guard.ArmReadOnReply(snapshot, 10, 100, 0);
        var request = new GhostRequest(GhostActionKind.ViewMessages) { ChatId = 10, ReadMessageId = 100 };
        var decisions = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => guard.Decide(snapshot, request, 1, permit))));
        Assert.Single(decisions, d => d == GhostDecision.Allow);
    }

    [Fact]
    public void ReplyPermitCannotCrossAccountOrClientGeneration()
    {
        var snapshot = Snapshot();
        var a = new GhostGuard(0);
        var b = new GhostGuard(0);
        var request = new GhostRequest(GhostActionKind.ViewMessages) { ChatId = 10, ReadMessageId = 100 };
        var permit = a.ArmReadOnReply(snapshot, 10, 100, 0);
        Assert.Equal(GhostDecision.SuppressWithOk, b.Decide(snapshot, request, 1, permit));
        a.Reset();
        Assert.Equal(GhostDecision.SuppressWithOk, a.Decide(snapshot, request, 1, permit));
    }

    [Fact]
    public void RevocationAndTurningOffReadOnReplyDisableExistingPermits()
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var permit = guard.ArmReadOnReply(snapshot, 10, 100, 0);
        var revoked = snapshot with { Consent = new(1, ConsentDecision.Disabled, null) };
        Assert.Null(guard.ArmReadOnReply(revoked, 10, 100, 0));
        Assert.Null(guard.ArmReadOnReply(Snapshot(AllFlags with { Enabled = false }), 10, 100, 0));
        var off = Snapshot(AllFlags with { ReadOnReply = false });
        Assert.Null(guard.ArmReadOnReply(off, 10, 100, 0));
        Assert.Null(guard.ArmReadOnReply(snapshot, 10, 0, 0));
        Assert.Equal(GhostDecision.SuppressWithOk, guard.Decide(off,
            new(GhostActionKind.ViewMessages) { ChatId = 10, ReadMessageId = 100 }, 1, permit));
        // Revocation disables Ghost suppression itself, too.
        Assert.Equal(GhostDecision.Allow, guard.Decide(revoked, new(GhostActionKind.ViewMessages), 1));
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, false)]
    public void SchedulingExcludesPreviewsSecretChatsAndExistingSchedules(bool preview, bool secret, bool scheduled, bool shouldSchedule)
    {
        var decision = new GhostGuard(0).Decide(Snapshot(), new(GhostActionKind.SendMessage)
        {
            OnlyPreview = preview, IsSecretChat = secret, IsAlreadyScheduled = scheduled
        }, 0);
        Assert.IsNotType<GhostDecision.Suppressed>(decision); // SendMessage must return its actual Message/Error.
        Assert.Equal(shouldSchedule ? new GhostDecision.ScheduleSend(15) : GhostDecision.Allow, decision);
    }

    [Theory]
    [InlineData(1800000000d)]
    [InlineData(1800000000.9d)]
    public void ScheduledDateHasMarginAboveTdlibImmediateCutoff(double serverNow)
    {
        var date = GhostGuard.ScheduledDate(serverNow, 15);
        Assert.True(date > serverNow + 12);
        Assert.True(date > serverNow + 4 + 10); // Four seconds of clock/queue jitter.
        Assert.InRange(date - serverNow, 15d, 16d);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void SchedulingRejectsUnknownServerTime(double now) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => GhostGuard.ScheduledDate(now, 15));

    [Fact]
    public void SchedulingDoesNotOverflowOrAcceptUnsafeDelay()
    {
        Assert.Throws<OverflowException>(() => GhostGuard.ScheduledDate(int.MaxValue, 15));
        Assert.Throws<ArgumentOutOfRangeException>(() => GhostGuard.ScheduledDate(1800000000, 12));
    }

    [Theory]
    [InlineData(-1999999999999, true)]
    [InlineData(-2000000000001, true)]
    [InlineData(-1997852516353, true)]
    [InlineData(-2002147483648, true)]
    [InlineData(-2000000000000, false)]
    [InlineData(-1997852516352, false)]
    [InlineData(-2002147483649, false)]
    [InlineData(-1000000000123, false)]
    [InlineData(0, false)]
    [InlineData(123, false)]
    public void ColdCacheSecretChatDetectionCoversBothSignsOfSecretId(long chatId, bool secret) =>
        Assert.Equal(secret, GhostGuard.IsSecretChatId(chatId));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1234567890123)]
    public void AccountKeysIncludingZeroWorkBeforeMyIdIsAvailable(long key)
    {
        var snapshot = Snapshot(accountKey: key);
        var request = new GhostRequest(GhostActionKind.SendChatAction);
        Assert.Equal(GhostDecision.SuppressWithOk, new GhostGuard(key).Decide(snapshot, request, 0));
        Assert.Equal(GhostDecision.Allow, new GhostGuard(key + 1).Decide(snapshot, request, 0));
        Assert.Equal(new GhostSettings(), snapshot.GetGhostSettings(key + 1));
    }

    [Fact]
    public void TwoAccountsKeepIndependentFlagsAndTimerTickets()
    {
        var snapshot = Snapshot() with
        {
            PerAccountGhostSettings = Snapshot().PerAccountGhostSettings.Add(1, AllFlags with { HideTyping = false })
        };
        var a = new GhostGuard(0);
        var b = new GhostGuard(1);
        Assert.Equal(GhostDecision.SuppressWithOk, a.Decide(snapshot, new(GhostActionKind.SendChatAction), 0));
        Assert.Equal(GhostDecision.Allow, b.Decide(snapshot, new(GhostActionKind.SendChatAction), 0));
        var ticket = a.PlanAutoOffline(snapshot, 0);
        var bTicket = b.PlanAutoOffline(snapshot, 0);
        Assert.False(b.TryConsumeAutoOffline(ticket, snapshot, 5000));
        Assert.True(b.TryConsumeAutoOffline(bTicket, snapshot, 5000));
        Assert.True(a.TryConsumeAutoOffline(ticket, snapshot, 5000));
    }

    [Fact]
    public void AutoOfflineResetsDeadlineRejectsEarlyStaleAndDuplicateCallbacks()
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var old = guard.PlanAutoOffline(snapshot, 1000);
        Assert.Equal(6000, old.DueAtMilliseconds);
        var current = guard.PlanAutoOffline(snapshot, 4000);
        Assert.Equal(9000, current.DueAtMilliseconds);
        Assert.False(guard.TryConsumeAutoOffline(old, snapshot, 9000));
        Assert.False(guard.TryConsumeAutoOffline(current, snapshot, 8999));
        Assert.True(guard.TryConsumeAutoOffline(current, snapshot, 9000));
        Assert.False(guard.TryConsumeAutoOffline(current, snapshot, 9001));
    }

    [Theory]
    [InlineData("consent")]
    [InlineData("master")]
    [InlineData("online")]
    [InlineData("delay")]
    [InlineData("missing-account")]
    public void AutoOfflineRechecksEveryGateAtCallbackAndDropsRevokedWork(string gate)
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var ticket = guard.PlanAutoOffline(snapshot, 0);
        var revoked = gate switch
        {
            "consent" => snapshot with { Consent = new(1, ConsentDecision.Disabled, null) },
            "master" => Snapshot(AllFlags with { Enabled = false }),
            "online" => Snapshot(AllFlags with { HideOnline = false }),
            "delay" => Snapshot(AllFlags with { AutoOfflineDelaySeconds = 0 }),
            _ => Snapshot(accountKey: 1)
        };
        Assert.False(guard.TryConsumeAutoOffline(ticket, revoked, 5000));
        Assert.False(guard.TryConsumeAutoOffline(ticket, snapshot, 5001));
        Assert.Null(guard.PlanAutoOffline(revoked, 6000));
    }

    [Fact]
    public void CloseLogoutAndRestartInvalidateDelayedWork()
    {
        var guard = new GhostGuard(0);
        var snapshot = Snapshot();
        var ticket = guard.PlanAutoOffline(snapshot, 0);
        guard.Reset();
        Assert.False(guard.TryConsumeAutoOffline(ticket, snapshot, 5000));
        var next = guard.PlanAutoOffline(snapshot, 5001);
        Assert.True(guard.TryConsumeAutoOffline(next, snapshot, 10001));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(300, 300)]
    [InlineData(301, 300)]
    public void OfflineDelayIsClamped(int value, int expected)
    {
        Assert.Equal(5, new GhostSettings().AutoOfflineDelaySeconds);
        Assert.Equal(expected, new GhostSettings { AutoOfflineDelaySeconds = value }.AutoOfflineDelaySeconds);
    }

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"HideOnline\":true}", true)]
    [InlineData("{\"Enabled\":false,\"HideOnline\":true}", false)]
    [InlineData("{\"HideOnline\":true,\"Enabled\":false}", false)]
    [InlineData("{\"HideStories\":true}", false)]
    public void LegacyFlagsMigrateButExplicitMasterOffWinsAndRoundTrips(string json, bool active)
    {
        // Use the source-generated context, as in production with reflection disabled.
        var ghost = JsonSerializer.Deserialize(json, TauSettingsJsonContext.Default.GhostSettings);
        Assert.Equal(active, ghost.Enabled);
        var snapshot = Snapshot(ghost);
        Assert.Equal(active, snapshot.GetGhostSettings(0).Enabled);
        var encoded = JsonSerializer.Serialize(ghost, TauSettingsJsonContext.Default.GhostSettings);
        var reloaded = JsonSerializer.Deserialize(encoded, TauSettingsJsonContext.Default.GhostSettings);
        Assert.Equal(ghost, reloaded);
        Assert.Equal(ghost.GetHashCode(), reloaded.GetHashCode());
        Assert.Equal(new GhostSettings(), Snapshot(AllFlags with { Enabled = false }).GetGhostSettings(0));
    }

    [Fact]
    public void AdapterRetainsCriticalTransportAndLifecycleBoundaries()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Telegram", "Services", "ClientService.Tau.cs")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var adapter = File.ReadAllText(Path.Combine(directory.FullName, "Telegram", "Services", "ClientService.Tau.cs"));
        Assert.Contains("null or OptionValueEmpty => GhostOnlineValue.Reset", adapter);
        Assert.Contains("boolean.Value ? GhostOnlineValue.True : GhostOnlineValue.False", adapter);
        Assert.Contains("ViewMessages view => CreateTauGhostViewRequest(view, TryGetChat(view.ChatId, out var chat) ? chat : null)", adapter);
        Assert.Contains("Interlocked.Exchange(ref completed, 1)", adapter);
        Assert.Contains("generation == _tauGhost.Generation", adapter);
        Assert.Contains("UpdateMessageSendSucceeded", adapter);
        Assert.Contains("_tauGhost.TryConsumeAutoOffline(ticket, TauSettings.Current", adapter);
        var upstream = File.ReadAllText(Path.Combine(directory.FullName, "Telegram", "Services", "ClientService.cs"));
        Assert.True(upstream.IndexOf("InitializeTauGhost();") < upstream.IndexOf("_client = new Client(this);"));
        Assert.Equal(3, upstream.Split("StopTauGhost(").Length - 1);
        var options = File.ReadAllText(Path.Combine(directory.FullName, "Telegram", "Services", "OptionsService.cs"));
        Assert.True(options.IndexOf("value = _clientService is ClientService tau") < options.IndexOf("_online = value;"));
    }
}
