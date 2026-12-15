using System;
using System.IO;
using System.Text.Json;
using Telegram.Tau.Core;
using Xunit;

namespace Regram.Tests;

public class TauUpdateCheckerTests
{
    [Fact]
    public void ReadsReleaseAndDownloadsWithGeneratedMetadata()
    {
        var release = TauUpdateChecker.ParseRelease("""
            {
              "tag_name": "v13.3.0-r1", "draft": false, "prerelease": true,
              "html_url": "https://github.com/oviron/regram/releases/tag/v13.3.0-r1",
              "body": "Release notes", "id": 123,
              "assets": [
                {"name":"Regram_x64.msix", "browser_download_url":"https://example.org/package"},
                {"name":"SHA256SUMS", "browser_download_url":"https://example.org/sums"}
              ]
            }
            """);

        Assert.False(JsonSerializer.IsReflectionEnabledByDefault);
        Assert.Equal("v13.3.0-r1", release.TagName);
        Assert.False(release.Draft);
        Assert.True(release.Prerelease);
        Assert.Equal("Release notes", release.Body);
        Assert.Equal("https://github.com/oviron/regram/releases/tag/v13.3.0-r1", release.HtmlUrl);
        Assert.Equal("https://example.org/package", TauUpdateChecker.SelectAsset(release.Assets, "x64").BrowserDownloadUrl);
        Assert.Equal("https://example.org/sums", TauUpdateChecker.SelectChecksums(release.Assets).BrowserDownloadUrl);
    }

    [Fact]
    public void AcceptsSourceReleasesAndIgnoresDrafts()
    {
        var source = TauUpdateChecker.ParseRelease("""{"tag_name":"v0.2.0","body":null}""");
        Assert.Empty(source.Assets);
        Assert.Null(TauUpdateChecker.SelectAsset(source.Assets, "arm64"));
        Assert.Null(TauUpdateChecker.SelectChecksums(source.Assets));
        Assert.Null(TauUpdateChecker.ParseRelease("""{"tag_name":"v2.0.0","draft":true}"""));
        Assert.Throws<JsonException>(() => TauUpdateChecker.ParseRelease("{}"));
        Assert.Throws<JsonException>(() => TauUpdateChecker.ParseRelease("""{"tag_name":"nightly"}"""));
    }

    [Theory]
    [InlineData("13.2.0.14750", "v13.2.0", false)]
    [InlineData("v13.2.0", "13.2.0.14750", true)]
    [InlineData("13.2.0.14750", "v13.3.0", true)]
    [InlineData("13.2.0", "v13.3.0-r1", true)]
    [InlineData("v0.1.0", "v0.1.0-preview.1", false)]
    [InlineData("v0.1.0-preview.1", "v0.1.0", true)]
    [InlineData("0.1.0-preview.2", "v0.1.0-preview.10", true)]
    [InlineData("0.1.0-preview.10", "v0.1.0-preview.2", false)]
    [InlineData("0.1.0-preview", "v0.1.0-preview.1", true)]
    [InlineData("0.1.0", "0.2.0", true)]
    [InlineData("0.2.0", "v0.2.0.0+build.9", false)]
    [InlineData("1.10.0", "v1.9.9", false)]
    [InlineData("1.2.3", "nightly", false)]
    [InlineData("unknown", "v1.2.3", false)]
    public void ComparesVersions(string current, string tag, bool newer)
    {
        Assert.Equal(newer, TauUpdateChecker.IsNewerVersion(current, tag));
    }

    [Fact]
    public void PrefersMatchingInstallerAndFallsBackOnlyToNeutralBundles()
    {
        TauReleaseAsset[] assets =
        [
            new("Regram-x86.msixbundle", ""),
            new("Regram.msix", ""),
            new("Regram-x64.msix.sha256", ""),
            new("Regram_1.2.3.msixbundle", ""),
            new("Regram_x64.msix", ""),
            new("Regram.ARM64.MSIXBUNDLE", ""),
            new("Regram-x64.msixbundle", "")
        ];
        Assert.Null(TauUpdateChecker.SelectAsset(assets[..3], "x64"));
        Assert.Same(assets[3], TauUpdateChecker.SelectAsset(assets[..5], "arm64"));
        Assert.Same(assets[4], TauUpdateChecker.SelectAsset(assets[..6], "X64"));
        Assert.Same(assets[5], TauUpdateChecker.SelectAsset(assets, "arm64"));
        Assert.Same(assets[6], TauUpdateChecker.SelectAsset(assets, "x64"));
        Assert.Null(TauUpdateChecker.SelectAsset([new("Regram ARM64.msixbundle", "")], "x64"));
    }

    [Fact]
    public void RequiresOneMatchingChecksumForTheExactFile()
    {
        const string digest = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        const string name = "Regram x64.msix";
        var sums = $"{new string('0', 64)}  arm64.msix\r\n{digest}  {name}\n";
        var bytes = "abc"u8.ToArray();
        using var stream = new MemoryStream(bytes);
        Assert.True(TauUpdateChecker.VerifySha256(stream, sums, name));
        Assert.True(TauUpdateChecker.VerifySha256(bytes, $"{digest.ToUpperInvariant()} *{name}", name));
        Assert.False(TauUpdateChecker.VerifySha256("xyz"u8.ToArray(), sums, name));
        Assert.False(TauUpdateChecker.VerifySha256(bytes, sums, "x64.msix"));
        Assert.False(TauUpdateChecker.VerifySha256(bytes, sums + sums, name));
        Assert.False(TauUpdateChecker.VerifySha256(bytes, $"invalid  {name}", name));
        Assert.False(TauUpdateChecker.VerifySha256(bytes, "", name));
    }

    [Fact]
    public void OldSettingsEnableChecksAndExplicitOptOutSurvivesReload()
    {
        var type = TauSettingsJsonContext.Default.TauSettingsSnapshot;
        var settings = JsonSerializer.Deserialize("{}", type);
        Assert.True(settings.CheckGitHubUpdates);
        var saved = JsonSerializer.Serialize(settings with { CheckGitHubUpdates = false }, type);
        Assert.False(JsonSerializer.Deserialize(saved, type).CheckGitHubUpdates);
    }
}
