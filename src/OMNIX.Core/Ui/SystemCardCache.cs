using System;
using System.Threading.Tasks;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Single-entry cache for the About system card (card text + self-check
    /// hints). Environment detection is comparatively expensive and its
    /// result only changes when the UI language or the host/environment
    /// changes, so rebuilding it on every AboutView construction made the
    /// card flicker back to the placeholder and re-run detection in a loop
    /// whenever panes/windows were recreated.
    ///
    /// Semantics (pure logic, unit-tested without WPF):
    ///  - TryGet paints synchronously from cache: no placeholder flicker.
    ///  - Concurrent loads for the same key share one in-flight task.
    ///  - A different key (language or host change) replaces the entry;
    ///    the stale value is never returned for the new key.
    ///  - Failures are not cached; the next load retries.
    ///  - Invalidate() drops value + in-flight bookkeeping (explicit
    ///    environment-change signal); a load already running may still
    ///    complete for its waiter but cannot repopulate the cache.
    /// </summary>
    public sealed class SystemCardCache
    {
        private readonly object _gate = new object();
        private string _key;
        private string[] _value;
        private string _pendingKey;
        private Task<string[]> _pending;
        private int _generation;

        /// <summary>Cache key: language is part of it, so switching fa/en
        /// invalidates by construction; host covers environment change
        /// (Word/Excel/PowerPoint panes in one process).</summary>
        public static string KeyFor(string language, string hostName)
        {
            string lang = string.Equals((language ?? "").Trim(), "fa",
                StringComparison.OrdinalIgnoreCase) ? "fa" : "en";
            return lang + "|" + (hostName ?? "").Trim().ToLowerInvariant();
        }

        public bool TryGet(string key, out string[] value)
        {
            lock (_gate)
            {
                if (_value != null && string.Equals(_key, key, StringComparison.Ordinal))
                {
                    value = _value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        public Task<string[]> GetOrLoadAsync(string key, Func<Task<string[]>> loader)
        {
            if (loader == null) throw new ArgumentNullException("loader");
            string[] cached;
            if (TryGet(key, out cached)) return Task.FromResult(cached);

            Task<string[]> task;
            int generation;
            lock (_gate)
            {
                if (_value != null && string.Equals(_key, key, StringComparison.Ordinal))
                    return Task.FromResult(_value);
                if (_pending != null &&
                    string.Equals(_pendingKey, key, StringComparison.Ordinal))
                    return _pending;
                generation = _generation;
                task = loader();
                _pendingKey = key;
                _pending = task;
            }
            return AwaitAndStore(key, task, generation);
        }

        private async Task<string[]> AwaitAndStore(string key, Task<string[]> task, int generation)
        {
            try
            {
                string[] result = await task.ConfigureAwait(false);
                lock (_gate)
                {
                    if (generation == _generation && result != null)
                    {
                        _key = key;
                        _value = result;
                    }
                    if (object.ReferenceEquals(_pending, task))
                    {
                        _pending = null;
                        _pendingKey = null;
                    }
                }
                return result;
            }
            catch
            {
                lock (_gate)
                {
                    if (object.ReferenceEquals(_pending, task))
                    {
                        _pending = null;
                        _pendingKey = null;
                    }
                }
                throw;
            }
        }

        public void Invalidate()
        {
            lock (_gate)
            {
                _key = null;
                _value = null;
                _pendingKey = null;
                _pending = null;
                _generation++;
            }
        }
    }
}
