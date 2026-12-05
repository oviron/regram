using System;
using System.Globalization;
using Telegram.Tau.Core;
using Telegram.Tau.Themes;
using Xunit;

#nullable enable

namespace Regram.Tests;

public class Phase2SafeFeaturesTests
{
    [Theory]
    [InlineData(123456L, "123456")]
    [InlineData(0L, "0")]
    [InlineData(long.MaxValue, "9223372036854775807")]
    [InlineData(long.MinValue, "-9223372036854775808")]
    public void UserIdsUseInvariantDecimal(long id, string expected)
    {
        Assert.Equal(expected, TauFormatters.FormatBotApiUserId(id));
        Assert.Equal(expected, TauFormatters.FormatBotApiChatId(id, TauPeerKind.User));
    }

    [Theory]
    [InlineData(123L, "-123")]
    [InlineData(-123L, "-123")]
    [InlineData(long.MaxValue, "-9223372036854775807")]
    [InlineData(long.MinValue, "-9223372036854775808")]
    public void BasicGroupIdsArePrefixedOnlyOnce(long id, string expected)
    {
        Assert.Equal(expected, TauFormatters.FormatBotApiBasicGroupId(id));
        Assert.Equal(expected, TauFormatters.FormatBotApiChatId(id, TauPeerKind.BasicGroup));
    }

    [Theory]
    [InlineData(0L, "-1000000000000")]
    [InlineData(123L, "-1000000000123")]
    [InlineData(123456789L, "-1000123456789")]
    [InlineData(1234567890L, "-1001234567890")]
    [InlineData(999999999999L, "-1999999999999")]
    [InlineData(-100123L, "-100123")]
    [InlineData(-1001234567890L, "-1001234567890")]
    [InlineData(-123L, "-123")]
    [InlineData(long.MaxValue, "-9223373036854775807")]
    [InlineData(long.MinValue, "-9223372036854775808")]
    public void SupergroupAndChannelIdsArePrefixedOnlyOnce(long id, string expected)
    {
        Assert.Equal(expected, TauFormatters.FormatBotApiSupergroupId(id));
        Assert.Equal(expected, TauFormatters.FormatBotApiChatId(id, TauPeerKind.Supergroup));
    }

    [Theory]
    [InlineData(123L)]
    [InlineData(-2000000000123L)]
    public void SecretChatsHaveNoBotApiId(long id)
    {
        Assert.Null(TauFormatters.FormatBotApiChatId(id, TauPeerKind.SecretChat));
    }

