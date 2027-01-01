using System;
using System.Threading;
using System.Threading.Tasks;
#if !OMNIX_PURE_TEST
using System.Windows.Threading;
#endif

namespace OMNIX.Core.Util
{
    /// <summary>
    /// Yield that actually lets the user click. Task.Yield resumes
    /// through DispatcherSynchronizationContext at Normal priority,
    /// which outranks Input: a staged build yielding between stages
    /// re-queued itself ahead of every pending click, so the pane
    /// (Chat/Templates/Settings tabs) looked hung for the whole
    /// build (Ali, v0.3 real-Excel test). Posting the continuation
    /// at Background priority lets queued input and rendering run
    /// first; the build then continues on the same Office UI thread
    /// (COM affinity unchanged).
    ///
    /// The yield must also be escapable: once the pacing budget
    /// is spent every stage waits here, so a yield that never
    /// completes is a hung build with a dead Stop. Three exits
    /// besides the Background slot running: caller cancellation
    /// (Stop while the Background queue is flooded), dispatcher
    /// shutdown starting after the pre-check (the posted
    /// operation is aborted and would never run), and the
    /// operation itself being aborted. All complete the task;
    /// the caller re-checks its scope token before any COM.
    /// </summary>
    public static class UiPump
    {
        public static Task YieldAsync()
        {
            return YieldAsync(CancellationToken.None);
        }

        public static Task YieldAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                var cancelled =
                    new TaskCompletionSource<object>();
                cancelled.TrySetCanceled();
                return cancelled.Task;
            }
#if OMNIX_PURE_TEST
            return YieldCore(ct);
#else
            // Only when already on a dispatcher thread: on a
            // threadpool thread Dispatcher.CurrentDispatcher would
            // create an orphan dispatcher nobody pumps and hang the
            // build silently. The synchronization-context check is
            // the proof we are on the Office UI thread.
            if (SynchronizationContext.Current
                    is DispatcherSynchronizationContext)
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (dispatcher != null &&
                    !dispatcher.HasShutdownStarted &&
                    !dispatcher.HasShutdownFinished)
                {
                    var done = new TaskCompletionSource<object>(
                        TaskCreationOptions
                            .RunContinuationsAsynchronously);
                    CancellationTokenRegistration registration =
                        default(CancellationTokenRegistration);
                    EventHandler onShutdown = null;
                    Action cleanup = () =>
                    {
                        try { registration.Dispose(); }
                        catch { }
                        if (onShutdown != null)
                        {
                            try
                            {
                                dispatcher.ShutdownStarted -=
                                    onShutdown;
                            }
                            catch { }
                        }
                    };
                    onShutdown = (sender, e) =>
                    {
                        // Shutdown after the pre-check: the
                        // Background operation will be aborted
                        // without running. Complete so the
                        // caller unwinds on its scope check
                        // instead of hanging past Office exit.
                        cleanup();
                        done.TrySetResult(null);
                    };
                    try
                    {
                        dispatcher.ShutdownStarted += onShutdown;
                    }
                    catch { onShutdown = null; }
                    if (ct.CanBeCanceled)
                    {
                        registration = ct.Register(() =>
                        {
                            // Not cleanup(): disposing the
                            // registration from inside its own
                            // callback can block on net48.
                            if (onShutdown != null)
                            {
                                try
                                {
                                    dispatcher
                                        .ShutdownStarted -=
                                        onShutdown;
                                }
                                catch { }
                            }
                            done.TrySetCanceled();
                        });
                        // Registration on an already-cancelled
                        // token ran inline above.
                        if (done.Task.IsCompleted)
                            return done.Task;
                    }
                    DispatcherOperation operation;
                    try
                    {
                        operation = dispatcher.BeginInvoke(
                            DispatcherPriority.Background,
                            new Action(() =>
                            {
                                cleanup();
                                done.TrySetResult(null);
                            }));
                    }
                    catch
                    {
                        cleanup();
                        done.TrySetResult(null);
                        return done.Task;
                    }
                    if (operation != null &&
                        operation.Status ==
                            DispatcherOperationStatus.Aborted)
                    {
                        cleanup();
                        done.TrySetResult(null);
                    }
                    else if (operation != null)
                    {
                        operation.Aborted += (sender, e) =>
                        {
                            cleanup();
                            done.TrySetResult(null);
                        };
                    }
                    return done.Task;
                }
            }
            return YieldCore(ct);
#endif
        }

        private static async Task YieldCore(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Time-sliced yielding for check loops. The final
    /// verification pass runs hundreds of native checks; yielding
    /// before EVERY check paid a Background dispatcher round trip
    /// per check (queued behind rendering/elapsed-clock work) for
    /// no responsiveness gain — one check is a few COM reads.
    /// Yielding at most once per interval bounds input latency to
    /// the interval plus one check, while a fast pass yields a
    /// handful of times instead of once per check. The first call
    /// always yields, so a long pass still paints immediately.
    /// Stop/scope checks stay per-check in the caller; only the
    /// dispatcher round trip is sliced.</summary>
    public sealed class UiYieldGate
    {
        public const long MinIntervalMs = 40;

        private long _lastYieldMs = -1;

        /// <summary>Monotonic milliseconds for gate callers.
        /// One shared clock: mixing Stopwatch-derived and
        /// TickCount-derived values in one gate made the
        /// difference meaningless.</summary>
        public static long NowMs()
        {
            return System.Diagnostics.Stopwatch.GetTimestamp() *
                1000 / System.Diagnostics.Stopwatch.Frequency;
        }

        public bool ShouldYield(long nowMs)
        {
            // Clock regression (TickCount wrap, a caller on a
            // different clock origin): now-last goes negative
            // and the gate would refuse every yield until the
            // clock caught up — for a 49-day TickCount wrap
            // that is a pane hung for the whole build. A
            // backwards step yields and re-anchors.
            if (_lastYieldMs >= 0 && nowMs >= _lastYieldMs &&
                nowMs - _lastYieldMs < MinIntervalMs)
                return false;
            _lastYieldMs = nowMs;
            return true;
        }

        /// <summary>Record a yield/wait that happened outside
        /// the gate (a pacing Task.Delay already let input
        /// and rendering run): the next gated call inside the
        /// interval must not pay a second round trip.</summary>
        public void NoteYield(long nowMs)
        {
            _lastYieldMs = nowMs;
        }

        public void Reset()
        {
            _lastYieldMs = -1;
        }
    }
}
