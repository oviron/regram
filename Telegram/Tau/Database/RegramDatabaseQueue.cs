// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Telegram.Tau.Database
{
    /// <summary>Account ingress FIFO, including lazy open/cleanup probes. Idle queues own no thread.
    /// TDLib/UI enqueue immutable work here; only this consumer may open or wait for SQLite.</summary>
    public sealed class RegramDatabaseQueue
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        private int _running;

        public void Enqueue(Action operation, Action<Exception> onError)
        {
            _pending.Enqueue(() => { try { operation(); } catch (Exception error) { onError(error); } });
            Start();
        }

        private void Start()
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) == 0)
                ThreadPool.QueueUserWorkItem(_ => Drain());
        }

        private void Drain()
        {
            do
            {
                while (_pending.TryDequeue(out var operation)) operation();
                Interlocked.Exchange(ref _running, 0);
            }
            while (!_pending.IsEmpty && Interlocked.CompareExchange(ref _running, 1, 0) == 0);
        }

        // Read facades/tests may wait for a barrier. Never call under the client's memory lock.
        public T Read<T>(Func<T> operation)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Enqueue(() => completion.SetResult(operation()), error => completion.SetException(error));
            return completion.Task.GetAwaiter().GetResult();
        }
    }
}