    [Fact]
    public void UnknownPeerKindIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TauFormatters.FormatBotApiChatId(-123, (TauPeerKind)99));
    }

    [Theory]
    [InlineData(1, "DC 1")]
    [InlineData(5, "DC 5")]
    [InlineData(int.MaxValue, "DC 2147483647")]
    [InlineData(0, "")]
    [InlineData(-1, "")]
    [InlineData(int.MinValue, "")]
    public void DcLabelsOmitUnavailableIds(int dcId, string expected)
    {
        Assert.Equal(expected, TauFormatters.FormatDcLabel(dcId));
    }

    [Theory]
    [InlineData(13, 5, 9, true, true, "13:05:09")]
    [InlineData(13, 5, 9, false, true, "13:05")]
    [InlineData(13, 5, 9, true, false, "1:05:09 PM")]
    [InlineData(13, 5, 9, false, false, "1:05 PM")]
    [InlineData(0, 0, 0, true, true, "00:00:00")]
    [InlineData(0, 0, 0, false, true, "00:00")]
    [InlineData(0, 0, 0, true, false, "12:00:00 AM")]
    [InlineData(0, 0, 0, false, false, "12:00 AM")]
    [InlineData(12, 0, 0, true, false, "12:00:00 PM")]
    [InlineData(12, 0, 0, false, false, "12:00 PM")]
    [InlineData(3, 5, 9, true, true, "03:05:09")]
    [InlineData(3, 5, 9, false, false, "3:05 AM")]
    public void MessageTimeRespectsClockAndSeconds(int hour, int minute, int second,
        bool includeSeconds, bool use24Hour, string expected)
    {
        // A nonzero offset ensures the supplied local clock is not converted to UTC.
        var localTime = new DateTimeOffset(2026, 12, 5, hour, minute, second, TimeSpan.FromHours(3));
        Assert.Equal(expected, TauFormatters.FormatMessageTime(localTime, includeSeconds, use24Hour,
            CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ExplicitAndDefaultCultureAreHonoredWithoutChangingNumericIds()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.TimeSeparator = ".";
        culture.DateTimeFormat.PMDesignator = "afternoon";
        culture.NumberFormat.NegativeSign = "minus";
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            var time = new DateTimeOffset(2026, 12, 5, 13, 5, 9, TimeSpan.Zero);
            Assert.Equal("1.05.09 afternoon", TauFormatters.FormatMessageTime(time, true, false, culture));
            Assert.Equal("1.05 afternoon", TauFormatters.FormatMessageTime(time, false, false));
            Assert.Equal("13.05.09", TauFormatters.FormatMessageTime(time, true, true, null));
            Assert.Equal("1:05 PM", TauFormatters.FormatMessageTime(time, false, false, CultureInfo.InvariantCulture));
            Assert.Equal("-123", TauFormatters.FormatBotApiUserId(-123));
            Assert.Equal("-123", TauFormatters.FormatBotApiBasicGroupId(-123));
            Assert.Equal("-100123", TauFormatters.FormatBotApiSupergroupId(-100123));
            Assert.Equal("DC 5", TauFormatters.FormatDcLabel(5));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(int.MinValue, false, 3)]
    [InlineData(-1, false, 3)]
    [InlineData(0, false, 3)]
    [InlineData(1, false, 4)]
    [InlineData(7, false, 10)]
    [InlineData(8, false, 11)]
    [InlineData(int.MinValue, true, 10)]
    [InlineData(-1, true, 10)]
    [InlineData(0, true, 10)]
    [InlineData(1, true, 11)]
    [InlineData(7, true, 17)]
    [InlineData(8, true, 18)]
    [InlineData(20, true, 30)]
    public void AccountLimitsMatchUpstreamOrExtendedPolicy(int premiumCount, bool extended, int expected)
    {
        Assert.Equal(3, TauAccountLimit.DefaultBaseLimit);
        Assert.Equal(10, TauAccountLimit.ExtendedMinimumLimit);
        Assert.Equal(expected, TauAccountLimit.GetMaxAccounts(premiumCount, extended));
        Assert.True(TauAccountLimit.CanAddAccount(0, premiumCount, extended));
        Assert.True(TauAccountLimit.CanAddAccount(expected - 1, premiumCount, extended));
        Assert.False(TauAccountLimit.CanAddAccount(expected, premiumCount, extended));
        Assert.False(TauAccountLimit.CanAddAccount(expected + 1, premiumCount, extended));
    }

    [Theory]
    [InlineData(0x000000u, 0.0)]
    [InlineData(0xFFFFFFu, 1.0)]
    [InlineData(0xFF0000u, 0.2126)]
    [InlineData(0x00FF00u, 0.7152)]
    [InlineData(0x0000FFu, 0.0722)]
    [InlineData(0x0A0A0Au, 0.003035269835488375)]
    [InlineData(0x0B0B0Bu, 0.003346535763899161)]
    [InlineData(0x808080u, 0.21586050011389926)]
    public void RelativeLuminanceUsesSrgbLinearizationAndChannelWeights(uint rgb, double expected)
    {
        Assert.Equal(expected, TauOledState.RelativeLuminance(rgb), precision: 12);
    }

    [Fact]
    public void OledPaletteMatchesRoadmap()
    {
        Assert.Equal("#000000", TauOledState.OledBackgroundHex);
        Assert.Equal("#0E0E10", TauOledState.OledSurfacePrimaryHex);
        Assert.Equal("#16161A", TauOledState.OledSurfaceSecondaryHex);
        Assert.Equal(4.5, TauOledState.MinWcagContrastRatio);
    }

    [Theory]
    [InlineData(0xFFFFFFu, 0x000000u, 21.0)]
    [InlineData(0x000000u, 0x000000u, 1.0)]
    [InlineData(0xFFFFFFu, 0xFFFFFFu, 1.0)]
    [InlineData(0xFF0000u, 0x000000u, 5.252)]
    public void ContrastHasKnownValuesAndIsSymmetric(uint first, uint second, double expected)
    {
        Assert.Equal(expected, TauOledState.ComputeContrastRatio(first, second), precision: 10);
        Assert.Equal(expected, TauOledState.ComputeContrastRatio(second, first), precision: 10);
    }

    [Theory]
    [InlineData(0xFFFFFFu, 0x000000u, true)]
    [InlineData(0xE4E4E7u, 0x16161Au, true)]
    [InlineData(0xE4E4E7u, 0x0E0E10u, true)]
    [InlineData(0x767676u, 0xFFFFFFu, true)]
    [InlineData(0x777777u, 0xFFFFFFu, false)]
    [InlineData(0x16161Au, 0x000000u, false)]
    [InlineData(0xFFFFFFu, 0xFFFFFFu, false)]
    public void WcagAARequiresFourPointFiveToOne(uint foreground, uint background, bool expected)
    {
        Assert.Equal(expected, TauOledState.MeetsWcagAA(foreground, background));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{\"theme\":\"custom\",\"background\":\"#123456\"}")]
    public void OledSavesLocksAndRestoresWithoutMutatingInput(string? theme)
    {
        var original = new TauSettingsSnapshot
        {
            ShowBotApiIdInProfile = true,
            ShowDcInProfile = true,
            HideStoriesInChatList = true,
            EnableExtendedAccountLimit = true,
        };
        Assert.True(TauOledState.CanChangeTheme(original));
        Assert.False(TauOledState.ShouldDisableBackdropAndWallpapers(original));

        var enabled = TauOledState.EnableOled(original, theme);
        Assert.Equal(original with { OledModeEnabled = true, OledPreviousThemeSnapshot = theme }, enabled);
        Assert.False(original.OledModeEnabled);
        Assert.Null(original.OledPreviousThemeSnapshot);
        Assert.False(TauOledState.CanChangeTheme(enabled));
        Assert.True(TauOledState.ShouldDisableBackdropAndWallpapers(enabled));

        var repeated = TauOledState.EnableOled(enabled, "OLED theme must not replace original");
        Assert.Equal(enabled, repeated);

        var (disabled, restored) = TauOledState.DisableOled(repeated);
        Assert.Equal(theme, restored);
        Assert.Equal(original, disabled);
        Assert.True(enabled.OledModeEnabled);
        Assert.Equal(theme, enabled.OledPreviousThemeSnapshot);
        Assert.True(TauOledState.CanChangeTheme(disabled));
        Assert.False(TauOledState.ShouldDisableBackdropAndWallpapers(disabled));

        var (disabledAgain, restoredAgain) = TauOledState.DisableOled(disabled);
        Assert.Equal(disabled, disabledAgain);
        Assert.Null(restoredAgain);

        var next = TauOledState.EnableOled(disabledAgain, "new theme");
        Assert.Equal("new theme", TauOledState.DisableOled(next).ThemeToRestore);
    }

    [Fact]
    public void EnablingFromDisabledReplacesAStaleSnapshot()
    {
        var current = new TauSettingsSnapshot { OledPreviousThemeSnapshot = "stale theme" };
        var enabled = TauOledState.EnableOled(current, "current theme");
        Assert.Equal("current theme", enabled.OledPreviousThemeSnapshot);
        Assert.Equal("stale theme", current.OledPreviousThemeSnapshot);
    }
}
