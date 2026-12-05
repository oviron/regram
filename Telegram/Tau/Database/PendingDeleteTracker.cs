// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

#nullable enable

namespace Telegram.Tau.Database
{
    /// <summary>One tracker per account lifetime. Tokens let a failed overlapping request cancel only itself.</summary>
    public sealed class PendingDeleteTracker
    {
        // A completed flight's DB high-water mark is resolved in FIFO order off the transport thread.
        public sealed class HistoryCutoff(long maximum)
        {
            private long _maximum = maximum;
            public long Maximum => Interlocked.Read(ref _maximum);
            public long ResolveDatabaseMaximum(long dbMaximum)
            {
                var maximum = Math.Max(Maximum, dbMaximum);
                Interlocked.Exchange(ref _maximum, maximum);
                return maximum;
            }
        }

        public sealed record DeleteDecision(long MessageId, bool KnownOwn, HistoryCutoff[] Histories)
        {
            public bool IsOwn => KnownOwn || Histories.Any(h => MessageId <= h.Maximum);
        }

        private sealed record Intent(long Token, long ChatId, long? MessageId, long MaxMessageId, long Expires,
            bool InFlight = false, long MaxSeen = 0, HistoryCutoff? History = null);
        private readonly object _sync = new();
        private readonly List<Intent> _intents = new();
        private readonly Func<long> _clock;
        private readonly long _ttl;
        private readonly int _capacity;
        private long _token;

        public PendingDeleteTracker(int capacity = 10000, long ttlMilliseconds = 30000, Func<long>? clock = null)
        {
            if (capacity < 1 || ttlMilliseconds < 1) throw new ArgumentOutOfRangeException();
            _capacity = capacity;
            _ttl = ttlMilliseconds;
            _clock = clock ?? (() => Environment.TickCount64);
        }

        public long RegisterMessages(long chatId, IReadOnlyList<long> messageIds)
        {
            lock (_sync)
            {
                Prune();
                var ids = messageIds.Distinct().ToArray();
                RequireCapacity(ids.Length);
                var token = ++_token;
                foreach (var id in ids) _intents.Add(new(token, chatId, id, 0, _clock() + _ttl));
                return token;
            }
        }

        public long RegisterChatHistory(long chatId, long maxMessageId)
        {
            lock (_sync)
            {
                Prune();
                RequireCapacity(1);
                var token = ++_token;
                _intents.Add(new(token, chatId, null, maxMessageId, _clock() + _ttl));
                return token;
            }
        }

        public long RegisterChatHistoryInFlight(long chatId)
        {
            lock (_sync)
            {
                // Normal arming is an O(1) append, independent of stored messages or SQLite.
                if (_intents.Count == _capacity) Prune();
                RequireCapacity(1);
                var token = ++_token;
                _intents.Add(new(token, chatId, null, long.MaxValue, long.MaxValue, InFlight: true));
                return token;
            }
        }

        public void ObserveMessage(long chatId, long messageId)
        {
            lock (_sync)
                for (var i = 0; i < _intents.Count; i++)
                    if (_intents[i] is { InFlight: true } intent && intent.ChatId == chatId)
                        _intents[i] = intent with { MaxSeen = Math.Max(intent.MaxSeen, messageId) };
        }

        public HistoryCutoff? CompleteChatHistory(long token, long chatMaximum)
        {
            lock (_sync)
            {
                var index = _intents.FindIndex(x => x.Token == token && x.InFlight);
                if (index < 0) return null;
                var intent = _intents[index];
                var cutoff = new HistoryCutoff(Math.Max(intent.MaxSeen, chatMaximum));
                _intents[index] = intent with { InFlight = false, MaxMessageId = cutoff.Maximum,
                    History = cutoff, Expires = _clock() + _ttl };
                return cutoff;
            }
        }

        public bool Consume(long chatId, long messageId) => CaptureDecision(chatId, messageId).IsOwn;

        public DeleteDecision CaptureDecision(long chatId, long messageId)
        {
            lock (_sync)
            {
                Prune();
                ObserveMessage(chatId, messageId);
                var exact = _intents.Any(x => x.ChatId == chatId && x.MessageId == messageId);
                // Consume overlapping exact intents together; chat-history intents cover multiple updates.
                _intents.RemoveAll(x => x.ChatId == chatId && x.MessageId == messageId);
                var histories = _intents.Where(x => x.ChatId == chatId && x.MessageId == null).ToArray();
                return new(messageId, exact || histories.Any(x => x.History == null && messageId <= x.MaxMessageId),
                    histories.Where(x => x.History != null).Select(x => x.History!).ToArray());
            }
        }

        public void Cancel(long token) { lock (_sync) _intents.RemoveAll(x => x.Token == token); }
        public void Clear() { lock (_sync) _intents.Clear(); }
        public int Count { get { lock (_sync) { Prune(); return _intents.Count; } } }
        private void Prune() => _intents.RemoveAll(x => !x.InFlight && x.Expires <= _clock());
        private void RequireCapacity(int count)
        {
            // Never silently evict a live self-delete intent and then retain the deleted content.
            if (count > _capacity - _intents.Count) throw new InvalidOperationException("Pending delete capacity exceeded");
        }
    }
}
