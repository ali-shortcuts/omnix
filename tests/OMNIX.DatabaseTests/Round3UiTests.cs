using System;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.Ui;

// Round-3 UI/chat tests. Only SystemCardCache.cs is compiled into this
// pure-logic test project (the WPF views cannot run here), so this covers
// the cache + background observer races not already covered by Program.cs
// and HardeningTests.cs: cancellation, null/oversized results, invalidate
// racing a replacement load, superseded faults, key normalization and
// multi-thread dedupe.
public static class Round3UiTests
{
    public static void Run(System.Action<bool, string> check)
    {
        if (check == null) return;
        string key = SystemCardCache.KeyFor("en", "Excel");
        string[] hit;

        // --- Key normalization ---
        check(SystemCardCache.KeyFor(null, null) == "en|",
            "round3-ui: null language/host key");
        check(SystemCardCache.KeyFor("fa-IR", "Word") ==
              SystemCardCache.KeyFor("fa", "word"),
            "round3-ui: fa-IR maps to fa key");
        check(SystemCardCache.KeyFor("FA_af", "Word") ==
              SystemCardCache.KeyFor("fa", "Word"),
            "round3-ui: FA_af maps to fa key");
        check(SystemCardCache.KeyFor("en-US", "Word") ==
              SystemCardCache.KeyFor("en", "Word"),
            "round3-ui: en-US maps to en key");
        check(SystemCardCache.KeyFor("de", "Word") ==
              SystemCardCache.KeyFor("en", "Word"),
            "round3-ui: unknown language falls back to en key");
        check(SystemCardCache.KeyFor("fa", " Excel ") !=
              SystemCardCache.KeyFor("fa", "Word"),
            "round3-ui: host stays part of key");

        // Null loader is rejected even on a cache hit.
        {
            var cache = new SystemCardCache();
            cache.GetOrLoadAsync(key,
                () => Task.FromResult(new[] { "card", "" }))
                .GetAwaiter().GetResult();
            bool threw = false;
            try { cache.GetOrLoadAsync(key, null); }
            catch (ArgumentNullException) { threw = true; }
            check(threw, "round3-ui: null loader rejected on cache hit");
            cache.Invalidate();
            cache.Invalidate(); // idempotent
            check(!cache.TryGet(key, out hit),
                "round3-ui: double invalidate stays empty");
        }

        // Cancelled loader: waiter sees cancellation, nothing cached,
        // next load retries and succeeds.
        {
            var cache = new SystemCardCache();
            int calls = 0;
            Func<Task<string[]>> loader = () =>
            {
                calls++;
                if (calls == 1)
                {
                    var tcs = new TaskCompletionSource<string[]>();
                    tcs.SetCanceled();
                    return tcs.Task;
                }
                return Task.FromResult(new[] { "card", "hints" });
            };
            bool cancelled = false;
            try { cache.GetOrLoadAsync(key, loader).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled, "round3-ui: cancelled loader cancels waiter");
            check(!cache.TryGet(key, out hit),
                "round3-ui: cancellation not cached");
            check(cache.GetOrLoadAsync(key, loader)
                      .GetAwaiter().GetResult()[0] == "card",
                "round3-ui: retry after cancellation succeeds");
        }

        // Null result: returned to waiter, never cached. Oversized
        // (>= 2) result is cached as-is.
        {
            var cache = new SystemCardCache();
            int calls = 0;
            Func<Task<string[]>> loader = () =>
            {
                calls++;
                return Task.FromResult(calls == 1
                    ? null
                    : new[] { "card", "hints", "extra" });
            };
            check(cache.GetOrLoadAsync(key, loader)
                      .GetAwaiter().GetResult() == null,
                "round3-ui: null result returned to waiter");
            check(!cache.TryGet(key, out hit),
                "round3-ui: null result not cached");
            check(cache.GetOrLoadAsync(key, loader)
                      .GetAwaiter().GetResult().Length == 3,
                "round3-ui: oversized result returned");
            check(cache.TryGet(key, out hit) && hit.Length == 3,
                "round3-ui: oversized result cached");
        }

        // Invalidate during a pending load, then a replacement load for
        // the SAME key: the stale completion must neither evict the
        // replacement entry nor clear its bookkeeping.
        {
            var cache = new SystemCardCache();
            var gate = new TaskCompletionSource<string[]>();
            var stale = cache.GetOrLoadAsync(key, () => gate.Task);
            cache.Invalidate();
            cache.GetOrLoadAsync(key,
                () => Task.FromResult(new[] { "fresh", "" }))
                .GetAwaiter().GetResult();
            gate.SetResult(new[] { "stale", "" });
            check(stale.GetAwaiter().GetResult()[0] == "stale",
                "round3-ui: invalidated waiter still gets its result");
            check(cache.TryGet(key, out hit) && hit[0] == "fresh",
                "round3-ui: stale completion does not evict replacement");
        }

        // Same race, but the stale load faults after the replacement
        // cached: replacement survives.
        {
            var cache = new SystemCardCache();
            var gate = new TaskCompletionSource<string[]>();
            var stale = cache.GetOrLoadAsync(key, () => gate.Task);
            cache.Invalidate();
            cache.GetOrLoadAsync(key,
                () => Task.FromResult(new[] { "fresh", "" }))
                .GetAwaiter().GetResult();
            gate.SetException(new InvalidOperationException("late failure"));
            bool threw = false;
            try { stale.GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { threw = true; }
            check(threw, "round3-ui: stale fault reaches its waiter");
            check(cache.TryGet(key, out hit) && hit[0] == "fresh",
                "round3-ui: stale fault does not evict replacement");
        }

        // Superseded (different-key) load faulting late must not evict
        // the newer key's cached entry.
        {
            var cache = new SystemCardCache();
            string keyB = SystemCardCache.KeyFor("fa", "Excel");
            var gate = new TaskCompletionSource<string[]>();
            var slowA = cache.GetOrLoadAsync(key, () => gate.Task);
            cache.GetOrLoadAsync(keyB,
                () => Task.FromResult(new[] { "fa-card", "" }))
                .GetAwaiter().GetResult();
            gate.SetException(new InvalidOperationException("detect failed"));
            bool threw = false;
            try { slowA.GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { threw = true; }
            check(threw, "round3-ui: superseded fault reaches waiter");
            check(cache.TryGet(keyB, out hit) && hit[0] == "fa-card",
                "round3-ui: newer entry survives superseded fault");
        }

        // Many threads racing the same key share exactly one load.
        {
            var cache = new SystemCardCache();
            int loads = 0;
            var release = new ManualResetEventSlim(false);
            Func<Task<string[]>> loader = () =>
            {
                Interlocked.Increment(ref loads);
                return Task.Run(() =>
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                    return new[] { "card", "hints" };
                });
            };
            var waiters = new Task<string[]>[16];
            for (int i = 0; i < waiters.Length; i++)
                waiters[i] = Task.Run(() => cache.GetOrLoadAsync(key, loader));
            // Let racers join the pending load (or, at worst, hit the
            // cache after release: either way exactly one load runs).
            Thread.Sleep(200);
            release.Set();
            bool allSame = true;
            foreach (var waiter in waiters)
            {
                // Task.Run unwraps Task<Task<string[]>> to Task<string[]>.
                var result = waiter.GetAwaiter().GetResult();
                if (result == null || result[0] != "card") allSame = false;
            }
            check(allSame, "round3-ui: concurrent waiters all get card");
            check(loads == 1, "round3-ui: concurrent loads deduped to one");
            release.Dispose();
        }

        // --- BackgroundTaskObserver edges ---
        {
            // Faulted task + null error callback: completes silently.
            bool completed = true;
            try
            {
                BackgroundTaskObserver.Observe(
                    Task.Run(() => { throw new InvalidOperationException("x"); }),
                    "probe", null).GetAwaiter().GetResult();
            }
            catch { completed = false; }
            check(completed, "round3-ui: observer null callback completes");

            // Null operation name defaults instead of passing null on.
            string seenOp = null;
            BackgroundTaskObserver.Observe(
                Task.Run(() => { throw new InvalidOperationException("x"); }),
                null, (op, ex) => seenOp = op).GetAwaiter().GetResult();
            check(seenOp == "background",
                "round3-ui: observer defaults operation name");

            // TaskCanceledException (subclass) is not an error either.
            int errors = 0;
            var tcs = new TaskCompletionSource<string[]>();
            tcs.SetCanceled();
            BackgroundTaskObserver.Observe(tcs.Task, "probe",
                (op, ex) => errors++).GetAwaiter().GetResult();
            check(errors == 0,
                "round3-ui: observer treats TaskCanceled as non-error");
        }
    }
}
