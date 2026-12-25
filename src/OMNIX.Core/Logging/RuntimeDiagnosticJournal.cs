using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Errors;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Privacy-preserving request/tool diagnostic journal.
    ///
    /// Files:
    ///   runtime-journey.log  - concise human-readable timeline.
    ///   runtime-events.jsonl - one structured JSON object per event for reconstruction.
    ///
    /// The journal deliberately does NOT accept Office content, tool arguments,
    /// API keys, custom Base URLs, or stack traces. ONE explicit exception
    /// (Ali, temporary debugging, disclosed in Settings and in the bug
    /// report, opt-out setting MonitorFullChatText default ON): full chat
    /// user+model texts and exact user-visible error/refusal texts are
    /// recorded via ChatText/UserVisibleOutcome, always secret-redacted
    /// (LogRedactor.RedactForExport) before writing — keys never recorded.
    /// </summary>
    public static class RuntimeDiagnosticJournal
    {
        private sealed class TraceState
        {
            public string TraceId;
            public string Host;
            public bool MutationRequested;
            public long StartedTicks;
            public string Provider;
            public string Model;
            public TraceState Previous;
            // Exactly-once terminal claim: AsyncLocal branches
            // inherit the SAME TraceState, and clearing Current
            // in one branch does not clear the other -- both
            // emitted request_complete for one trace. The claim
            // lives in a shared cell so SetProvider's copy-on-write
            // Clone cannot mint a second claim for the same trace.
            public sealed class ClaimCell { public int Value; }
            public ClaimCell TerminalClaim = new ClaimCell();
            public TraceState Clone()
            {
                return new TraceState
                {
                    TraceId = TraceId, Host = Host,
                    MutationRequested = MutationRequested,
                    StartedTicks = StartedTicks,
                    Provider = Provider, Model = Model,
                    Previous = Previous,
                    TerminalClaim = TerminalClaim
                };
            }
        }

        private static bool ClaimTerminal(TraceState state)
        {
            return state != null &&
                Interlocked.Exchange(
                    ref state.TerminalClaim.Value, 1) == 0;
        }

        private static void ReleaseTerminalClaim(TraceState state)
        {
            if (state != null)
                Interlocked.Exchange(
                    ref state.TerminalClaim.Value, 0);
        }

        private static bool IsTerminalClaimed(TraceState state)
        {
            return state != null &&
                Volatile.Read(ref state.TerminalClaim.Value) != 0;
        }

        private static readonly int ProcessId = GetProcessId();
        private static int GetProcessId() { try { using(var process=Process.GetCurrentProcess()) return process.Id; } catch { return 0; } }

        private static readonly AsyncLocal<TraceState> Current = new AsyncLocal<TraceState>();
        // Set only by the claimer around its terminal write, so
        // WriteEvent can tell the real terminal from a forked
        // branch emitting request_complete by name.
        private static readonly AsyncLocal<int> WritingTerminal =
            new AsyncLocal<int>();
        // Terminal UI particles (request_phase/activity incomplete)
        // fire just after CompleteRequest cleared the trace and were
        // recorded no-trace in Ali's file. Carry the last completed
        // trace briefly for those, then expire.
        // AsyncLocal, not a process-wide static: parallel requests
        // overwrote each other's last-completed trace and terminal
        // particles were attributed to the wrong request/provider.
        private static readonly AsyncLocal<TraceState> _lastCompleted =
            new AsyncLocal<TraceState>();
        private static readonly AsyncLocal<long> _lastCompletedTicks =
            new AsyncLocal<long>();
        // Host-keyed fallback for terminal particles arriving on
        // an unknown flow (mon0737): key by async flow first,
        // then by host; an ambiguous fallback (several fresh
        // completions, unknown flow) records no-trace rather
        // than the WRONG trace.
        private static readonly object LastCompletedGate = new object();
        private static readonly System.Collections.Generic
            .Dictionary<string, TraceState> LastCompletedByHost =
            new System.Collections.Generic.Dictionary<string,
                TraceState>(StringComparer.Ordinal);
        private static readonly System.Collections.Generic
            .Dictionary<string, long> LastCompletedHostTicks =
            new System.Collections.Generic.Dictionary<string,
                long>(StringComparer.Ordinal);
        // Previous completer per host: two concurrent same-host
        // requests collapsed into one entry, so the ambiguity
        // check below could never fire for the normal case and
        // a third flow's particle guessed the newest trace.
        private static readonly System.Collections.Generic
            .Dictionary<string, TraceState>
            LastCompletedPrevByHost =
            new System.Collections.Generic.Dictionary<string,
                TraceState>(StringComparer.Ordinal);
        private static readonly System.Collections.Generic
            .Dictionary<string, long> LastCompletedPrevHostTicks =
            new System.Collections.Generic.Dictionary<string,
                long>(StringComparer.Ordinal);
        private static long _sequence;
        // SeqGate is held across seq assignment AND all three
        // sink writes (jsonl, bug doc, journey): assigning seq
        // atomically then writing outside the lock let seq N+1
        // land in the files before seq N under concurrency, so
        // file order contradicted seq/chronology.
        private static readonly object SinkGate = new object();
        private static int _orphanTerminals;
        private static readonly object SeqGate = new object();

        internal static int OrphanTerminalCount
        {
            // Lock-free: BugMonitor merges this delta while
            // holding its Gate, and journal sink writes hold
            // SinkGate while taking that Gate -- locking
            // SinkGate here inverts the order and deadlocks.
            get { return Volatile.Read(ref _orphanTerminals); }
        }

        private static void SetLastTerminal(TraceState state)
        {
            _lastCompleted.Value = state;
            _lastCompletedTicks.Value = Stopwatch.GetTimestamp();
        }

        private static TraceState LastTerminal()
        {
            return _lastCompleted.Value != null &&
                ElapsedMs(_lastCompletedTicks.Value) < 30000
                ? _lastCompleted.Value : null;
        }

        private static void SetLastCompleted(TraceState state)
        {
            SetLastCompleted(state, false);
        }

        private static void SetLastCompleted(TraceState state,
            bool fromPendingRetry)
        {
            // A terminal with no open trace must not erase the
            // carry-over trace terminal particles still need.
            if (state == null) return;
            long now = Stopwatch.GetTimestamp();
            // A pending retry runs inside an unrelated flow
            // (the next BeginRequest): claiming that flow's
            // last-completed slot attached its late particles
            // to the retried old trace.
            if (!fromPendingRetry)
            {
                _lastCompleted.Value = state;
                _lastCompletedTicks.Value = now;
            }
            lock (LastCompletedGate)
            {
                string host = state.Host ?? "";
                TraceState existing;
                long existingTicks = 0;
                bool newerOther =
                    LastCompletedByHost.TryGetValue(host,
                        out existing) &&
                    existing.TraceId != state.TraceId &&
                    LastCompletedHostTicks.TryGetValue(host,
                        out existingTicks) &&
                    ElapsedMs(existingTicks) < 30000;
                // Retried old terminal must not clobber the
                // newer trace that completed meanwhile.
                if (fromPendingRetry && newerOther) return;
                if (newerOther)
                {
                    LastCompletedPrevByHost[host] = existing;
                    LastCompletedPrevHostTicks[host] =
                        existingTicks;
                }
                LastCompletedByHost[host] = state;
                LastCompletedHostTicks[host] = now;
            }
        }

        private static TraceState LastCompletedSnapshot(
            out long ticks)
        {
            TraceState flow = _lastCompleted.Value;
            if (flow != null)
            {
                ticks = _lastCompletedTicks.Value;
                return flow;
            }
            lock (LastCompletedGate)
            {
                TraceState only = null;
                long onlyTicks = 0;
                foreach (System.Collections.Generic
                    .KeyValuePair<string, TraceState> pair in
                    LastCompletedByHost)
                {
                    long hostTicks;
                    if (!LastCompletedHostTicks.TryGetValue(
                            pair.Key, out hostTicks) ||
                        ElapsedMs(hostTicks) >= 30000)
                        continue;
                    // Same-host second completer inside the
                    // window is equally ambiguous.
                    TraceState prev;
                    long prevTicks;
                    if (LastCompletedPrevByHost.TryGetValue(
                            pair.Key, out prev) &&
                        prev.TraceId != pair.Value.TraceId &&
                        LastCompletedPrevHostTicks.TryGetValue(
                            pair.Key, out prevTicks) &&
                        ElapsedMs(prevTicks) < 30000)
                    {
                        ticks = 0;
                        return null;
                    }
                    if (only != null &&
                        only.TraceId != pair.Value.TraceId)
                    {
                        // Ambiguous: never guess a trace.
                        ticks = 0;
                        return null;
                    }
                    only = pair.Value;
                    onlyTicks = hostTicks;
                }
                ticks = onlyTicks;
                return only;
            }
        }

        // Terminal whose every sink failed: the claim was
        // released but BeginRequest then overwrote the trace,
        // losing the terminal forever. Queue it (claim held,
        // elapsed frozen) and retry when sinks may have
        // recovered (next Begin / terminal call).
        private sealed class PendingTerminal
        {
            public TraceState State;
            public string EventName;
            public string Status;
            public long Elapsed;
            public ErrorCode? Code;
            public string Detail;
            public bool Retrying;
        }
        private static readonly System.Collections.Generic
            .List<PendingTerminal> PendingTerminals =
            new System.Collections.Generic.List<PendingTerminal>();
        private static readonly object PendingGate = new object();

        private static void QueuePendingTerminal(TraceState state,
            string eventName, string status, long elapsed,
            ErrorCode? code, string detail)
        {
            lock (PendingGate)
            {
                foreach (PendingTerminal pending in
                    PendingTerminals)
                    if (pending.State == state) return;
                if (PendingTerminals.Count >= 16)
                {
                    // Evicted pending terminal is permanently
                    // lost: count it like an orphan terminal
                    // so the loss is visible, never silent.
                    PendingTerminals.RemoveAt(0);
                    Interlocked.Increment(
                        ref _orphanTerminals);
                }
                PendingTerminals.Add(new PendingTerminal
                {
                    State = state, EventName = eventName,
                    Status = status, Elapsed = elapsed,
                    Code = code, Detail = detail
                });
            }
        }

        private static bool RetryPendingTerminals()
        {
            PendingTerminal[] snapshot;
            lock (PendingGate)
                snapshot = PendingTerminals.ToArray();
            bool any = false;
            foreach (PendingTerminal pending in snapshot)
            {
                // Claim before writing: concurrent BeginRequest
                // flows both snapshotted the same entry and
                // double-emitted the terminal (SinkGate only
                // serialized the duplicates).
                lock (PendingGate)
                {
                    if (pending.Retrying ||
                        !PendingTerminals.Contains(pending))
                        continue;
                    pending.Retrying = true;
                }
                var previous = Current.Value;
                bool recorded = false;
                try
                {
                    Current.Value = pending.State;
                    BugMonitor.CurrentTraceId =
                        pending.State.TraceId;
                    recorded = WriteTerminalEvent(
                        pending.EventName, null, pending.Status,
                        pending.Elapsed, pending.Code,
                        pending.Detail, null);
                }
                catch { recorded = false; }
                finally
                {
                    Current.Value = previous;
                    BugMonitor.CurrentTraceId =
                        previous != null
                            ? previous.TraceId : null;
                }
                if (recorded)
                {
                    lock (PendingGate)
                        PendingTerminals.Remove(pending);
                    SetLastCompleted(pending.State, true);
                    any = true;
                }
                else
                {
                    lock (PendingGate)
                        pending.Retrying = false;
                }
            }
            return any;
        }

        public static string CurrentTraceId
        {
            get { return Current.Value != null ? Current.Value.TraceId : "no-trace"; }
        }

        public static void BeginRequest(string host, bool mutationRequested, int userChars, int historyTurns, bool hasImages)
        {
            RetryPendingTerminals();
            // An open trace overwritten here left request_start
            // with no terminal forever; close it as abandoned.
            if (Current.Value != null)
                TryAbandonIfOpen("superseded_by_new_request", null);
            var state = new TraceState
            {
                TraceId = NewTraceId(),
                Host = SafeToken(host, 40),
                MutationRequested = mutationRequested,
                StartedTicks = Stopwatch.GetTimestamp()
            };
            state.Previous = Current.Value;
            Current.Value = state;
            BugMonitor.CurrentTraceId = state.TraceId;
            // A previous terminal trace must not resurface after
            // this request ends without its own terminal call.
            SetLastTerminal(null);
            Event("request_start", null, "start", null, null,
                "host=" + state.Host +
                "; mutation=" + mutationRequested +
                "; userChars=" + Math.Max(0, userChars) +
                "; historyTurns=" + Math.Max(0, historyTurns) +
                "; images=" + hasImages);
        }

        public static void UiDispatcherGap(string traceId, string operation, string phase, long gapMs)
        {
            var previous = Current.Value;
            try
            {
                Current.Value = new TraceState
                {
                    TraceId = SafeToken(traceId, 80) ?? "no-trace",
                    Host = previous != null ? previous.Host : null,
                    Provider = previous != null ? previous.Provider : null,
                    Model = previous != null ? previous.Model : null
                };
                BugMonitor.CurrentTraceId = Current.Value.TraceId;
                Event("ui_dispatcher_gap", operation, phase, gapMs, null, null);
            }
            finally
            {
                Current.Value = previous;
                BugMonitor.CurrentTraceId =
                    previous != null ? previous.TraceId : null;
            }
        }

        public static void SetProvider(string providerId, string modelId)
        {
            var state = Current.Value;
            if (state == null) return;
            // A forked branch still holding a completed trace
            // emitted provider_selected after request_complete
            // and re-attributed the closed trace.
            if (IsTerminalClaimed(state)) return;
            string provider = SafeToken(providerId, 80);
            string model = SafeToken(modelId, 160);
            // Pair swap + emit under SinkGate: interleaved
            // branches left a mismatched (provider2, model1)
            // pair, and emitting after release let a concurrent
            // terminal land first. Copy-on-write clone shares
            // the terminal-claim cell, so a later claim by any
            // branch still closes this one, and parallel
            // branches sharing the AsyncLocal object do not
            // leak provider/model into each other.
            lock (SinkGate)
            {
                if (IsTerminalClaimed(state)) return;
                state = state.Clone();
                state.Provider = provider;
                state.Model = model;
                Current.Value = state;
                Event("provider_selected", null, "selected", null, null, null);
            }
        }

        public static void CompleteRequest(string status, int successfulWrites, int failedWrites, bool verified)
        {
            RetryPendingTerminals();
            var state = Current.Value;
            if (state == null || !ClaimTerminal(state))
            {
                // Duplicate/orphan terminal: counted, never a
                // second no-trace request_complete in the file.
                Interlocked.Increment(ref _orphanTerminals);
                return;
            }
            long elapsed = ElapsedMs(state.StartedTicks);
            // Ambiguous is not success: a "success" status whose writes
            // were never verified (or that also had failed writes) must
            // not be counted as a verified success by any summary.
            // The mutation/0-writes and negative-count guards apply
            // to EVERY success path: status "done" (other+verified)
            // and successfulWrites=-1 both slipped through.
            string outcome = OutcomeOf(status, null);
            if (outcome == "success" && state != null &&
                state.MutationRequested && successfulWrites == 0)
                outcome = "failure";
            else if (outcome == "success" && (!verified || failedWrites > 0))
                outcome = "ambiguous";
            else if (outcome == "other" && state != null && verified &&
                failedWrites == 0)
                outcome = "success";
            if (outcome == "success" &&
                state.MutationRequested && successfulWrites <= 0)
                outcome = "failure";
            else if (outcome == "success" &&
                (!verified || failedWrites != 0))
                outcome = "ambiguous";
            bool recorded;
            try
            {
                recorded = WriteTerminalEvent("request_complete", null,
                    SafeToken(status, 40), elapsed, null,
                    "successfulWrites=" + Math.Max(0, successfulWrites) +
                    "; failedWrites=" + Math.Max(0, failedWrites) +
                    "; verified=" + verified +
                    "; outcome=" + outcome, null);
            }
            catch
            {
                // A throw after the claim leaked it forever:
                // TryAbandonIfOpen saw the claim taken and the
                // next BeginRequest overwrote a trace with no
                // terminal. Release so a retry can record it.
                ReleaseTerminalClaim(state);
                throw;
            }
            if (!recorded)
            {
                // Every sink dropped: queue the terminal for
                // retry (claim held) instead of vanishing when
                // the next BeginRequest overwrites the trace.
                QueuePendingTerminal(state, "request_complete",
                    SafeToken(status, 40), elapsed, null,
                    "successfulWrites=" +
                    Math.Max(0, successfulWrites) +
                    "; failedWrites=" +
                    Math.Max(0, failedWrites) +
                    "; verified=" + verified +
                    "; outcome=" + outcome);
                // Queued terminal is still THIS trace's end:
                // without last-completed, its terminal
                // particles attached to the previous trace.
                SetLastCompleted(state);
                if (Current.Value == state)
                {
                    Current.Value = null;
                    BugMonitor.CurrentTraceId = null;
                }
                return;
            }
            SetLastCompleted(state);
            // Restore Previous only if Current is still our own
            // trace: reentrancy during the sink write may have
            // installed a newer one, which must not be clobbered.
            if (Current.Value == state)
            {
                Current.Value = state.Previous;
                BugMonitor.CurrentTraceId = Current.Value == null
                    ? null : Current.Value.TraceId;
            }
        }

        public static void AbandonRequest(string status, ErrorCode? errorCode)
        {
            RetryPendingTerminals();
            var state = Current.Value;
            if (state == null || !ClaimTerminal(state))
            {
                Interlocked.Increment(ref _orphanTerminals);
                return;
            }
            long elapsed = ElapsedMs(state.StartedTicks);
            bool recorded;
            try
            {
                recorded = WriteTerminalEvent("request_abort", null,
                    SafeToken(status, 40), elapsed, errorCode,
                    "outcome=" + OutcomeOf(status, null), null);
            }
            catch
            {
                ReleaseTerminalClaim(state);
                throw;
            }
            if (!recorded)
            {
                QueuePendingTerminal(state, "request_abort",
                    SafeToken(status, 40), elapsed, errorCode,
                    "outcome=" + OutcomeOf(status, null));
                SetLastCompleted(state);
                if (Current.Value == state)
                {
                    Current.Value = null;
                    BugMonitor.CurrentTraceId = null;
                }
                return;
            }
            // Terminal particles after an abandon belong to THIS
            // trace, not to whichever request completed before it.
            SetLastCompleted(state);
            // Restore Previous only if Current is still our own
            // trace: reentrancy during the sink write may have
            // installed a newer one, which must not be clobbered.
            if (Current.Value == state)
            {
                Current.Value = state.Previous;
                BugMonitor.CurrentTraceId = Current.Value == null
                    ? null : Current.Value.TraceId;
            }
        }

        /// <summary>Close a still-open trace exactly once. For the
        /// gateway's catch-all/finally: unguarded throws after
        /// BeginRequest (provider resolve, Configure, tool execute)
        /// left request_start with no terminal, and the next
        /// BeginRequest silently overwrote the orphan. Returns true
        /// when this call recorded the terminal. Exception TYPE only,
        /// never its message. Never throws.</summary>
        public static bool TryAbandonIfOpen(string status,
            Exception exception)
        {
            var claimed = Current.Value;
            try
            {
                if (claimed == null) return false;
                if (!ClaimTerminal(claimed)) return false;
                string detail = exception == null ? null
                    : "exceptionType=" +
                      SafeToken(exception.GetType().FullName, 120);
                var state = claimed;
                long elapsed = ElapsedMs(state.StartedTicks);
                bool recorded = WriteTerminalEvent("request_abort", null,
                    SafeToken(status, 40) ?? "gateway_exception",
                    elapsed, null,
                    "outcome=" + OutcomeOf(status, null) +
                    (detail == null ? "" : "; " + detail), null);
                if (!recorded)
                {
                    // All sinks dropped: queue for retry; the
                    // caller (BeginRequest) is about to
                    // overwrite this trace.
                    QueuePendingTerminal(state, "request_abort",
                        SafeToken(status, 40) ??
                            "gateway_exception",
                        elapsed, null,
                        "outcome=" + OutcomeOf(status, null) +
                        (detail == null ? "" : "; " + detail));
                    SetLastCompleted(state);
                    if (Current.Value == state)
                    {
                        Current.Value = null;
                        BugMonitor.CurrentTraceId = null;
                    }
                    return false;
                }
                SetLastCompleted(state);
                if (Current.Value == state)
                {
                    Current.Value = state.Previous;
                    BugMonitor.CurrentTraceId =
                        Current.Value == null
                            ? null : Current.Value.TraceId;
                }
                return true;
            }
            catch
            {
                ReleaseTerminalClaim(claimed);
                return false;
            }
        }

        public static void Event(
            string eventName,
            string toolName,
            string status,
            long? elapsedMs,
            ErrorCode? errorCode,
            string detail)
        {
            WriteEvent(eventName, toolName, status, elapsedMs, errorCode, detail, null);
        }

        public static void ExceptionEvent(string eventName, string toolName, string status, long? elapsedMs, Exception exception)
        {
            // Type name + numeric HRESULT are actionable without
            // retaining the private exception message. Ali's file:
            // provider "exception" events carried neither, so a
            // MODEL_ERROR could not be told from a transport crash.
            WriteEvent(eventName, toolName, status, elapsedMs, null,
                exception == null ? null : "type=" + exception.GetType().Name,
                exception != null ? (int?)exception.HResult : null);
        }

        /// <summary>Cosmetic PageSetup failure: exact property/stage/
        /// sheet/range/HRESULT/root cause, warning only; callers continue.</summary>
        public static void PageSetupWarning(string tool, string stage,
            string sheet, string range, string property, string value,
            Exception exception)
        {
            string detail = "stage=" + SafeToken(stage, 80) +
                ";sheet=" + SafeToken(sheet, 80) +
                ";range=" + SafeToken(range, 80) +
                ";property=" + SafeToken(property, 80) +
                ";value=" + SafeToken(value, 80) +
                ";rootCause=page_setup_cosmetic" +
                ";exceptionType=" + (exception == null ? "unknown" : exception.GetType().Name) +
                ";hresultHex=0x" + (exception == null ? 0 : exception.HResult).ToString("X8") +
                ";continued=true";
            WriteEvent("page_setup", tool, "warning_continued", null, null,
                detail, exception != null ? (int?)exception.HResult : null);
        }

        /// <summary>One PageSetup particle (snapshot / attempted /
        /// applied / readback_verified / readback_mismatch /
        /// apply_failed / rollback_* / verified): exact property,
        /// typed value kind, expected/observed/before values, sheet,
        /// range, capability, explicit-vs-cosmetic, HRESULT and root
        /// cause. Emitted by PageSetupGuard for every property.</summary>
        public static void PageSetupParticle(string tool, string stage,
            string sheet, string range, string capability,
            bool explicitRequest, string property, string valueKind,
            string status, string detail, Exception exception)
        {
            string full = "stage=" + SafeToken(stage, 80) +
                ";sheet=" + SafeToken(sheet, 80) +
                ";range=" + SafeToken(range, 80) +
                ";property=" + SafeToken(property, 80) +
                ";valueKind=" + SafeToken(valueKind, 20) +
                ";explicit=" + explicitRequest +
                (string.IsNullOrEmpty(capability) ? ""
                    : ";capability=" + SafeToken(capability, 100)) +
                (string.IsNullOrEmpty(detail) ? "" : ";" + detail) +
                (exception == null ? ""
                    : ";exceptionType=" + exception.GetType().Name +
                      ";hresultHex=0x" +
                      exception.HResult.ToString("X8"));
            WriteEvent("page_setup", tool, status, null, null, full,
                exception != null ? (int?)exception.HResult : null);
        }

        /// <summary>Skill/plan transition ledger particle: every state
        /// change with step identity and check provenance in detail
        /// (stepId/stepIndex/stepCount/tool/capability/checkKinds/
        /// checkCount/provenance/fromState/toState/attempt). Domain
        /// is "plan" or "skill"; event plan_transition /
        /// skill_transition, always critical.</summary>
        public static void Transition(string domain, string transition,
            string tool, string detail)
        {
            string d = SafeToken(domain, 20) ?? "plan";
            Event(d + "_transition", tool,
                SafeToken(transition, 60) ?? "transition",
                null, null,
                "transition=" + (SafeToken(transition, 60) ??
                    "transition") +
                (string.IsNullOrEmpty(detail) ? "" : ";" + detail));
        }

        /// <summary>Non-bug imperfection particle (Ali: monitor also
        /// records colour/style/layout/wording imperfections, not
        /// only bugs): aspect + surface + expected/observed tokens.
        /// Warning severity so summaries surface it; never a failure
        /// outcome by itself.</summary>
        public static void Imperfection(string aspect, string surface,
            string expected, string observed, string detail)
        {
            Event("imperfection", null, "observed", null, null,
                "aspect=" + (SafeToken(aspect, 40) ?? "other") +
                ";surface=" + (SafeToken(surface, 80) ?? "unknown") +
                ";expected=" + (SafeToken(expected, 100) ?? "unknown") +
                ";observed=" + (SafeToken(observed, 100) ?? "unknown") +
                ";rootCause=imperfection_" +
                    (SafeToken(aspect, 40) ?? "other") +
                (string.IsNullOrEmpty(detail) ? "" : ";" + detail));
        }

        private static long _activitySeq;

        /// <summary>Monotonic activity identity: the emitted particle
        /// and the rendered/not-shown particle carry the same
        /// activityId, so emission can be correlated with what
        /// actually reached the screen, line by line.</summary>
        public static long NextActivityId()
        {
            return Interlocked.Increment(ref _activitySeq);
        }

        /// <summary>Record one user-interface action (click/selection).
        /// Action is a stable token (send, stop, tab_settings, ...);
        /// detail carries metadata only (mode, provider id, counts) —
        /// never typed text, document content or keys.</summary>
        private static string _lastUiAction;
        private static long _lastUiTicks;
        private static int _suppressedUiRepeats;
        private static string _suppressedUiAction;
        private static int _suppressedUiRepeatsTotal;

        /// <summary>Cumulative programmatic UI repeats suppressed this
        /// session (dedupe evidence, exported in the bug report).</summary>
        internal static int SuppressedUiRepeatsTotal
        {
            get { lock (UiGate) return _suppressedUiRepeatsTotal; }
        }
        private static long _uiClickSeq;
        private static readonly object UiGate = new object();

        public static void Ui(string action, string detail = null)
        {
            // Every real click is recorded particle-by-particle (Ali:
            // monitor must capture each click). Only programmatic
            // repeats dedupe within one second: show_* (TabChat
            // Checked firing on failed pane creation flooded
            // show_chat) and reference_changed (134 events in Ali's
            // 2026-12-21 file, evicting real evidence from the
            // 500-event cap). Suppressed repeats are counted into
            // the next recorded click, never silently lost.
            string a = action ?? "";
            int suppressed = 0;
            string suppressedAction = null;
            lock (UiGate)
            {
                long now = Stopwatch.GetTimestamp();
                string key = a + "|" + (detail ?? "");
                bool programmatic = a.StartsWith("show_",
                        StringComparison.Ordinal) ||
                    a == "reference_changed";
                if (programmatic && key == _lastUiAction &&
                    now - _lastUiTicks < Stopwatch.Frequency)
                {
                    _suppressedUiRepeats++;
                    _suppressedUiRepeatsTotal++;
                    _suppressedUiAction = a;
                    return;
                }
                _lastUiAction = key;
                _lastUiTicks = now;
                // Attribution: suppressed repeats belong to THEIR
                // action, not whichever click came next.
                suppressed = _suppressedUiRepeats;
                suppressedAction = _suppressedUiAction;
                _suppressedUiRepeats = 0;
                _suppressedUiAction = null;
            }
            long click = Interlocked.Increment(ref _uiClickSeq);
            string particle = "click=" + click +
                (suppressed > 0 ? ";suppressedRepeats=" + suppressed +
                    ";suppressedAction=" +
                    (SafeToken(suppressedAction, 60) ?? "unknown") : "") +
                (string.IsNullOrEmpty(detail) ? "" : ";" + detail);
            Event("ui_click", null, action, null, null, particle);
        }

        /// <summary>Record one settings/provider/model action with its
        /// outcome and measured duration (ids/counts only).</summary>
        public static void Settings(string operation, string status,
            long? durationMs, string detail = null)
        {
            Event(operation, null, status, durationMs, null, detail);
        }

        /// <summary>Export outcome particle (diagnostics/recipes/report):
        /// saved/cancelled/invalid_path/failed with duration and counts
        /// only — never the destination path or file content. The click
        /// alone (Ui export_*) proved nothing about the outcome.</summary>
        public static void Export(string kind, string status,
            long? durationMs, string detail = null)
        {
            Event("export_" + (SafeToken(kind, 40) ?? "report"), null,
                status, durationMs, null, detail);
        }

        /// <summary>Proof the live activity box actually rendered (or
        /// why it did not): Ali's file held 117 emitted "activity"
        /// events and zero evidence any line reached the screen, so
        /// "activity shows nothing" was undiagnosable from the file.
        /// Status shown|not_shown; detail is flags/counts only.</summary>
        public static void ActivityDisplay(string status, string detail)
        {
            Event("activity_display", null, status, null, null, detail);
        }

        public static void ActivityDisplay(long activityId,
            string status, string detail)
        {
            Event("activity_display", null, status, null, null,
                "activityId=" + activityId +
                (string.IsNullOrEmpty(detail) ? "" : ";" + detail));
        }

        /// <summary>Full chat text particle (temporary debugging, Ali):
        /// one user message or one model reply, start to end, with the
        /// selected provider/model identity from the trace state.
        /// Caller gates on Settings.MonitorFullChatTextEnabled (default
        /// on, opt-out in Settings). Secret-redacted here regardless:
        /// API keys/tokens/passwords/URLs/emails/paths never recorded.
        /// Bounded at 32000 chars with an explicit truncated flag and
        /// the original length, so "full" is never silently partial.</summary>
        public static void ChatText(string role, string text, string detail)
        {
            if (text == null) return;
            WriteRichEvent("chat_text", SafeToken(role, 40) ?? "unknown",
                detail, "chatText", text, 32000, null, null);
        }

        /// <summary>Exact user-visible error/refusal/outcome text with
        /// particle-level why: canonical whyNoValidAnswer token plus
        /// capability/tool-call evidence particles (transport, finish
        /// reason, counts, error category). Provider/model identity
        /// comes from the trace state. Same redaction as ChatText.</summary>
        public static void UserVisibleOutcome(string kind,
            string exactText, string whyNoValidAnswer, string evidence)
        {
            if (exactText == null) return;
            WriteRichEvent("user_visible_outcome",
                SafeToken(kind, 60) ?? "outcome",
                string.IsNullOrEmpty(evidence) ? null
                    : "evidence=" + evidence,
                "userVisibleText", exactText, 4000,
                SafeToken(whyNoValidAnswer, 80), evidence);
        }

        private static void WriteRichEvent(string eventName, string status,
            string detail, string textField, string text, int maxChars,
            string why, string evidence)
        {
            lock (SeqGate) try
            {
                // Same 30s carry-over expiry as WriteEvent: rich
                // text long after a request must not be attributed
                // to that request's trace/provider/model forever.
                // Claimed = closed: a forked branch's chat text
                // attached to the completed trace indefinitely;
                // route it through the bounded last-completed
                // window instead.
                var state = Current.Value;
                if (IsTerminalClaimed(state)) state = null;
                if (state == null)
                {
                    long doneTicks;
                    TraceState done =
                        LastCompletedSnapshot(out doneTicks);
                    if (done != null &&
                        ElapsedMs(doneTicks) < 30000)
                        state = done;
                }
                string traceId = state != null ? state.TraceId : "no-trace";
                string provider = state != null ? state.Provider : null;
                string model = state != null ? state.Model : null;
                string host = state != null ? state.Host : null;
                // Bound before redaction (headroom for a secret
                // straddling the cut) and flag truncation from the
                // ORIGINAL length: redaction shrinking a >max text
                // under max used to claim the full text was kept.
                string window = text.Length <= maxChars + 16384
                    ? text : text.Substring(0, maxChars + 16384);
                string redacted = LogRedactor.RemoveChars(
                    LogRedactor.RedactForExport(window), '\0');
                bool truncated = text.Length > maxChars ||
                    redacted.Length > maxChars;
                // Redaction can shrink over-cap text BELOW the
                // cap: Substring(maxChars) then threw and the
                // whole rich event vanished silently.
                string recorded = redacted.Length > maxChars
                    ? redacted.Substring(0, maxChars) : redacted;
                if (recorded.Length > 0 &&
                    char.IsHighSurrogate(recorded[recorded.Length - 1]))
                    recorded = recorded.Substring(0,
                        recorded.Length - 1);
                long seq; DateTime utc;
                lock (SeqGate)
                {
                    seq = Interlocked.Increment(ref _sequence);
                    utc = BugMonitor.MonotonicUtcNow();
                }
                long richElapsedMs = state != null
                    ? ElapsedMs(state.StartedTicks) : 0;
                string richSeverity = eventName == "user_visible_outcome"
                    ? ((status ?? "").ToLowerInvariant() == "error" ? "error"
                        : (status ?? "").ToLowerInvariant() == "deterministic_build" ? "info"
                        : "warning")
                    : "info";
                var o = new JObject
                {
                    ["seq"] = seq,
                    ["seqSpace"] = "journal",
                    ["journalSeq"] = seq,
                    ["source"] = "journal",
                    ["severity"] = richSeverity,
                    ["sessionId"] = BugMonitor.CurrentSessionId,
                    ["tsUtc"] = BugMonitor.FormatUtc(utc),
                    ["tsLocal"] = BugMonitor.FormatLocal(utc),
                    ["traceId"] = traceId,
                    ["thread"] = Thread.CurrentThread.ManagedThreadId,
                    ["processId"] = ProcessId,
                    ["category"] = CategoryOf(eventName),
                    ["event"] = eventName,
                    ["operation"] = eventName,
                    ["status"] = status,
                    ["summary"] = eventName + " " + status +
                        " chars=" + text.Length +
                        (truncated ? " truncated" : ""),
                    ["durationMs"] = Math.Max(richElapsedMs,
                        RichDurationMs(detail, evidence)),
                    ["officeVersion"] = Logger.OfficeVersion ?? "",
                    ["originalChars"] = text.Length,
                    ["recordedChars"] = recorded.Length,
                    ["truncated"] = truncated,
                    [textField] = recorded
                };
                if (!string.IsNullOrEmpty(host)) o["host"] = host;
                if (!string.IsNullOrEmpty(provider)) o["provider"] = provider;
                if (!string.IsNullOrEmpty(model)) o["model"] = model;
                string statusLower = (status ?? "")
                    .ToLowerInvariant();
                string richOutcome = eventName == "user_visible_outcome"
                    ? (statusLower == "error" ? "failure"
                        : statusLower == "deterministic_build" ? "success"
                        : "ambiguous")
                    : OutcomeOf(status, detail);
                o["outcome"] = richOutcome;
                AddStructuredFields(o, null, detail);
                string safeDetail = SafeDetail(detail, 900);
                if (!string.IsNullOrEmpty(safeDetail)) o["detail"] = safeDetail;
                if (!string.IsNullOrEmpty(why)) o["whyNoValidAnswer"] = why;
                if (!string.IsNullOrEmpty(evidence))
                    o["evidence"] = SafeDetail(evidence, 900);
                bool richJsonOk =
                    Logger.RuntimeEventJson(o.ToString(Formatting.None));
                // A refused/failed monitor record must be counted,
                // not silently dropped (sink-failure accounting).
                bool richMonitorOk = BugMonitor.RecordRich(
                    richSeverity,
                    CategoryOf(eventName), eventName, status,
                    eventName + " " + status + " chars=" + text.Length,
                    "status=" + status +
                    "; journalSeq=" + seq +
                    (string.IsNullOrEmpty(provider) ? "" : "; provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : "; model=" + model) +
                    (string.IsNullOrEmpty(why) ? "" : "; why=" + why) +
                    "; chars=" + text.Length +
                    "; totalMs=" + Math.Max(richElapsedMs,
                        RichDurationMs(detail, evidence)) +
                    "; truncated=" + truncated +
                    "; outcome=" + richOutcome +
                    (string.IsNullOrEmpty(safeDetail) ? "" : "; " + safeDetail),
                    host, Logger.OfficeVersion, traceId,
                    textField, recorded, text.Length, truncated,
                    provider, model, why, evidence);
                if (!richMonitorOk)
                    Logger.NoteSinkFailure("bug-monitor",
                        "record_failed");
                Logger.RuntimeJourney("seq=" + seq +
                    " tsLocal=" + BugMonitor.FormatLocal(utc) +
                    " trace=" + traceId +
                    " category=" + CategoryOf(eventName) +
                    " event=" + eventName +
                    (string.IsNullOrEmpty(provider) ? "" : " provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : " model=" + model) +
                    " status=" + status + " chars=" + text.Length +
                    (string.IsNullOrEmpty(why) ? "" : " why=" + why));
                NoteSinkFailure(eventName, seq, richJsonOk,
                    richMonitorOk, true, host, traceId);
            }
            catch
            {
                // Journal failures must never interrupt chat
                // execution -- but they are counted, not invisible.
                Logger.NoteSinkFailure("journal", "write_threw");
            }
        }

        private static long RichDurationMs(string detail,
            string evidence)
        {
            foreach (string source in new[] { detail, evidence })
            {
                string token = ExtractDetailToken(source, "totalMs") ??
                    ExtractDetailToken(source, "durationMs") ??
                    ExtractDetailToken(source, "elapsedMs");
                long value;
                if (token != null && long.TryParse(token, out value))
                    return Math.Max(0, value);
            }
            return 0;
        }

        private static bool WriteTerminalEvent(string eventName,
            string toolName, string status, long? elapsedMs,
            ErrorCode? errorCode, string detail, int? hresult)
        {
            WritingTerminal.Value++;
            try
            {
                return WriteEvent(eventName, toolName, status,
                    elapsedMs, errorCode, detail, hresult);
            }
            finally { WritingTerminal.Value--; }
        }

        // Bool: terminal callers must know whether ANY sink
        // recorded the event before releasing the trace.
        // SeqGate held across seq assignment AND sink writes so
        // file order never contradicts seq order.
        private static bool WriteEvent(string eventName, string toolName, string status, long? elapsedMs,
            ErrorCode? errorCode, string detail, int? hresult)
        {
            bool anySinkOk = false;
            lock (SeqGate) try
            {
                // ErrorCode.None is not an error: it wrote
                // errorCode=None and forced failure severity.
                if (errorCode.HasValue &&
                    errorCode.Value == ErrorCode.None)
                    errorCode = null;
                var state = Current.Value;
                // Forked branch of a completed trace: its events
                // attached to the closed trace after
                // request_complete with no expiry. Only the
                // claimer's own terminal write (request_complete/
                // request_abort) may use a claimed state; other
                // events fall through to the last-completed
                // window / no-trace like a cleared trace.
                if (IsTerminalClaimed(state) &&
                    WritingTerminal.Value == 0)
                    state = null;
                if (state == null &&
                    (eventName == "request_phase" ||
                     eventName == "activity" ||
                     eventName == "activity_display" ||
                     eventName == "user_visible_outcome"))
                {
                    long doneTicks;
                    TraceState done =
                        LastCompletedSnapshot(out doneTicks);
                    if (done != null &&
                        ElapsedMs(doneTicks) < 30000)
                        state = done;
                }
                string traceId = state != null ? state.TraceId : "no-trace";
                string provider = state != null ? state.Provider : null;
                string model = state != null ? state.Model : null;
                string host = state != null ? state.Host : null;

                string safeEvent = SafeToken(eventName, 80);
                string safeTool = SafeToken(toolName, 100);
                string safeStatus = SafeToken(status, 80);
                string safeDetail = SafeDetail(detail, 900);
                // Bounded scan window: token extraction and
                // outcome parsing scanned a multi-MB detail
                // whole under SinkGate; recorded detail is
                // capped at 900 chars regardless.
                string detailWindow = detail != null &&
                    detail.Length > 16384
                    ? detail.Substring(0, 16384) : detail;
                string capability = ExtractDetailToken(detailWindow, "capability");
                string category = CategoryOf(safeEvent, safeTool, capability);
                string outcome = OutcomeOf(safeStatus, detailWindow);
                long durationMs = elapsedMs.HasValue
                    ? Math.Max(0, elapsedMs.Value) : 0;
                string summary = SummaryOf(category, safeEvent, safeStatus,
                    safeTool, durationMs, errorCode, hresult);
                bool failure = hresult.HasValue || errorCode.HasValue ||
                    IsFailureStatus(safeStatus) ||
                    IsFailureEvent(safeEvent, safeStatus);
                string severity = IsTerminalFailure(safeEvent, safeStatus)
                    ? "error" : failure || outcome == "ambiguous" ||
                        safeEvent == "imperfection"
                        ? "warning" : "info";
                long seq; DateTime utc;
                lock (SeqGate)
                {
                    seq = Interlocked.Increment(ref _sequence);
                    utc = BugMonitor.MonotonicUtcNow();
                }

                var o = new JObject
                {
                    ["seq"] = seq,
                    ["seqSpace"] = "journal",
                    ["journalSeq"] = seq,
                    ["source"] = "journal",
                    ["severity"] = severity,
                    ["sessionId"] = BugMonitor.CurrentSessionId,
                    ["tsUtc"] = BugMonitor.FormatUtc(utc),
                    ["tsLocal"] = BugMonitor.FormatLocal(utc),
                    ["traceId"] = traceId,
                    ["thread"] = Thread.CurrentThread.ManagedThreadId,
                    ["processId"] = ProcessId,
                    ["category"] = category,
                    ["event"] = safeEvent,
                    ["operation"] = safeEvent,
                    ["status"] = safeStatus ?? "recorded",
                    ["summary"] = summary,
                    ["durationMs"] = durationMs,
                    ["officeVersion"] = Logger.OfficeVersion ?? ""
                };
                if (!string.IsNullOrEmpty(host)) o["host"] = host;
                if (!string.IsNullOrEmpty(provider)) o["provider"] = provider;
                if (!string.IsNullOrEmpty(model)) o["model"] = model;
                if (!string.IsNullOrEmpty(safeTool)) o["tool"] = safeTool;
                o["outcome"] = outcome;
                AddStructuredFields(o, safeTool, detailWindow);
                if (elapsedMs.HasValue) o["elapsedMs"] = durationMs;
                if (errorCode.HasValue) o["errorCode"] = errorCode.Value.ToString();
                if (hresult.HasValue) o["hresult"] = hresult.Value;
                if (!string.IsNullOrEmpty(safeDetail)) o["detail"] = safeDetail;
                if (detail != null && detail.Length > 900)
                {
                    o["detailTruncated"] = true;
                    o["detailOriginalChars"] = detail.Length;
                }

                bool jsonOk =
                    Logger.RuntimeEventJson(o.ToString(Formatting.None));
                anySinkOk = jsonOk;

                // Bug-monitor flight recorder: every provider/tool stage is
                // a breadcrumb; failures are also persisted to
                // omnix-bugs.json with category + trace correlation.
                bool monitorOk = BugMonitor.RecordStructured(severity,
                    category, safeEvent, safeStatus, summary,
                    "status=" + (safeStatus ?? "") +
                    "; journalSeq=" + seq +
                    (string.IsNullOrEmpty(safeTool) ? "" : "; tool=" + safeTool) +
                    (elapsedMs.HasValue ? "; elapsedMs=" + durationMs : "") +
                    (errorCode.HasValue ? "; errorCode=" + errorCode.Value : "") +
                    (hresult.HasValue ? "; hresult=0x" + hresult.Value.ToString("X8") : "") +
                    (string.IsNullOrEmpty(provider) ? "" : "; provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : "; model=" + model) +
                    "; outcome=" + outcome +
                    (string.IsNullOrEmpty(safeDetail) ? "" : "; " + safeDetail),
                    durationMs, null, host, Logger.OfficeVersion, traceId,
                    // Persist every event (info coalesced by BugMonitor):
                    // nothing relevant stays only in a breadcrumb, and
                    // the summary counts/wait phases cover the whole run.
                    true);
                anySinkOk = anySinkOk || monitorOk;
                if (!monitorOk)
                    Logger.NoteSinkFailure("bug-monitor",
                        "record_failed");

                var line = new StringBuilder();
                line.Append("seq=").Append(seq)
                    .Append(" session=")
                    .Append(BugMonitor.CurrentSessionId)
                    .Append(" process=").Append(ProcessId)
                    .Append(" tsLocal=").Append(BugMonitor.FormatLocal(utc))
                    .Append(" trace=").Append(traceId)
                    .Append(" category=").Append(category)
                    .Append(" event=").Append(safeEvent);
                if (!string.IsNullOrEmpty(provider)) line.Append(" provider=").Append(provider);
                if (!string.IsNullOrEmpty(model)) line.Append(" model=").Append(model);
                if (!string.IsNullOrEmpty(safeTool)) line.Append(" tool=").Append(safeTool);
                if (!string.IsNullOrEmpty(safeStatus)) line.Append(" status=").Append(safeStatus);
                line.Append(" durationMs=").Append(durationMs);
                if (elapsedMs.HasValue) line.Append(" elapsedMs=").Append(durationMs);
                if (errorCode.HasValue) line.Append(" error=").Append(errorCode.Value);
                if (!string.IsNullOrEmpty(safeDetail)) line.Append(" detail=").Append(safeDetail);
                bool journeyOk =
                    Logger.RuntimeJourney(line.ToString());
                anySinkOk = jsonOk || monitorOk || journeyOk;
                NoteSinkFailure(safeEvent, seq, jsonOk, monitorOk,
                    journeyOk, host, traceId);
                return anySinkOk;
            }
            catch
            {
                // Journal failures must never interrupt Office or
                // provider execution -- but they are counted. A
                // throw after a sink landed must not report
                // all-failed: the caller queued a pending retry
                // that duplicated the terminal in succeeded sinks.
                Logger.NoteSinkFailure("journal", "write_threw");
                return anySinkOk;
            }
        }

        /// <summary>A dropped sink is itself a monitor particle:
        /// multi-sink writes are not atomic, so the gap must be
        /// recorded with the journal seq that reconciles sinks.</summary>
        // Markers that failed in a sink are queued (bounded)
        // and retried on the next journal activity: single-try
        // with the result ignored left the seq gap unmarked
        // forever when the surviving sink hiccuped once.
        private sealed class PendingMarker
        {
            public string JsonLine;
            public string JourneyLine;
            public string EventName;
            public string Detail;
            public string Host;
            public string TraceId;
            public bool JsonDone;
            public bool JourneyDone;
            public bool MonitorDone;
            public int Attempts;
        }
        private static readonly System.Collections.Generic
            .List<PendingMarker> PendingMarkers =
            new System.Collections.Generic.List<PendingMarker>();
        private static readonly object PendingMarkerGate =
            new object();
        internal static int PendingMarkerCount
        {
            get
            {
                lock (PendingMarkerGate)
                    return PendingMarkers.Count;
            }
        }

        private static bool TryMarkerSink(
            PendingMarker marker)
        {
            if (!marker.JsonDone)
            {
                try
                {
                    marker.JsonDone =
                        Logger.RuntimeEventJson(marker.JsonLine);
                }
                catch { }
            }
            if (!marker.JourneyDone)
            {
                try
                {
                    marker.JourneyDone = Logger.RuntimeJourney(
                        marker.JourneyLine);
                }
                catch { }
            }
            if (!marker.MonitorDone)
            {
                try
                {
                    marker.MonitorDone =
                        BugMonitor.RecordStructured("warning",
                            "self_check", "journal_sink_failure",
                            "sink_dropped",
                            "Journal sink failure for " +
                                marker.EventName,
                            marker.Detail, 0, null, marker.Host,
                            Logger.OfficeVersion, marker.TraceId,
                            true);
                }
                catch { }
            }
            return marker.JsonDone && marker.JourneyDone &&
                marker.MonitorDone;
        }

        private static void RetryPendingMarkers()
        {
            PendingMarker[] snapshot;
            lock (PendingMarkerGate)
                snapshot = PendingMarkers.ToArray();
            foreach (PendingMarker marker in snapshot)
            {
                marker.Attempts++;
                if (TryMarkerSink(marker) ||
                    marker.Attempts >= 8)
                    lock (PendingMarkerGate)
                        PendingMarkers.Remove(marker);
            }
        }

        internal static void NoteSinkFailure(string eventName,
            long seq, bool jsonOk, bool monitorOk, bool journeyOk,
            string host, string traceId)
        {
            RetryPendingMarkers();
            if (jsonOk && monitorOk && journeyOk) return;
            string detail = "journalSeq=" + seq +
                ";runtimeEvents=" + jsonOk +
                ";bugMonitor=" + monitorOk +
                ";runtimeJourney=" + journeyOk;
            // Marker in EVERY sink, not only BugMonitor: when
            // the monitor sink itself dropped, the marker was
            // attempted only there and no surviving sink marked
            // the gap, leaving seq divergence unreconcilable.
            // Fresh marker seq: reusing the original seq put
            // two lines with one seq in a sink and broke the
            // reconciliation the marker exists to provide.
            long markerSeq = Interlocked.Increment(ref _sequence);
            DateTime markerUtc = BugMonitor.MonotonicUtcNow();
            var marker = new PendingMarker
            {
                JsonLine = new JObject
                {
                    ["seq"] = markerSeq,
                    ["sessionId"] = BugMonitor.CurrentSessionId,
                    ["tsUtc"] = BugMonitor.FormatUtc(markerUtc),
                    ["tsLocal"] = BugMonitor.FormatLocal(markerUtc),
                    ["traceId"] = traceId ?? "no-trace",
                    ["category"] = "self_check",
                    ["event"] = "journal_sink_failure",
                    ["operation"] = "journal_sink_failure",
                    ["status"] = "sink_dropped",
                    ["outcome"] = "failure",
                    ["durationMs"] = 0,
                    ["detail"] = detail,
                    ["forEvent"] = eventName
                }.ToString(Formatting.None),
                JourneyLine = "seq=" + markerSeq +
                    " event=journal_sink_failure" +
                    " status=sink_dropped forEvent=" + eventName +
                    " " + LogRedactor.ReplaceChar(detail, ';', ' '),
                EventName = eventName,
                Detail = detail,
                Host = host,
                TraceId = traceId,
                Attempts = 1
            };
            if (!TryMarkerSink(marker))
                lock (PendingMarkerGate)
                {
                    if (PendingMarkers.Count >= 16)
                        PendingMarkers.RemoveAt(0);
                    PendingMarkers.Add(marker);
                }
        }

        /// <summary>Failure-shaped statuses are warning-severity so
        /// summary.failureCount/lastFailure see them. Exact-match
        /// lists missed Ali's database_apply incomplete_visible and
        /// plan_submit_failed_visible (recorded as info), skill_gate
        /// reject and stage verification_failed.</summary>
        internal static bool IsFailureStatus(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            // Negated/recovered statuses are not failures:
            // error_free, no_error, nonempty (contains "empty"),
            // failover_recovered and observed (imperfection) were
            // all counted as failures by substring matching.
            if (s == "observed" || s == "recovered" ||
                s.EndsWith("_recovered", StringComparison.Ordinal))
                return false;
            // Negated/clean forms contain failure substrings:
            // nonempty ("empty"), errorless/no_error ("error"),
            // untruncated/not_truncated ("truncat"),
            // failover_completed ("fail"). Strip the negated
            // forms before the substring checks so a compound
            // like nonempty_but_failed still counts, while the
            // clean status alone does not poison failure counts.
            foreach (string clean in new[]
            {
                "nonempty", "non_empty", "non-empty",
                "errorless", "no_error", "no-error", "noerror",
                "error_free", "error-free", "failure_free",
                "failure-free", "fail_free", "fail-free",
                "untruncated", "not_truncated", "not-truncated",
                "failover_completed", "failover_success",
                "failover_succeeded", "not_failed", "unfailed",
                "no_failure", "no_failures"
            })
                s = s.Replace(clean, "clean");
            if (s == "clean") return false;
            // Segment negation: failover_failed and
            // no_error_but_failed ARE failures (a later failure
            // segment wins); error_free / no_error / not_empty /
            // nonempty are not. Substring negation got both wrong.
            {
                string[] seg = s.Split('_');
                bool negatedOnly = true;
                for (int i = 0; i < seg.Length; i++)
                {
                    bool failureSeg = seg[i].IndexOf("fail",
                            StringComparison.Ordinal) >= 0 ||
                        seg[i] == "error" || seg[i] == "empty";
                    if (!failureSeg) continue;
                    bool negated = seg[i] == "failover" ||
                        seg[i] == "nonempty" ||
                        (i > 0 && (seg[i - 1] == "no" ||
                            seg[i - 1] == "not" ||
                            seg[i - 1] == "non" ||
                            seg[i - 1] == "without")) ||
                        (i + 1 < seg.Length && seg[i + 1] == "free");
                    if (!negated) { negatedOnly = false; break; }
                }
                if (negatedOnly && (s.IndexOf("fail",
                        StringComparison.Ordinal) >= 0 ||
                    s.IndexOf("error", StringComparison.Ordinal) >= 0 ||
                    s.IndexOf("empty", StringComparison.Ordinal) >= 0))
                    return false;
            }
            // Ali file: runtime_failure, finish_length,
            // text_without_write, not_eligible, length, partial,
            // bounded_limit, safe_stop all recorded info, so
            // failureCount=10 undercounted the real failures.
            // "unsuccessful" matched no marker at all and
            // recorded outcome=other, invisible to
            // failureCount/lastFailure.
            return s.IndexOf("unsuccessful", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_successful", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("incomplete", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("truncat", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("empty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("malformed", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("refusal", StringComparison.Ordinal) >= 0 ||
                s == "exception" || s.EndsWith("_exception", StringComparison.Ordinal) ||
                s.StartsWith("cancelled_", StringComparison.Ordinal) ||
                s == "finish_content_filter" || s == "finish_pause_turn" ||
                s == "finish_error" || s == "empty_response" ||
                s == "blocked" || s == "reject" ||
                s == "rejected" || s == "handler_unavailable" ||
                s == "timeout" || s == "plan_mismatch" ||
                s == "cancelled" || s == "not_shown" ||
                s == "stopped" || s == "unavailable" ||
                s == "finish_length" || s == "length" ||
                s == "text_without_write" || s == "not_eligible" ||
                s == "partial" || s == "bounded_limit" ||
                s == "safe_stop" || s == "content_filter" ||
                s == "circuit_open" || s == "no_model_selected" ||
                s == "vision_not_supported" || s == "not_whitelisted" ||
                s == "ask_blocked_write" || s == "no_valid_answer" ||
                s == "provider_error" || s == "tripped" ||
                s == "warn_blocked" || s == "privacy_blocked" ||
                s == "readback_mismatch" || s == "apply_failed" ||
                s == "snapshot_failed" || s == "rollback_failed" ||
                s == "needs_repair" || s == "check_failed" ||
                s == "check_error" ||
                IsAmbiguousStatus(s) || s == "unknown_operation";
        }

        /// <summary>Ambiguous outcomes: something may have happened but
        /// was not verified. Never success; counted separately and
        /// warning-severity so summaries cannot hide them.</summary>
        internal static bool IsAmbiguousStatus(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            // "unambiguous" contains "ambiguous": a clean,
            // certain outcome recorded ambiguous (and as a
            // failure via IsFailureStatus).
            s = s.Replace("unambiguous", "certain")
                .Replace("not_ambiguous", "certain")
                .Replace("not-ambiguous", "certain");
            return s.IndexOf("ambiguous", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("uncertain", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("unverified", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_verified_progress", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("final_before_readback", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("model_tools_not_verified", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("unknown_outcome", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("partial", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("incomplete", StringComparison.Ordinal) >= 0;
        }

        internal static bool IsSuccessStatus(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            return s == "success" || s == "completed" ||
                s == "completed_verified" || s == "checkpoint_verified" ||
                s == "verified" || s == "built" || s == "saved" ||
                s == "exported" || s == "journalled" || s == "pass" ||
                s == "shown" || s == "loaded" || s == "loaded_composition" ||
                s == "readback_verified" || s == "rollback_verified" ||
                s == "applied" || s == "check_passed" ||
                s == "complete" || s == "imported" ||
                s == "deleted" || s == "paused" || s == "resumed" ||
                s == "toggled" || s == "updated" ||
                s == "uptodate" || s == "remote_changed" ||
                s.StartsWith("auto_loaded", StringComparison.Ordinal);
        }

        // Strict detail token: key at start or after ';' only.
        // The space boundary in ExtractDetailToken let prose
        // ("reason=provider said outcome=ambiguous") forge the
        // outcome; structured details are ';'-separated.
        private static string ExtractStrictToken(string detail,
            string key)
        {
            if (string.IsNullOrEmpty(detail)) return null;
            string marker = key + "=";
            int searchFrom = 0;
            while (searchFrom < detail.Length)
            {
                int at = detail.IndexOf(marker, searchFrom,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                bool boundary = at == 0;
                if (!boundary)
                {
                    // Tabs/newlines too: log-flattened details
                    // join tokens with ";\t", and a space-only
                    // skip missed outcome=/verified= entirely.
                    int i = at - 1;
                    while (i >= 0 && (detail[i] == ' ' ||
                           detail[i] == '\t' ||
                           detail[i] == '\r' ||
                           detail[i] == '\n')) i--;
                    boundary = i >= 0 && detail[i] == ';';
                }
                if (boundary)
                {
                    int start = at + marker.Length, end = start;
                    while (end < detail.Length &&
                           (char.IsLetterOrDigit(detail[end]) ||
                            detail[end] == '_' ||
                            detail[end] == '-'))
                        end++;
                    return end > start
                        ? detail.Substring(start, end - start)
                        : null;
                }
                searchFrom = at + marker.Length;
            }
            return null;
        }

        /// <summary>Canonical outcome: success|failure|ambiguous|other.
        /// Ambiguous wins over a success-shaped status whenever the
        /// detail says unverified / failed writes / outcome=ambiguous.</summary>
        internal static string OutcomeOf(string status, string detail)
        {
            string s = (status ?? "").ToLowerInvariant();
            // Boundary tokens only: provider/exception text like
            // "reason=provider said outcome=ambiguous" flipped
            // the outcome by substring/space-boundary matching.
            string outcomeToken = ExtractStrictToken(detail,
                "outcome");
            string outcomeValue = outcomeToken == null ? null
                : outcomeToken.ToLowerInvariant();
            if (IsAmbiguousStatus(s) ||
                outcomeValue == "ambiguous")
                return "ambiguous";
            // The caller's computed outcome (CompleteRequest) is
            // authoritative: success+mutation+0 writes recorded
            // outcome=failure in detail but success in the field.
            if (outcomeValue == "failure")
                return "failure";
            if (s == "observed") return "other"; // imperfection
            if (IsFailureStatus(s)) return "failure";
            // verified=false / failedWrites>0 make even an
            // outcome=success detail ambiguous: the success
            // short-circuit used to run first and fold the
            // unverified outcome into the success count.
            string verifiedToken = ExtractStrictToken(
                detail, "verified");
            // verified=0 / verified=no are the same
            // unverified signal as verified=false.
            if (verifiedToken != null &&
                (verifiedToken.Equals("false",
                    StringComparison.OrdinalIgnoreCase) ||
                 verifiedToken == "0" ||
                 verifiedToken.Equals("no",
                    StringComparison.OrdinalIgnoreCase)))
                return "ambiguous";
            string failed = ExtractDetailToken(detail, "failedWrites");
            int failedCount;
            if (failed != null &&
                int.TryParse(failed, out failedCount) && failedCount > 0)
                return "ambiguous";
            if (s == "deterministic_build") return "success";
            if (outcomeValue == "success")
                return "success";
            if (IsSuccessStatus(s))
                return "success";
            return "other";
        }

        /// <summary>Structured capability/skill/mode fields extracted
        /// from the detail tokens callers already emit (capability=,
        /// skill=, mode=), so summaries count them without parsing
        /// free text. Skill may be a "+"-joined ordered list.</summary>
        internal static readonly string[] StructuredFields = new[]
        {
            "stage", "sheet", "range", "property", "provider",
            "model", "rootCause", "phase", "step", "target",
            "successfulWrites", "failedWrites", "verified",
            "hresultHex", "exceptionType",
            // PageSetup particles, transition ledger, activity
            // correlation, imperfections:
            "valueKind", "expected", "observed", "before", "explicit",
            "continued", "properties", "activityId", "generation",
            "lines", "kind", "transition", "fromState", "toState",
            "stepId", "stepIndex", "stepCount", "attempt",
            "checkKind", "checkKinds", "checkCount", "provenance",
            "aspect", "surface", "reason", "version", "rejections",
            "stepMs", "totalMs", "click", "suppressedRepeats",
            "errorCode", "http", "waitingFor", "suppressedAction",
            "detailTruncated",
            // Wait-phase attribution (mon1207): how long the
            // previous phase waited and for what.
            "previousPhase", "previousElapsedMs",
            "phaseElapsedMs"
        };

        internal static bool IsNumericField(string field)
        {
            return field != null && NumericFields.Contains(field);
        }

        private static readonly System.Collections.Generic.HashSet<string>
            NumericFields =
            new System.Collections.Generic.HashSet<string>(new[]
            {
                "successfulWrites", "failedWrites", "properties",
                "activityId", "generation", "lines", "stepIndex",
                "stepCount", "attempt", "checkCount", "rejections",
                "stepMs", "totalMs", "click", "suppressedRepeats",
                "http", "previousElapsedMs", "phaseElapsedMs"
            });

        internal static void AddStructuredFields(JObject o, string tool,
            string detail)
        {
            if (o == null) return;
            var tokens = ParseDetailTokens(detail);
            string capability;
            tokens.TryGetValue("capability", out capability);
            if (!string.IsNullOrEmpty(capability))
                o["capability"] = SafeToken(capability, 100);
            string skill;
            tokens.TryGetValue("skill", out skill);
            if (!string.IsNullOrEmpty(skill))
                o["skill"] = SafeToken(skill, 160);
            string mode;
            tokens.TryGetValue("mode", out mode);
            if (!string.IsNullOrEmpty(mode))
                o["mode"] = SafeToken(mode.ToLowerInvariant(), 32);
            foreach (string field in StructuredFields)
            {
                string value;
                tokens.TryGetValue(field, out value);
                if (string.IsNullOrEmpty(value) || o[field] != null)
                    continue;
                // Typed where the meaning is typed: verified/explicit
                // booleans and counts/ids numbers, so consumers never
                // parse "True"/"3" strings (DiagnosticReport's bool/
                // int checks silently dropped the string forms).
                bool boolValue;
                long longValue;
                if ((field == "verified" || field == "explicit" ||
                     field == "continued") &&
                    bool.TryParse(value, out boolValue))
                    o[field] = boolValue;
                else if (NumericFields.Contains(field) &&
                    long.TryParse(value, out longValue))
                    o[field] = longValue;
                else
                    o[field] = SafeToken(value,
                        field == "model" ? 160 : 100);
            }
            string evName = ((string)o["event"] ?? "")
                .ToLowerInvariant();
            string evStatus = (string)o["status"] ?? "";
            o["critical"] =
                evName.IndexOf("database", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("page_setup", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("request_complete", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("write_", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("skill_gate", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("execution_plan", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("_transition", StringComparison.Ordinal) >= 0 ||
                evName.IndexOf("postcondition", StringComparison.Ordinal) >= 0 ||
                evName == "imperfection" ||
                IsFailureStatus(evStatus);
        }

        /// <summary>Single-pass detail token map (first value per
        /// key wins, same boundary/charset rules as
        /// ExtractDetailToken). Structured-field extraction used to
        /// rescan the detail once per field; with the expanded field
        /// set that measurably slowed every recorded event.</summary>
        internal static System.Collections.Generic.Dictionary<string,string>
            ParseDetailTokens(string detail)
        {
            var map = new System.Collections.Generic
                .Dictionary<string,string>(
                    StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(detail)) return map;
            int i = 0;
            while (i < detail.Length)
            {
                int eq = detail.IndexOf('=', i);
                if (eq < 0) break;
                int keyStart = eq;
                while (keyStart > 0 &&
                       (char.IsLetterOrDigit(detail[keyStart - 1]) ||
                        detail[keyStart - 1] == '_'))
                    keyStart--;
                int valueEnd = eq + 1;
                while (valueEnd < detail.Length &&
                       (char.IsLetterOrDigit(detail[valueEnd]) ||
                        detail[valueEnd] == '_' ||
                        detail[valueEnd] == '-' ||
                        detail[valueEnd] == '.' ||
                        detail[valueEnd] == '+' ||
                        detail[valueEnd] == '/' ||
                        detail[valueEnd] == ':' ||
                        detail[valueEnd] == '$' ||
                        detail[valueEnd] == '!' ||
                        // Multi-area print range A1:B2,C3:D4:
                        // comma continues only when a new area
                        // follows, comma-separated tokens split.
                        (detail[valueEnd] == ',' &&
                            IsRangeAreaStart(detail, valueEnd + 1))))
                    valueEnd++;
                if (keyStart < eq && valueEnd > eq + 1 &&
                    (keyStart == 0 || detail[keyStart - 1] == ';' ||
                     detail[keyStart - 1] == ' ' ||
                     detail[keyStart - 1] == '\t' ||
                     detail[keyStart - 1] == '\r' ||
                     detail[keyStart - 1] == '\n' ||
                     detail[keyStart - 1] == ','))
                {
                    string key = detail.Substring(keyStart,
                        eq - keyStart);
                    if (!map.ContainsKey(key))
                    {
                        // Bounded token values: an unbounded value
                        // flowed into structured fields/summary keys.
                        int len = Math.Min(valueEnd - eq - 1, 256);
                        map[key] = detail.Substring(eq + 1, len);
                    }
                }
                i = Math.Max(valueEnd, eq + 1);
            }
            return map;
        }

        // $A$1 / A1 / ABC123 area start after a range comma.
        private static bool IsRangeAreaStart(string text, int at)
        {
            int i = at;
            if (i < text.Length && text[i] == '$') i++;
            int letters = 0;
            while (i < text.Length && char.IsLetter(text[i]) &&
                    letters < 4)
            { i++; letters++; }
            if (letters == 0 || letters > 3) return false;
            if (i < text.Length && text[i] == '$') i++;
            return i < text.Length && char.IsDigit(text[i]);
        }

        internal static string ExtractDetailToken(string detail, string key)
        {
            if (string.IsNullOrEmpty(detail) || string.IsNullOrEmpty(key))
                return null;
            string marker = key + "=";
            int searchFrom = 0;
            while (searchFrom < detail.Length)
            {
                int at = detail.IndexOf(marker, searchFrom,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) return null;
                // Token boundary: start or ;/space before the key, so
                // "failedWrites=" never matches key "writes".
                if (at == 0 || detail[at - 1] == ';' ||
                    detail[at - 1] == ' ' || detail[at - 1] == '\t' ||
                    detail[at - 1] == '\r' || detail[at - 1] == '\n' ||
                    detail[at - 1] == ',')
                {
                    int start = at + marker.Length, end = start;
                    while (end < detail.Length &&
                           (char.IsLetterOrDigit(detail[end]) ||
                            detail[end] == '_' || detail[end] == '-' ||
                            detail[end] == '.' || detail[end] == '+' ||
                            detail[end] == '/' || detail[end] == ':' ||
                            detail[end] == '$' || detail[end] == '!' ||
                            (detail[end] == ',' &&
                                IsRangeAreaStart(detail, end + 1))))
                        end++;
                    return end > start
                        ? detail.Substring(start, end - start) : null;
                }
                searchFrom = at + marker.Length;
            }
            return null;
        }

        internal static bool IsFailureEvent(string eventName, string status)
        {
            string e = (eventName ?? "").ToLowerInvariant();
            status = (status ?? "").ToLowerInvariant();
            if (e == "mutation_repair" || e == "tool_protocol_reject" ||
                e == "duplicate_breaker")
                return status != "recovered";
            if (e == "deterministic_fallback")
                return status == "not_eligible";
            if (e == "provider_finish" || e == "provider_call_end")
                return status == "length" || status == "finish_length" ||
                    status == "error" || status == "content_filter";
            return false;
        }

        internal static bool IsTerminalFailure(string eventName, string status)
        {
            // Case-insensitive like IsFailureStatus: "FAILED"
            // recorded outcome failure at warning severity.
            string s = (status ?? "").ToLowerInvariant();
            string e = (eventName ?? "").ToLowerInvariant();
            return s == "runtime_failure" || s == "safe_stop" ||
                ((e == "request_complete" ||
                  e == "request_abort") &&
                 (s.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
                  s == "gateway_exception" ||
                  s.EndsWith("_exception",
                      StringComparison.Ordinal) ||
                  s == "empty_response" || s == "output_truncated" ||
                  s == "bounded_limit"));
        }

        /// <summary>Stable monitor category for every journal event, so
        /// install/startup/ribbon/pane/UI/settings/provider/model/skill/
        /// tool/plan/confirmation/stage/reveal/verify/undo/error/
        /// performance/uninstall coverage is countable in the summary.</summary>
        internal static string CategoryOf(string eventName, string tool,
            string capability)
        {
            // Formula work is its own category, not buried in tool:
            // insert_formula tool or a formula-bearing capability id.
            string t = (tool ?? "").ToLowerInvariant();
            string c = (capability ?? "").ToLowerInvariant();
            if (t.IndexOf("formula", StringComparison.Ordinal) >= 0 ||
                c.IndexOf("formula", StringComparison.Ordinal) >= 0)
                return "formula";
            return CategoryOf(eventName);
        }

        internal static string CategoryOf(string eventName)
        {
            // Case-insensitive like IsFailureStatus/OutcomeOf:
            // "Provider_Call"/"DATABASE_STAGE" fell into
            // "general", splitting every category count.
            string e = (eventName ?? "").ToLowerInvariant();
            if (e.StartsWith("formula", StringComparison.Ordinal)) return "formula";
            if (e.StartsWith("export", StringComparison.Ordinal)) return "export";
            if (e.StartsWith("update", StringComparison.Ordinal)) return "update";
            if (e.StartsWith("install", StringComparison.Ordinal)) return "install";
            if (e.StartsWith("uninstall", StringComparison.Ordinal)) return "uninstall";
            if (e.StartsWith("startup", StringComparison.Ordinal) ||
                e.StartsWith("shutdown", StringComparison.Ordinal) ||
                e.StartsWith("vsto", StringComparison.Ordinal)) return "startup";
            if (e.StartsWith("ribbon", StringComparison.Ordinal)) return "ribbon";
            if (e.StartsWith("pane", StringComparison.Ordinal) ||
                e.StartsWith("taskpane", StringComparison.Ordinal)) return "pane";
            if (e.StartsWith("ui_", StringComparison.Ordinal) ||
                e == "ui_click") return "ui";
            // Emitted activity + rendered-display proof were buried
            // in "general" (117 events in Ali's file).
            if (e.StartsWith("activity", StringComparison.Ordinal)) return "activity";
            if (e.StartsWith("settings", StringComparison.Ordinal)) return "settings";
            if (e.StartsWith("provider", StringComparison.Ordinal) ||
                e.StartsWith("privacy", StringComparison.Ordinal)) return "provider";
            if (e.StartsWith("model", StringComparison.Ordinal) ||
                e.StartsWith("detect_models", StringComparison.Ordinal) ||
                e.StartsWith("test_models", StringComparison.Ordinal)) return "model";
            if (e.StartsWith("skill", StringComparison.Ordinal)) return "skill";
            if (e.StartsWith("imperfection", StringComparison.Ordinal)) return "imperfection";
            if (e.StartsWith("plan", StringComparison.Ordinal) ||
                e.StartsWith("execution_plan", StringComparison.Ordinal) ||
                e.StartsWith("task_segment", StringComparison.Ordinal) ||
                e.StartsWith("task_resume", StringComparison.Ordinal)) return "plan";
            if (e.StartsWith("write_confirmation", StringComparison.Ordinal) ||
                e.StartsWith("confirmation", StringComparison.Ordinal)) return "confirmation";
            if (e.StartsWith("page_setup", StringComparison.Ordinal)) return "stage";
            if (e.StartsWith("database_stage", StringComparison.Ordinal) ||
                e.StartsWith("stage", StringComparison.Ordinal)) return "stage";
            if (e.StartsWith("office_reveal", StringComparison.Ordinal) ||
                e.StartsWith("reveal", StringComparison.Ordinal)) return "reveal";
            if (e.StartsWith("write_verification", StringComparison.Ordinal) ||
                e.StartsWith("verification", StringComparison.Ordinal) ||
                e.StartsWith("postcondition", StringComparison.Ordinal) ||
                e.StartsWith("visual", StringComparison.Ordinal)) return "verify";
            if (e.StartsWith("change_journal", StringComparison.Ordinal) ||
                e.StartsWith("undo", StringComparison.Ordinal)) return "undo";
            if (e.StartsWith("request_phase", StringComparison.Ordinal) ||
                e.StartsWith("ui_dispatcher_gap", StringComparison.Ordinal) ||
                e.StartsWith("performance", StringComparison.Ordinal)) return "performance";
            if (e.StartsWith("tool", StringComparison.Ordinal) ||
                e.StartsWith("executor", StringComparison.Ordinal) ||
                e.StartsWith("write", StringComparison.Ordinal) ||
                e.StartsWith("database", StringComparison.Ordinal) ||
                e.StartsWith("duplicate_breaker", StringComparison.Ordinal) ||
                e.StartsWith("mutation_repair", StringComparison.Ordinal) ||
                e.StartsWith("deterministic_fallback", StringComparison.Ordinal) ||
                e.StartsWith("access_claim", StringComparison.Ordinal) ||
                e.StartsWith("host_context", StringComparison.Ordinal) ||
                e.StartsWith("preflight", StringComparison.Ordinal) ||
                e.StartsWith("agent_mode", StringComparison.Ordinal)) return "tool";
            if (e.StartsWith("chat_text", StringComparison.Ordinal)) return "chat";
            if (e.StartsWith("user_visible", StringComparison.Ordinal)) return "error";
            if (e.StartsWith("request", StringComparison.Ordinal)) return "request";
            return "general";
        }

        private static string SummaryOf(string category, string eventName,
            string status, string tool, long durationMs,
            ErrorCode? errorCode, int? hresult)
        {
            var sb = new StringBuilder();
            sb.Append(category).Append('/').Append(eventName ?? "event");
            if (!string.IsNullOrEmpty(status)) sb.Append(' ').Append(status);
            if (!string.IsNullOrEmpty(tool)) sb.Append(" tool=").Append(tool);
            if (durationMs > 0) sb.Append(" durationMs=").Append(durationMs);
            if (errorCode.HasValue) sb.Append(" error=").Append(errorCode.Value);
            if (hresult.HasValue)
                sb.Append(" hresult=0x").Append(hresult.Value.ToString("X8"));
            string s = sb.ToString();
            return s.Length <= 240 ? s : s.Substring(0, 240);
        }

        public static long ElapsedMs(long startTicks)
        {
            if (startTicks <= 0) return 0;
            long delta = Stopwatch.GetTimestamp() - startTicks;
            if (delta <= 0) return 0;
            return (long)(delta * 1000.0 / Stopwatch.Frequency);
        }

        public static long StartTimer()
        {
            return Stopwatch.GetTimestamp();
        }

        private static string NewTraceId()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 16);
        }

        // Sanitized root-cause reason for a failed tool/build: first
        // sentence-ish slice, export-redacted, no secrets/doc content.
        // Ali bug file 2026-12-21: every tool failure lacked its reason.
        public static string FailureReason(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "reason=unknown";
            string body = text.Trim();
            if (body.StartsWith("reason=", StringComparison.Ordinal))
                body = body.Substring("reason=".Length);
            string clean = SafeDetail(body, 240) ?? "unknown";
            // '=' too: "provider said outcome=ambiguous;
            // verified=true" forged structured fields through
            // the space token boundary.
            return "reason=" + LogRedactor.ReplaceChar(
                LogRedactor.ReplaceChar(clean, ';', ','), '=', ':');
        }

        private static string SafeToken(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            // Window before redaction: a multi-MB model-supplied
            // tool/provider name was regex-redacted whole under
            // SinkGate, hanging every journal writer, although
            // at most max chars are ever recorded.
            string trimmed = value.Trim();
            if (trimmed.Length > 4096)
                trimmed = trimmed.Substring(0, 4096);
            // Second-layer defense: token fields are ids, never
            // credentials; a key pasted into the model box was
            // written verbatim to every sink.
            if (LogRedactor.ContainsSecretShape(trimmed) ||
                trimmed.IndexOf("://", StringComparison.Ordinal) >= 0)
                return "redacted";
            value = LogRedactor.RedactForExport(trimmed);
            var sb = new StringBuilder();
            foreach (char ch in value.Trim())
            {
                if (sb.Length >= max) break;
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':' || ch == '/' || ch == '+' || ch == ',' || ch == '$')
                    sb.Append(ch);
            }
            // Post-strip check: stripping reassembles split
            // secrets ("s/k-proj-...") after the raw check.
            if (LogRedactor.ContainsSecretShape(sb.ToString()))
                return "redacted";
            return sb.Length == 0 ? null : sb.ToString();
        }

        private static string SafeDetail(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            // Bound BEFORE redaction: a multi-megabyte detail ran
            // every regex pass only to keep 900 chars.
            string bounded = value.Length <= max + 16384 ? value
                : value.Substring(0, max + 16384);
            string flattened = LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(bounded, '\r', ' '), '\n', ' '), '\t', ' '), '\0', ' ');
            // Canonical export-grade redaction even though callers
            // should never send secret-bearing detail: keys, bearer
            // tokens, URLs, emails and paths never reach the journal
            // or the bug monitor in clear text. Windowed with
            // shrink-extension like the rich-text path.
            bool windowTruncated;
            string text = Logger.RedactWindowed(flattened, max,
                LogRedactor.RedactForExport, out windowTruncated);
            // A silent cut amputated decisive tail fields
            // (rootCause=/verified=/outcome=) and recorded the
            // remainder as if complete; shrinkable filler could
            // also hide an unexamined tail under the cap. Flag
            // every trim inside the cap, with original length.
            bool truncated = windowTruncated ||
                text.Length > max;
            if (truncated)
            {
                string marker = ";detailTruncated=true" +
                    ";detailOriginalChars=" + flattened.Length;
                int keep = Math.Max(0, max - marker.Length);
                if (text.Length > keep)
                    text = text.Substring(0, keep);
                if (text.Length > 0 &&
                    char.IsHighSurrogate(text[text.Length - 1]))
                    text = text.Substring(0, text.Length - 1);
                return text + marker;
            }
            // Lone high surrogate at the end (shrink-redaction)
            // corrupts the recorded detail.
            if (text.Length > 0 &&
                char.IsHighSurrogate(text[text.Length - 1]))
                text = text.Substring(0, text.Length - 1);
            return text;
        }
    }
}
