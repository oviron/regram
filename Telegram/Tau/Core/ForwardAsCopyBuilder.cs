// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

#nullable enable

namespace Telegram.Tau.Core
{
    public enum TauCopyKind { Text, Photo, Video, Audio, VoiceNote, VideoNote, Animation, Document }
    public sealed record TauCopyEntity(int Offset, int Length, string Kind, string? Argument = null,
        long Value = 0, string? TimePrecision = null, string? DatePrecision = null, bool ShowDayOfWeek = false);
    public sealed record TauCopyItem(long ChatId, long MessageId, TauCopyKind Kind)
    {
        public long MediaAlbumId { get; init; }
        public string Text { get; init; } = "";
        public TauCopyEntity[] Entities { get; init; } = Array.Empty<TauCopyEntity>();
        public string? LocalPath { get; init; }
        public bool IsDownloadingCompleted { get; init; }
        public long Size { get; init; }
        public string? FileName { get; init; }
        public string? MimeType { get; init; }
        public bool ShowCaptionAboveMedia { get; init; }
        public bool HasSpoiler { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Duration { get; init; }
        public int StartTimestamp { get; init; }
        public byte[] Waveform { get; init; } = Array.Empty<byte>();
        public string Title { get; init; } = "";
        public string Performer { get; init; } = "";
        public bool SupportsStreaming { get; init; }
    }

    public sealed record TauCopySendPlan(IReadOnlyList<TauCopyItem> Items)
    {
        public bool IsAlbum => Items.Count > 1;
    }

    public static class ForwardAsCopyBuilder
    {
        public static IReadOnlyList<TauCopySendPlan> Build(TauSettingsSnapshot snapshot, IEnumerable<TauCopyItem> source)
        {
            if (!ContentProtectionGuard.CanBypassProtection(snapshot)) throw new InvalidOperationException("Protection bypass is disabled");
            var items = source.ToArray();
            if (items.Length == 0) throw new ArgumentException("No messages selected", nameof(source));
            if (items.Select(x => (x.ChatId, x.MessageId)).Distinct().Count() != items.Length)
                throw new ArgumentException("Duplicate messages", nameof(source));
            foreach (var item in items) Validate(item);
            var plans = new List<TauCopySendPlan>();
            var seen = new HashSet<(long, long)>();
            for (int i = 0; i < items.Length;)
            {
                var first = items[i];
                int end = i + 1;
                if (first.MediaAlbumId != 0)
                {
                    var key = (first.ChatId, first.MediaAlbumId);
                    if (!seen.Add(key)) throw new ArgumentException("Non-contiguous album would reorder selection");
                    while (end < items.Length && (items[end].ChatId, items[end].MediaAlbumId) == key) end++;
                }
                var group = items[i..end];
                if (group.Length > 10) throw new ArgumentException("Albums contain at most 10 messages");
                if (group.Length > 1)
                {
                    if (group.Any(x => x.Kind is not (TauCopyKind.Photo or TauCopyKind.Video or TauCopyKind.Audio or TauCopyKind.Document)))
                        throw new NotSupportedException("Content cannot be sent in an album");
                    if (group.Any(x => x.Kind is TauCopyKind.Audio or TauCopyKind.Document)
                        && group.Any(x => x.Kind != first.Kind)) throw new ArgumentException("Audio/document albums must be homogeneous");
                    if (group.Any(x => x.ShowCaptionAboveMedia != first.ShowCaptionAboveMedia))
                        throw new ArgumentException("Album caption placement must be consistent");
                }
                // Own arrays, so a caller cannot change a validated plan by editing its selection.
                plans.Add(new TauCopySendPlan(Array.AsReadOnly(group)));
                i = end;
            }
            return plans.AsReadOnly();
        }

        public static void Validate(TauCopyItem item)
        {
            if (!Enum.IsDefined(item.Kind)) throw new NotSupportedException("Unsupported message content");
            if (item.Kind == TauCopyKind.Text) return;
            if (!item.IsDownloadingCompleted || string.IsNullOrWhiteSpace(item.LocalPath))
                throw new IOException("A complete local download is required");
            using var stream = new FileStream(item.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (item.Size > 0 && stream.Length != item.Size) throw new IOException("Local media size does not match completed download");
        }
    }
}
