// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

#nullable enable

namespace Telegram.Tau.Core
{
    public sealed record TauReleaseAsset(string Name, string BrowserDownloadUrl);

    public sealed class TauRelease
    {
        public string TagName { get; set; } = "";
        public string HtmlUrl { get; set; } = "";
        public bool Draft { get; set; }
        public bool Prerelease { get; set; }
        public string? Body { get; set; }
        public TauReleaseAsset[] Assets { get; set; } = [];
    }

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
    [JsonSerializable(typeof(TauRelease))]
    internal partial class TauReleaseJsonContext : JsonSerializerContext { }

    public static class TauUpdateChecker
    {
        public static TauRelease? ParseRelease(string json)
        {
            var release = JsonSerializer.Deserialize(json, TauReleaseJsonContext.Default.TauRelease)
                ?? throw new JsonException("Missing release.");
            if (release.Draft) return null;

            if (!TryParseVersion(release.TagName, out _, out _))
                throw new JsonException("Missing or invalid release version.");

            release.Assets ??= [];
            if (release.Assets.Any(asset => string.IsNullOrWhiteSpace(asset?.Name)))
                throw new JsonException("Missing release asset name.");

            return release;
        }

        public static bool IsNewerVersion(string currentVersion, string releaseTag) =>
            IsNewerVersion(currentVersion, releaseTag, out _);

        internal static bool IsNewerVersion(string currentVersion, string releaseTag, out Version release)
        {
            if (!TryParseVersion(releaseTag, out release, out var releaseSuffix)
                || !TryParseVersion(currentVersion, out var current, out var currentSuffix))
                return false;

            var order = release.CompareTo(current);
            if (order != 0) return order > 0;
            if (currentSuffix.Length == 0) return false;
            if (releaseSuffix.Length == 0) return true;

            // SemVer compares numeric prerelease identifiers numerically, before text.
            for (int i = 0; i < Math.Min(currentSuffix.Length, releaseSuffix.Length); i++)
            {
                var left = releaseSuffix[i];
                var right = currentSuffix[i];
                var leftNumber = left.All(char.IsAsciiDigit);
                var rightNumber = right.All(char.IsAsciiDigit);
                if (leftNumber != rightNumber) return rightNumber;
                if (leftNumber && left.Length != right.Length) return left.Length > right.Length;
                order = string.CompareOrdinal(left, right);
                if (order != 0) return order > 0;
            }
            return releaseSuffix.Length > currentSuffix.Length;
        }

        private static bool TryParseVersion(string tag, out Version version, out string[] suffix)
        {
            version = new Version();
            suffix = [];
            if (string.IsNullOrWhiteSpace(tag)) return false;

            tag = tag.Trim().Split('+', 2)[0];
            if (tag.StartsWith('v') || tag.StartsWith('V')) tag = tag[1..];
            var parts = tag.Split('-', 2);
            if (parts.Length == 2)
            {
                suffix = parts[1].Split('.');
                if (suffix.Any(id => id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
                    return false;
            }

            if (!Version.TryParse(parts[0], out var numeric)) return false;
            // A three-part tag and its four-part MSIX version with revision zero are equal.
            version = new Version(numeric.Major, numeric.Minor, Math.Max(0, numeric.Build), Math.Max(0, numeric.Revision));
            return true;
        }

        public static TauReleaseAsset? SelectAsset(IEnumerable<TauReleaseAsset> assets, string architecture)
        {
            TauReleaseAsset? package = null;
            TauReleaseAsset? neutral = null;
            foreach (var asset in assets)
            {
                var bundle = asset.Name.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase);
                if (!bundle && !asset.Name.EndsWith(".msix", StringComparison.OrdinalIgnoreCase)) continue;

                var parts = asset.Name.ToLowerInvariant().Split('.', '-', '_', '+', ' ');
                if (parts.Contains(architecture, StringComparer.OrdinalIgnoreCase))
                {
                    if (bundle) return asset;
                    package ??= asset;
                }
                else if (bundle && !parts.Any(part => part is "arm64" or "x64" or "x86" or "arm"))
                {
                    neutral ??= asset;
                }
            }
            return package ?? neutral;
        }

        public static TauReleaseAsset? SelectChecksums(IEnumerable<TauReleaseAsset> assets) =>
            assets.SingleOrDefault(asset => asset.Name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase));

        public static bool VerifySha256(byte[] bytes, string sha256SumsContent, string fileName)
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return VerifySha256(stream, sha256SumsContent, fileName);
        }

        public static bool VerifySha256(Stream stream, string sha256SumsContent, string fileName)
        {
            if (string.IsNullOrWhiteSpace(sha256SumsContent) || string.IsNullOrWhiteSpace(fileName)) return false;

            string? expected = null;
            using var reader = new StringReader(sha256SumsContent.TrimStart('\uFEFF'));
            while (reader.ReadLine() is { } line)
            {
                var fields = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 2) continue;
                var name = fields[1];
                if (name.StartsWith('*')) name = name[1..];
                if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                if (!name.Equals(fileName, StringComparison.Ordinal)) continue;

                // Missing, malformed and ambiguous entries must all block the launch.
                if (expected != null || fields[0].Length != 64) return false;
                expected = fields[0];
            }
            return expected != null && expected.Equals(Convert.ToHexString(SHA256.HashData(stream)), StringComparison.OrdinalIgnoreCase);
        }
    }
}
