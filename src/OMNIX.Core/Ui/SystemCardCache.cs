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
    ///    the stale value is never returned for the new key, and a load
    ///    superseded by a newer key cannot repopulate the cache.
    ///  - Failures are not cached; the next load retries. A malformed
    ///    result (null, or fewer than the card + hints pair) is returned
    ///    to its waiter but never cached.
    ///  - Invalidate() drops value + in-flight bookkeeping (explicit
    ///    environment-change signal); a load already running may still
    ///    complete for its waiter but cannot repopulate the cache.
    ///  - The loader is invoked OUTSIDE the cache lock (a placeholder task
    ///    is published first), so a loader that re-enters the cache — or
    ///    blocks — can neither deadlock nor stall other callers.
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
            string raw = (language ?? "").Trim();
            // Same tag forms Strings.Normalize accepts (fa/prs/per with
            // - or _ suffixes), so the cache key can never split one
            // Persian UI into two entries.
            string lang = string.Equals(raw, "fa", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("fa-", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("fa_", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(raw, "prs", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("prs-", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("prs_", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(raw, "per", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("per-", StringComparison.OrdinalIgnoreCase) ||
                          raw.StartsWith("per_", StringComparison.OrdinalIgnoreCase)
                ? "fa" : "en";
            return lang + "|" + (hostName ?? "").Trim().ToLowerInvariant();
        }

        public bool TryGet(string key, out string[] value)
        {
            key = key ?? "";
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
            key = key ?? "";
            string[] cached;
            if (TryGet(key, out cached)) return Task.FromResult(cached);

            TaskCompletionSource<string[]> placeholder;
            int generation;
            lock (_gate)
            {
                if (_value != null && string.Equals(_key, key, StringComparison.Ordinal))
                    return Task.FromResult(_value);
                if (_pending != null &&
                    string.Equals(_pendingKey, key, StringComparison.Ordinal))
                    return _pending;
                generation = _generation;
                // Publish the placeholder before invoking the loader so
                // concurrent (and re-entrant) same-key callers share this
                // load instead of recursing or starting a second detection.
                placeholder = new TaskCompletionSource<string[]>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingKey = key;
                _pending = placeholder.Task;
                // If no second waiter ever joins, a faulted placeholder
                // would otherwise surface as an unobserved-task exception.
                // Touching Exception here observes it; real waiters still
                // see the same failure when they await.
                placeholder.Task.ContinueWith(
                    t => { var observed = t.Exception; },
                    TaskContinuationOptions.OnlyOnFaulted |
                    TaskContinuationOptions.ExecuteSynchronously);
            }
            return AwaitAndStore(key, loader, placeholder, generation);
        }

        private async Task<string[]> AwaitAndStore(string key,
            Func<Task<string[]>> loader,
            TaskCompletionSource<string[]> placeholder, int generation)
        {
            try
            {
                Task<string[]> task = loader();
                if (task == null)
                    throw new InvalidOperationException(
                        "System card loader returned a null task.");
                if (object.ReferenceEquals(task, placeholder.Task))
                    throw new InvalidOperationException(
                        "System card loader returned its own pending task.");
                string[] result = await task.ConfigureAwait(false);
                lock (_gate)
                {
                    // Store only if this load is still the current one: a
                    // newer key (or an Invalidate) supersedes it, and its
                    // late completion must not evict the newer entry.
                    if (generation == _generation &&
                        object.ReferenceEquals(_pending, placeholder.Task) &&
                        result != null && result.Length >= 2)
                    {
                        _key = key;
                        _value = result;
                    }
                    if (object.ReferenceEquals(_pending, placeholder.Task))
                    {
                        _pending = null;
                        _pendingKey = null;
                    }
                }
                placeholder.TrySetResult(result);
                return result;
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (object.ReferenceEquals(_pending, placeholder.Task))
                    {
                        _pending = null;
                        _pendingKey = null;
                    }
                }
                // Every waiter observes the same failure; nothing is cached.
                placeholder.TrySetException(ex);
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

    /// <summary>
    /// Fire-and-forget observation for background work (local-provider
    /// probes, environment self-checks). Pure logic, unit-tested without
    /// WPF. The returned task NEVER faults: a faulted background task is
    /// reported through <c>onError</c> exactly once, cancellation is not
    /// an error, a null task is a no-op, and even a throwing error
    /// callback cannot turn background work into an unobserved-task or
    /// async-void exception inside Office.
    /// </summary>
    public static class BackgroundTaskObserver
    {
        public static async Task Observe(Task task, string operation,
            Action<string, Exception> onError)
        {
            if (task == null) return;
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutdown / superseded probe: expected, not a failure.
            }
            catch (Exception ex)
            {
                if (onError == null) return;
                try { onError(operation ?? "background", ex); }
                catch { /* the observer itself must never throw */ }
            }
        }
    }
}
