using System;
using System.Threading;
using System.Threading.Tasks;

namespace Sidralune.Core.Util
{
    /// <summary>
    /// A value read in the background for the window to show, so a slow device driver never holds up the window. Refresh
    /// starts a read unless one is still going (or, with <see cref="MinIntervalMs"/>, one began a moment ago); TryGet gives
    /// what the last read of the same source gave. A read that fails keeps the value before, and says why in Error.
    /// </summary>
    public sealed class BackgroundRead<T>
    {
        private sealed class Result
        {
            public object Key;
            public bool HasValue;
            public T Value;
            public Exception Error;
            public DateTime Started;
        }

        private volatile Result _last;
        private int _busy;
        private long _startedTicks;

        /// <summary>A read does not start sooner than this after the one before began (0: as soon as that one ends).</summary>
        public int MinIntervalMs;

        /// <summary>Raised on the reading thread when a read gives another value, or fails or succeeds again.</summary>
        public event Action Changed;

        /// <summary>Starts reading the source (a device) in the background, unless a read is still going.</summary>
        public void Refresh(object key, Func<T> read)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            long now = DateTime.UtcNow.Ticks;
            var before = _last;
            if (MinIntervalMs > 0 && before != null && Equals(before.Key, key) && now - Interlocked.Read(ref _startedTicks) < MinIntervalMs * TimeSpan.TicksPerMillisecond)
            {
                Volatile.Write(ref _busy, 0);
                return;
            }
            Interlocked.Exchange(ref _startedTicks, now);
            var started = new DateTime(now, DateTimeKind.Utc);
            // a thread of its own: a driver that takes seconds to answer does not hold up the thread pool's other work
            Task.Factory.StartNew(() =>
            {
                Result r;
                try { r = new Result { Key = key, HasValue = true, Value = read(), Started = started }; }
                catch (Exception ex)
                {
                    var l = _last;
                    bool same = l != null && Equals(l.Key, key) && l.HasValue;
                    r = new Result { Key = key, HasValue = same, Value = same ? l.Value : default(T), Error = ex, Started = started };
                }
                var was = _last;
                _last = r;
                Volatile.Write(ref _busy, 0);
                bool changed = was == null || !Equals(was.Key, r.Key) || !Equals(was.Value, r.Value) || (was.Error == null) != (r.Error == null);
                if (changed) Changed?.Invoke();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>What the last read of this source gave; false when it has not been read yet.</summary>
        public bool TryGet(object key, out T value)
        {
            var r = _last;
            if (r != null && r.HasValue && Equals(r.Key, key)) { value = r.Value; return true; }
            value = default(T);
            return false;
        }

        /// <summary>Why the last read of this source failed, or null when it succeeded (or there is none).</summary>
        public Exception Error(object key)
        {
            var r = _last;
            return r != null && Equals(r.Key, key) ? r.Error : null;
        }

        /// <summary>When the last read of this source began (UTC), or DateTime.MinValue.</summary>
        public DateTime Started(object key)
        {
            var r = _last;
            return r != null && Equals(r.Key, key) ? r.Started : DateTime.MinValue;
        }
    }
}
