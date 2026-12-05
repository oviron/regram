// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

#nullable enable

namespace Telegram.Tau.Core
{
    public sealed record KeptMediaEntry(long AccountKey, long ChatId, long MessageId, bool IsSecretChat,
        string RelativePath, TauCopyItem Content);
    public sealed record KeptMediaIndex(long AccountKey, string Owner, KeptMediaEntry[] Entries);

    /// <summary>Account lifetime and all storage are serialized on this private lock, never the Ghost lock.</summary>
    public sealed class ViewOnceKeeper
    {
        private readonly object _sync = new();
        private readonly string _root;
        private readonly long _accountKey;
        private readonly Func<TauSettingsSnapshot> _settings;
        private readonly string _owner;
        private readonly Dictionary<(long, long), KeptMediaEntry> _entries = new();
        private bool _closed;

        public ViewOnceKeeper(string keptRoot, long accountKey, Func<TauSettingsSnapshot> settings, string owner = "")
        {
            _accountKey = accountKey;
            _settings = settings;
            _owner = owner;
            _root = Path.GetFullPath(Path.Combine(keptRoot, accountKey.ToString(CultureInfo.InvariantCulture)));
            CheckAncestors(_root);
            Directory.CreateDirectory(_root);
            CheckAncestors(_root);
            var index = ResolveRelativePath("index.json");
            if (!File.Exists(index)) return;
            KeptMediaIndex stored;
            using (var stream = new FileStream(index, FileMode.Open, FileAccess.Read, FileShare.Read))
                stored = JsonSerializer.Deserialize(stream, ViewOnceKeeperJsonContext.Default.KeptMediaIndex)
                    ?? throw new JsonException("Missing Kept index");
            if (stored.AccountKey != accountKey) throw new JsonException("Invalid Kept account identity");
            if (stored.Owner != owner)
            {
                // A reused Session.Id must never resolve the previous login's files.
                foreach (var file in Directory.EnumerateFiles(_root)) File.Delete(ResolveRelativePath(Path.GetFileName(file)));
                return;
            }
            foreach (var entry in stored.Entries)
            {
                if (entry.AccountKey != accountKey || entry.Content.ChatId != entry.ChatId || entry.Content.MessageId != entry.MessageId)
                    throw new JsonException("Invalid Kept account/message identity");
                if (File.Exists(ResolveRelativePath(entry.RelativePath))) _entries.Add((entry.ChatId, entry.MessageId), entry);
            }
        }

        public static bool IsViewOnceEligible(TauSettingsSnapshot snapshot, bool isSecretChat) =>
            snapshot.DangerousFeaturesAllowed && snapshot.IgnoreViewOnceMedia
                && (!isSecretChat || snapshot.IgnoreViewOnceInSecretChats);

        // Null means unknown metadata and never authorizes retaining content.
        public static bool CanRetain(TauSettingsSnapshot snapshot, bool? isSecretChat) =>
            isSecretChat.HasValue && IsViewOnceEligible(snapshot, isSecretChat.Value);

        public static bool IsViewOnce(bool contentIsSecret, bool immediately, bool timer) => contentIsSecret || immediately || timer;
        public static bool ShouldSuppressOpen(bool ghostSuppresses, bool keeperEligible) => ghostSuppresses || keeperEligible;

        /// <summary>Leaf names only. Check every ancestor, including existing parents of the root.</summary>
        public string ResolveRelativePath(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || Path.IsPathRooted(name)
                || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name != name.TrimEnd('.', ' ')
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("Invalid Kept filename");
            var full = Path.GetFullPath(Path.Combine(_root, name));
            if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Kept path escapes account root");
            CheckAncestors(full);
            return full;
        }

        private static void CheckAncestors(string path)
        {
            for (string? current = path; current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Reparse points are forbidden in Kept paths");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        public KeptMediaEntry Preserve(TauCopyItem content, bool? isSecretChat)
        {
            lock (_sync)
            {
                if (_closed || !CanRetain(_settings(), isSecretChat)) throw new InvalidOperationException("Keeper policy is disabled or account closed");
                if (_entries.TryGetValue((content.ChatId, content.MessageId), out var existing)) return existing;
                if (content.Kind == TauCopyKind.Text) throw new NotSupportedException("View-once must contain media");
                ForwardAsCopyBuilder.Validate(content);
                // Source paths come from TDLib, never the persistent index. Reject ADS/reparse sources too.
                var source = Path.GetFullPath(content.LocalPath!);
                if (source.Length > 2 && source[2..].Contains(':')) throw new IOException("ADS source is forbidden");
                CheckAncestors(source);
                var name = Guid.NewGuid().ToString("N") + ".media";
                var final = ResolveRelativePath(name);
                var temp = ResolveRelativePath(Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                        if (output.Length != input.Length || (content.Size > 0 && output.Length != content.Size))
                            throw new IOException("Incomplete Kept copy");
                        output.Flush(true);
                    }
                    if (_closed || !CanRetain(_settings(), isSecretChat)) throw new InvalidOperationException("Keeper policy revoked during copy");
                    CheckAncestors(temp);
                    CheckAncestors(final);
                    File.Move(temp, final); // Exclusive, same-directory atomic publication.
                    var entry = new KeptMediaEntry(_accountKey, content.ChatId, content.MessageId, isSecretChat!.Value,
                        name, content with { LocalPath = null });
                    var next = _entries.Values.Append(entry).ToArray();
                    WriteIndex(next);
                    _entries.Add((content.ChatId, content.MessageId), entry);
                    return entry;
                }
                catch
                {
                    File.Delete(temp);
                    File.Delete(final);
                    throw;
                }
            }
        }

        private void WriteIndex(KeptMediaEntry[] entries)
        {
            var temp = ResolveRelativePath(Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new KeptMediaIndex(_accountKey, _owner, entries), ViewOnceKeeperJsonContext.Default.KeptMediaIndex);
                    stream.Flush(true);
                }
                var index = ResolveRelativePath("index.json");
                File.Move(temp, index, true);
            }
            finally { File.Delete(temp); }
        }

        public (KeptMediaEntry Entry, string Path)? Resolve(long chatId, long messageId)
        {
            lock (_sync)
            {
                if (_closed || !_entries.TryGetValue((chatId, messageId), out var entry)
                    || !IsViewOnceEligible(_settings(), entry.IsSecretChat)) return null;
                var path = ResolveRelativePath(entry.RelativePath);
                return File.Exists(path) ? (entry, path) : null;
            }
        }

        public void Close(bool clearAccount = false)
        {
            lock (_sync)
            {
                _closed = true;
                _entries.Clear();
                if (!clearAccount) return;
                CheckAncestors(_root);
                // No recursive deletion: only validated leaves owned by this store.
                foreach (var file in Directory.EnumerateFiles(_root)) File.Delete(ResolveRelativePath(Path.GetFileName(file)));
            }
        }
    }
}
