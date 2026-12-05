// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace Telegram.Tau.Database
{
    /// <summary>One tracker per account lifetime. Tokens let a failed overlapping request cancel only itself.</summary>
    public sealed class PendingDeleteTracker
    {
        private sealed record Intent(long Token, long ChatId, long? MessageId, long MaxMessageId, long Expires);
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

        public bool Consume(long chatId, long messageId)
        {
            lock (_sync)
            {
                Prune();
                var exact = _intents.Any(x => x.ChatId == chatId && x.MessageId == messageId);
                // Consume overlapping exact intents together; chat-history intents cover multiple updates.
                _intents.RemoveAll(x => x.ChatId == chatId && x.MessageId == messageId);
                return exact || _intents.Any(x => x.ChatId == chatId && x.MessageId == null && messageId <= x.MaxMessageId);
            }
        }

        public void Cancel(long token) { lock (_sync) _intents.RemoveAll(x => x.Token == token); }
        public void Clear() { lock (_sync) _intents.Clear(); }
        public int Count { get { lock (_sync) { Prune(); return _intents.Count; } } }
        private void Prune() => _intents.RemoveAll(x => x.Expires <= _clock());
        private void RequireCapacity(int count)
        {
            // Never silently evict a live self-delete intent and then retain the deleted content.
            if (count > _capacity - _intents.Count) throw new InvalidOperationException("Pending delete capacity exceeded");
        }
    }
}
