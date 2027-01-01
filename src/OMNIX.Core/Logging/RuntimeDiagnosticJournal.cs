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
    /// report, opt-out setting MonitorFullChatText default ON): full
    /// provider prompt, model response, chat user+model texts and exact
    /// user-visible error/refusal texts are recorded via
    /// PromptText/ResponseText/ChatText/UserVisibleOutcome, and every
    /// action live with expected/actual, formula text written and
    /// verification expected-vs-actual via ActionResult/
    /// FormulaWritten/VerificationCheck — always secret-redacted
    /// (LogRedactor.RedactForExport) before writing, keys never
    /// recorded. Lane D: chars-only provider particles were the gap;
    /// the text itself is the evidence.
    /// </summary>
    public static class RuntimeDiagnosticJournal
    {
        private sealed class ProviderModel
        {
            public string Provider;
            public string Model;
            public int ProviderChars;
            public int ModelChars;
        }

        private sealed class TraceState
        {
            public string TraceId;
            public string Host;
            public bool MutationRequested;
            public long StartedTicks;
            // mon2137d26: provider/model/chars as one
            // immutable holder swapped atomically;
            // field-by-field mutation let concurrent
            // SetProvider pair one request's provider
            // with another's model.
            public volatile ProviderModel Pair;
            public string Provider
            {
                get { var p = Pair;
                    return p == null ? null : p.Provider; }
            }
            public string Model
            {
                get { var p = Pair;
                    return p == null ? null : p.Model; }
            }
            // mon1807d26: original (pre-cap) identity
            // lengths, 0 = not cut. State identity is
            // capped once at capture; without these every
            // journal event and the bug-doc mirror lost
            // the original length (1737 parity gap).
            public int HostChars;
            public int ProviderChars
            {
                get { var p = Pair;
                    return p == null ? 0 : p.ProviderChars; }
            }
            public int ModelChars
            {
                get { var p = Pair;
                    return p == null ? 0 : p.ModelChars; }
            }
            public int TraceIdChars;
            // Enclosing request in the same async flow, restored
            // when this one completes/abandons instead of clearing
            // the trace out from under the outer request.
            public TraceState Previous;
            public bool SupersededPending;
            // Claimed once by Complete/Abandon: parallel branches
            // share this state, and a second terminal call must
            // not emit a second outcome for the same trace.
            public TerminalClaimCell TerminalClaim =
                new TerminalClaimCell();
            public int TerminalClaimed
            {
                get { return TerminalClaim.Value; }
            }
        }

        internal sealed class TerminalClaimCell
        {
            public int Value;
        }

        private static readonly int ProcessId = GetProcessId();
        private static int GetProcessId() { try { using(var process=Process.GetCurrentProcess()) return process.Id; } catch { return 0; } }

        private static readonly AsyncLocal<TraceState> Current = new AsyncLocal<TraceState>();
        // Terminal UI particles (request_phase/activity incomplete)
        // fire just after CompleteRequest cleared the trace and were
        // recorded no-trace in Ali's file. Carry the last completed
        // trace briefly for those, then expire.
        // State+ticks as one immutable holder swapped atomically:
        // two plain fields let concurrent completions pair one
        // request's trace with another's timestamp.
        private sealed class CompletedTrace
        {
            public TraceState State;
            public long Ticks;
            public long StartSerial;
        }
        // Flow-local last completion (mon0737/0837).
        // Non-readonly: shard-isolation tests swap it.
        private static AsyncLocal<CompletedTrace>
            _lastCompleted = new AsyncLocal<CompletedTrace>();
        private static readonly System.Collections.Generic
            .Dictionary<string, CompletedTrace>
            _lastCompletedByHost =
                new System.Collections.Generic
                    .Dictionary<string, CompletedTrace>();
        private static readonly System.Collections.Generic
            .Dictionary<string, CompletedTrace>
            _lastCompletedPrevByHost =
                new System.Collections.Generic
                    .Dictionary<string, CompletedTrace>();
        private static readonly object LastCompletedGate =
            new object();
        private static long _requestStartSerial;
        // One event = three writes (events jsonl, bug monitor,
        // journey). Without a gate, parallel events interleave:
        // seq order diverges between the files and a higher seq
        // can land before a lower one in the same file.
        private static readonly object WriteGate = new object();

        private static TraceState LastCompletedWithin(long maxMs)
        {
            // Own flow's completion wins: a particle from
            // flow A must not attach to flow B's newer
            // completion (mon0737).
            CompletedTrace flow = _lastCompleted == null
                ? null : _lastCompleted.Value;
            if (flow != null && ElapsedMs(flow.Ticks) < maxMs)
                return flow.State;
            // Global fallback only when unambiguous: two
            // same-host completions inside the window, or
            // completions on two hosts, must not be guessed
            // (mon0837). A newer request started since the
            // completion also voids attribution
            // (mon2137d26).
            lock (LastCompletedGate)
            {
                CompletedTrace only = null;
                foreach (System.Collections.Generic
                    .KeyValuePair<string, CompletedTrace> pair
                    in _lastCompletedByHost)
                {
                    CompletedTrace done = pair.Value;
                    if (ElapsedMs(done.Ticks) >= maxMs ||
                        done.StartSerial != Interlocked.Read(
                            ref _requestStartSerial))
                        continue;
                    CompletedTrace prev;
                    if (_lastCompletedPrevByHost.TryGetValue(
                            pair.Key, out prev) &&
                        prev.State.TraceId !=
                            done.State.TraceId &&
                        ElapsedMs(prev.Ticks) < maxMs)
                        return null;
                    if (only != null &&
                        only.State.TraceId !=
                            done.State.TraceId)
                        return null;
                    only = done;
                }
                return only == null ? null : only.State;
            }
        }

        private static void MarkCompleted(TraceState state)
        {
            MarkCompleted(state, false);
        }

        private static void MarkCompleted(TraceState state,
            bool fromPendingRetry)
        {
            if (state == null) return;
            var done = new CompletedTrace
            {
                State = state,
                Ticks = Stopwatch.GetTimestamp(),
                StartSerial =
                    Interlocked.Read(ref _requestStartSerial)
            };
            // Pending retry runs in an unrelated flow;
            // claiming its slot would attach that flow's
            // late particles to the retried old trace.
            if (!fromPendingRetry && _lastCompleted != null)
                _lastCompleted.Value = done;
            lock (LastCompletedGate)
            {
                string host = state.Host ?? "";
                CompletedTrace existing;
                bool newerOther =
                    _lastCompletedByHost.TryGetValue(host,
                        out existing) &&
                    existing.State.TraceId != state.TraceId &&
                    ElapsedMs(existing.Ticks) < 30000;
                if (fromPendingRetry && newerOther) return;
                if (newerOther)
                    _lastCompletedPrevByHost[host] = existing;
                _lastCompletedByHost[host] = done;
            }
        }

        // Terminal whose every sink failed: queue (claim
        // held, elapsed frozen) and retry on next Begin /
        // terminal call, instead of losing it when the
        // trace is overwritten (mon0737).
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
            new System.Collections.Generic
                .List<PendingTerminal>();
        private static readonly object PendingGate = new object();

        private static void QueuePendingTerminal(
            TraceState state, string eventName, string status,
            long elapsed, ErrorCode? code, string detail)
        {
            lock (PendingGate)
            {
                foreach (PendingTerminal pending in
                    PendingTerminals)
                    if (pending.State == state) return;
                if (PendingTerminals.Count >= 16)
                {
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

        private static void RetryPendingTerminals()
        {
            PendingTerminal[] snapshot;
            lock (PendingGate)
                snapshot = PendingTerminals.ToArray();
            foreach (PendingTerminal pending in snapshot)
            {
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
                    recorded = WriteEvent(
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
                    MarkCompleted(pending.State, true);
                }
                else
                {
                    lock (PendingGate)
                        pending.Retrying = false;
                }
            }
        }

        private static void RestorePrevious(TraceState state)
        {
            TraceState previous = state != null ? state.Previous : null;
            Current.Value = previous;
            BugMonitor.CurrentTraceId =
                previous != null ? previous.TraceId : null;
        }

        public static string CurrentTraceId
        {
            get { return Current.Value != null ? Current.Value.TraceId : "no-trace"; }
        }

        /// <summary>Begin a request; returns its trace token.
        /// Pass the token to Complete/AbandonRequest: a terminal
        /// without identity consumed whatever request was current,
        /// so a duplicate inner terminal ate the outer request
        /// (mon1407).</summary>
        public static string BeginRequest(string host, bool mutationRequested, int userChars, int historyTurns, bool hasImages)
        {
            RetryPendingTerminals();
            // Nested Begin keeps the enclosing trace as
            // Previous (mon1407): restored alive when the
            // inner request terminates by token. But a
            // trace already superseded-pending beneath a
            // still-open inner request is abandoned now
            // (mon0737 sink-fail supersede): two Begins
            // without a terminal is supersede, not nesting.
            var enclosing = Current.Value;
            if (enclosing != null &&
                enclosing.TerminalClaimed == 0)
            {
                var ancestor = enclosing.Previous;
                if (ancestor != null &&
                    ancestor.SupersededPending &&
                    ancestor.TerminalClaimed == 0)
                {
                    enclosing.Previous = ancestor.Previous;
                    Current.Value = ancestor;
                    TryAbandonIfOpen(
                        "superseded_by_new_request", null);
                    Current.Value = enclosing;
                    BugMonitor.CurrentTraceId =
                        enclosing.TraceId;
                }
                enclosing.SupersededPending = true;
            }
            Interlocked.Increment(ref _requestStartSerial);
            int hostChars;
            var state = new TraceState
            {
                TraceId = NewTraceId(),
                // mon1937d26: mirror caps host at 32 and
                // canonicalizes it (EXCEL.EXE -> Excel);
                // journal cap 40/raw stored a second
                // identity for the same event.
                Host = BugMonitor.CanonicalHost(
                    SafeTokenMeasured(host, 32,
                        out hostChars)),
                HostChars = hostChars,
                MutationRequested = mutationRequested,
                StartedTicks = Stopwatch.GetTimestamp(),
                Previous = Current.Value
            };
            Current.Value = state;
            BugMonitor.CurrentTraceId = state.TraceId;
            Event("request_start", null, "start", null, null,
                "host=" + state.Host +
                "; mutation=" + mutationRequested +
                "; userChars=" + Math.Max(0, userChars) +
                "; historyTurns=" + Math.Max(0, historyTurns) +
                "; images=" + hasImages);
            return state.TraceId;
        }

        public static void UiDispatcherGap(string traceId, string operation, string phase, long gapMs)
        {
            var previous = Current.Value;
            try
            {
                int traceChars;
                string safeTrace = SafeTokenMeasured(
                    traceId, 80, out traceChars);
                Current.Value = new TraceState
                {
                    TraceId = safeTrace ?? "no-trace",
                    TraceIdChars = traceChars,
                    Host = previous != null ? previous.Host : null,
                    HostChars = previous != null
                        ? previous.HostChars : 0,
                    // mon2107d26: gap particle lost the
                    // enclosing request's provider/model
                    // (host/trace were carried).
                    Pair = previous != null
                        ? previous.Pair : null,
                    StartedTicks = Stopwatch.GetTimestamp(),
                    Previous = previous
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
            // Forked branch of a completed trace must not
            // mutate the closed state.
            if (state == null || state.TerminalClaimed != 0)
                return;
            int providerChars, modelChars;
            state.Pair = new ProviderModel
            {
                Provider = SafeTokenMeasured(
                    providerId, 80, out providerChars),
                ProviderChars = providerChars,
                Model = SafeTokenMeasured(
                    modelId, 160, out modelChars),
                ModelChars = modelChars
            };
            Event("provider_selected", null, "selected", null, null, null);
        }

        // mon1437: no token-less terminal overload. It consumed
        // whatever request was current, so a duplicate terminal
        // after an inner request ate the enclosing one; every
        // caller must pass the BeginRequest token.

        public static void CompleteRequest(string traceId, string status, int successfulWrites, int failedWrites, bool verified)
        {
            CompleteRequest(traceId, status, successfulWrites,
                failedWrites, verified, true);
        }

        private static void CompleteRequest(string traceId, string status, int successfulWrites, int failedWrites, bool verified, bool explicitToken)
        {
            var state = Current.Value;
            // mon1407: a terminal carrying a stale trace token
            // (duplicate inner completion after restore) must
            // not consume the enclosing request.
            // mon1437: null/empty token is token-less by
            // another name; never consume the current request.
            if (string.IsNullOrEmpty(traceId) ||
                state == null || state.TraceId != traceId)
            {
                Interlocked.Increment(ref _orphanTerminals);
                return;
            }
            // mon1337: a terminal with no live request (second
            // Complete/Abandon after restore) emitted a no-trace
            // terminal into both monitors, inflating counts.
            if (state == null) return;
            if (state != null &&
                Interlocked.Exchange(ref state.TerminalClaim.Value, 1) != 0)
            { RestorePrevious(state); return; }
            long elapsed = state != null ? ElapsedMs(state.StartedTicks) : 0;
            // Ambiguous is not success: a "success" status whose writes
            // were never verified (or that also had failed writes) must
            // not be counted as a verified success by any summary.
            string outcome = OutcomeOf(status, null);
            // mon0807: the mutation/zero-writes guard only
            // covered outcome=success, so a neutral status
            // ("done") promoted via other+verified fabricated
            // success with successfulWrites=0; negative write
            // counts clamped to 0 in the detail and also read
            // success. Invalid/zero-write mutation evidence
            // is never success.
            if (state != null && state.MutationRequested &&
                successfulWrites <= 0 &&
                (outcome == "success" || outcome == "other"))
                outcome = "failure";
            else if ((successfulWrites < 0 || failedWrites < 0) &&
                (outcome == "success" || outcome == "other"))
                outcome = "ambiguous";
            else if (outcome == "success" && (!verified || failedWrites > 0))
                outcome = "ambiguous";
            else if (outcome == "other" && verified && failedWrites == 0)
                outcome = "success";
            // mon1407: original status (storage truncates to
            // 80 with tail); pre-truncating to 40 lost the
            // failure word for severity derivation.
            string terminalDetail =
                "successfulWrites=" + Math.Max(0, successfulWrites) +
                "; failedWrites=" + Math.Max(0, failedWrites) +
                "; verified=" + verified +
                "; outcome=" + outcome;
            if (!WriteEvent("request_complete", null, status,
                    elapsed, null, terminalDetail, null))
                QueuePendingTerminal(state, "request_complete",
                    status, elapsed, null, terminalDetail);
            MarkCompleted(state);
            RestorePrevious(state);
            // Token-less completion is supersede, not
            // nesting: a superseded-pending trace beneath
            // gets its abandon terminal instead of being
            // restored alive into the next request
            // (mon0737 leak into mon0837). Explicit-token
            // completion restores the enclosing request
            // (mon1407).
            if (!explicitToken &&
                Current.Value != null &&
                Current.Value.SupersededPending &&
                Current.Value.TerminalClaimed == 0)
                AbandonRequest(Current.Value.TraceId,
                    "superseded_by_new_request", null);
        }

        public static void AbandonRequest(string traceId, string status, ErrorCode? errorCode)
        {
            var state = Current.Value;
            if (string.IsNullOrEmpty(traceId) ||
                state == null || state.TraceId != traceId)
            {
                Interlocked.Increment(ref _orphanTerminals);
                return; // mon1437: see CompleteRequest
            }
            if (state == null) return; // mon1337: see CompleteRequest
            if (state != null &&
                Interlocked.Exchange(ref state.TerminalClaim.Value, 1) != 0)
            { RestorePrevious(state); return; }
            long elapsed = state != null ? ElapsedMs(state.StartedTicks) : 0;
            // mon0807: an abort particle with a success-shaped
            // status recorded outcome=success at info severity;
            // aborting is never a verified success.
            string abortOutcome = OutcomeOf(status, null);
            if (abortOutcome == "success")
                abortOutcome = "ambiguous";
            if (!WriteEvent("request_abort", null, status,
                    elapsed, errorCode,
                    "outcome=" + abortOutcome, null))
                QueuePendingTerminal(state, "request_abort",
                    status, elapsed, errorCode,
                    "outcome=" + abortOutcome);
            MarkCompleted(state);
            RestorePrevious(state);
            // Overwritten open trace beneath gets its
            // abandon terminal (integration mon0137).
            if (Current.Value != null &&
                Current.Value.TerminalClaimed == 0 &&
                status != "superseded_by_new_request")
                AbandonRequest(Current.Value.TraceId,
                    "superseded_by_new_request", null);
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

        // Journal-only particle: the caller already persisted the
        // rich record to the bug document (proactive-audit
        // findings), so the usual BugMonitor mirror would
        // double-count one failure in summary/lastFailure.
        internal static void EventJournalOnly(
            string eventName, string toolName, string status,
            long? elapsedMs, string detail)
        {
            lock (WriteGate)
                WriteEventLocked(eventName, toolName, status,
                    elapsedMs, null, detail, null, false);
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
        /// <summary>Exact reveal target detail for office_reveal /
        /// database_stage events. Ali's v0.3 log carried only
        /// ribbon=Home + an opaque hash, so where OMNIX actually
        /// clicked was undiagnosable from the file. Sheet/address
        /// are structure (already logged by page-setup
        /// particles), never cell values; separators/newlines
        /// are stripped so a sheet name cannot forge fields.</summary>
        public static string RevealTargetDetail(
            string sheet, string address)
        {
            string s = CleanDetailToken(sheet);
            string a = CleanDetailToken(address);
            if (s.Length == 0 && a.Length == 0) return "";
            return (s.Length > 0 ? ";sheet=" + s : "") +
                (a.Length > 0 ? ";address=" + a : "");
        }

        private static string CleanDetailToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder();
            foreach (char c in value.Trim())
            {
                if (c == ';' || c == '=' || c == '\r' ||
                    c == '\n' || c == '\t') continue;
                sb.Append(c);
                if (sb.Length >= 80) break;
            }
            return sb.ToString();
        }

        /// <summary>Batched-stage journal detail: item count
        /// AND every item's exact sheet!address. Count + the
        /// first sheet alone (cycle9) left a failed item on
        /// sheet 7 of a print/guard batch undiagnosable from
        /// the database_stage particle — the full args ride
        /// action_result, but its 16k head+tail cap cuts
        /// middle items exactly when guard formulas are long.
        /// Structure only, separator-stripped like
        /// RevealTargetDetail (comma too: it is the target
        /// list separator), bounded so the 900-char detail
        /// cap keeps the tail fields; overflow is marked
        /// +more, never silent.</summary>
        public static string StageItemsDetail(JObject stageArgs)
        {
            try
            {
                var nested = stageArgs == null ? null
                    : stageArgs["args"] as JObject;
                // items (capability batches), ranges
                // (format_range) and cells (insert_formula /
                // write_to_cell) are the three batched-stage
                // shapes; ranges/cells journaled no targets
                // at all (cycle13), so a failed header item
                // on sheet 7 was undiagnosable from the
                // database_stage particle.
                JArray items = null;
                foreach (string arrayKey in new[]
                    { "items", "ranges", "cells" })
                {
                    items = (nested == null ? null
                            : nested[arrayKey] as JArray) ??
                        (stageArgs == null ? null
                            : stageArgs[arrayKey] as JArray);
                    if (items != null) break;
                }
                if (items == null) return "";
                string topSheet = nested == null ? null
                    : (string)nested["sheet"];
                if (string.IsNullOrEmpty(topSheet) &&
                    stageArgs != null)
                    topSheet = (string)stageArgs["sheet"];
                var targets = new StringBuilder();
                foreach (var token in items)
                {
                    var item = token as JObject;
                    if (item == null) continue;
                    string sheet = (string)item["sheet"];
                    if (string.IsNullOrEmpty(sheet))
                        sheet = topSheet;
                    string address = (string)item["address"];
                    if (string.IsNullOrEmpty(sheet) &&
                        string.IsNullOrEmpty(address))
                        continue;
                    string target =
                        CleanDetailToken(sheet)
                            .Replace(",", "") +
                        (string.IsNullOrEmpty(address) ? ""
                            : "!" + CleanDetailToken(address)
                                .Replace(",", ""));
                    if (targets.Length > 0 &&
                        targets.Length + target.Length + 1 > 600)
                    {
                        targets.Append(",+more");
                        break;
                    }
                    if (targets.Length > 0) targets.Append(',');
                    targets.Append(target);
                }
                return ";items=" + items.Count +
                    (targets.Length == 0 ? ""
                        : ";targets=" + targets.ToString());
            }
            catch { return ""; }
        }

        /// <summary>Exact reveal target from one tool call's
        /// arguments (lane B): the top-level sheet/address read
        /// missed every execute_office_capability call (target
        /// nested under args, sometimes stringified JSON),
        /// qualified Sheet!A1 addresses, destination/formulaCell
        /// style keys, and every Word/PowerPoint target
        /// (slide/paragraph/shape/index) — office_reveal fell
        /// back to ribbon=Home + hash, Ali's v0.3 complaint.
        /// Structure only, separator-stripped like
        /// RevealTargetDetail; never cell/paragraph text.</summary>
        public static string RevealTargetDetailFromArgs(
            JObject args)
        {
            if (args == null) return "";
            return RevealTargetDetailFromGetter(
                key => RevealArgToken(args, key));
        }

        public static string RevealTargetDetailFromGetter(
            Func<string, JToken> get)
        {
            if (get == null) return "";
            try
            {
                Func<string, string> pick = RevealPicker(get);
                var sb = new StringBuilder();
                string capability = pick("capability");
                if (capability.Length > 0)
                    sb.Append(";capability=")
                      .Append(CleanDetailToken(capability));
                string sheet, address;
                RevealSheetCell(pick, out sheet, out address);
                sb.Append(RevealTargetDetail(sheet, address));
                foreach (string key in new[]
                    { "slide", "paragraph", "shape",
                      "index", "story", "row", "column",
                      "chart", "table" })
                {
                    string value = pick(key);
                    if (value.Length > 0)
                        sb.Append(';').Append(key).Append('=')
                          .Append(CleanDetailToken(value));
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>Exact sheet/cell a tool call intends to
        /// touch, from top-level or nested (object or
        /// stringified) capability args, case-insensitive keys.
        /// Shared by the journal detail and the Excel host's
        /// intended-target journaling: the host's own copy
        /// missed stringified args and every top-level
        /// destination-style key, so a throttled reveal of
        /// exactly those calls journaled no intended target.
        /// A qualified Sheet!A1 qualifier wins over a separate
        /// sheet argument (the address is the exact target;
        /// pairing sheet X with a cell qualified to sheet Y
        /// claimed a location OMNIX never went to), and
        /// quoted sheet names unescape '' to '.</summary>
        public static void RevealSheetCellFromGetter(
            Func<string, JToken> get,
            out string sheet, out string address)
        {
            sheet = "";
            address = "";
            if (get == null) return;
            try
            {
                RevealSheetCell(RevealPicker(get),
                    out sheet, out address);
            }
            catch { sheet = ""; address = ""; }
        }

        private static Func<string, string> RevealPicker(
            Func<string, JToken> get)
        {
            JObject nested = null;
            JToken nestedToken = null;
            foreach (string wrapper in new[]
                { "args", "tool_input", "input", "parameters",
                  "kwargs", "toolArgs", "functionArgs",
                  "arguments", "params", "payload" })
            {
                nestedToken = get(wrapper);
                if (nestedToken != null) break;
            }
            if (nestedToken != null &&
                nestedToken.Type == JTokenType.Object)
                nested = (JObject)nestedToken;
            else if (nestedToken != null &&
                nestedToken.Type == JTokenType.String)
            {
                try
                {
                    nested = JObject.Parse(
                        (string)nestedToken);
                }
                catch { nested = null; }
            }
            return key =>
            {
                string[] aliases = key == "sheet"
                    ? new[] { "sheet", "sheetName", "worksheet" }
                    : key == "address"
                    ? new[] { "address", "cellAddress",
                              "rangeAddress", "cell" }
                    : new[] { key };
                foreach (string alias in aliases)
                {
                    string top = RevealScalar(get(alias));
                    if (top.Length > 0) return top;
                    if (nested != null)
                    {
                        string inner = RevealScalar(
                            RevealArgToken(nested, alias));
                        if (inner.Length > 0) return inner;
                    }
                }
                // Batched writes carry the target only inside
                // the first item (format_range ranges,
                // insert_formula/write_to_cell cells,
                // validation.batch items): a model batched
                // call journaled ribbon + hash with no cell,
                // exactly Ali's v0.3 complaint, while compiled
                // stages were covered by RevealAddress. The
                // first item is where the batch starts; its
                // sheet/address are structure, never values.
                if (key == "sheet" || key == "address")
                {
                    foreach (string arrayKey in new[]
                        { "cells", "ranges", "items" })
                    {
                        JToken arrayToken = get(arrayKey);
                        if (arrayToken == null && nested != null)
                            arrayToken = RevealArgToken(
                                nested, arrayKey);
                        var array = arrayToken as JArray;
                        if (array == null) continue;
                        foreach (JToken entry in array)
                        {
                            var item = entry as JObject;
                            if (item == null) continue;
                            foreach (string alias in aliases)
                            {
                                string value = RevealScalar(
                                    RevealArgToken(item, alias));
                                if (value.Length > 0)
                                    return value;
                            }
                            break;
                        }
                    }
                }
                return "";
            };
        }

        private static void RevealSheetCell(
            Func<string, string> pick,
            out string sheet, out string address)
        {
            sheet = pick("sheet");
            address = "";
            foreach (string key in new[]
                { "address", "range" })
            {
                address = pick(key);
                if (address.Length > 0) break;
            }
            if (address.Length == 0)
            {
                // Destination-style keys are only sometimes
                // addresses: capability "target" is a script
                // choice (latin/persian/arabic), validation
                // "source" is a list of user values. Treating
                // either as a cell journaled address=latin /
                // the list text as the reveal target. Accept
                // a fallback key only when the value is
                // address-shaped.
                foreach (string key in new[]
                    { "destination", "formulaCell",
                      "changingCell", "anchor", "source",
                      "target" })
                {
                    string candidate = pick(key);
                    if (IsRevealAddressLike(candidate))
                    {
                        address = candidate;
                        break;
                    }
                }
            }
            // Sheet!A4:Sheet!I4: drop the repeated qualifier
            // after the colon before splitting sheet/address.
            int colonBang = address.IndexOf(":",
                StringComparison.Ordinal);
            if (colonBang > 0)
            {
                int secondBang = address.IndexOf('!',
                    colonBang);
                if (secondBang > colonBang)
                    address = address.Substring(0,
                        colonBang + 1) +
                        address.Substring(secondBang + 1);
            }
            int bang = address.IndexOf('!');
            if (bang > 0)
            {
                string qualifier =
                    address.Substring(0, bang).Trim();
                if (qualifier.Length >= 2 &&
                    qualifier[0] == '\'' &&
                    qualifier[qualifier.Length - 1] == '\'')
                    qualifier = qualifier.Substring(1,
                        qualifier.Length - 2)
                        .Replace("''", "'");
                // External-workbook qualifier [Book]Sheet:
                // the sheet is what follows the bracket.
                int bracket = qualifier.LastIndexOf(']');
                if (bracket >= 0 &&
                    bracket + 1 < qualifier.Length)
                    qualifier =
                        qualifier.Substring(bracket + 1);
                if (qualifier.Length > 0) sheet = qualifier;
                address = address.Substring(bang + 1);
            }
        }

        // A1 / $A$1 / A1:F9 / A:F / 1:3, optionally
        // Sheet!-qualified. Deliberately narrow: a named
        // range in a fallback key is skipped rather than
        // risk journaling a non-address value as a cell.
        internal static bool IsRevealAddressLike(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            int bang = v.LastIndexOf('!');
            if (bang >= 0) v = v.Substring(bang + 1);
            if (v.StartsWith("=", StringComparison.Ordinal))
                v = v.Substring(1);
            string[] parts = v.Split(':');
            if (parts.Length < 1 || parts.Length > 2)
                return false;
            foreach (string part in parts)
                if (!IsRevealCellPart(part)) return false;
            return true;
        }

        private static bool IsRevealCellPart(string part)
        {
            if (string.IsNullOrEmpty(part)) return false;
            int i = 0;
            if (i < part.Length && part[i] == '$') i++;
            int letters = 0;
            while (i < part.Length &&
                   ((part[i] >= 'A' && part[i] <= 'Z') ||
                    (part[i] >= 'a' && part[i] <= 'z')))
            { i++; letters++; }
            if (letters > 3) return false;
            if (i < part.Length && part[i] == '$') i++;
            int digits = 0;
            while (i < part.Length && part[i] >= '0' &&
                   part[i] <= '9')
            { i++; digits++; }
            if (i != part.Length) return false;
            // Cell (letters+digits), whole column (letters)
            // or whole row (digits); never empty.
            return letters + digits > 0 &&
                !(letters == 0 && digits == 0);
        }

        private static JToken RevealArgToken(
            JObject obj, string key)
        {
            if (obj == null) return null;
            JToken exact = obj[key];
            if (exact != null) return exact;
            foreach (JProperty prop in obj.Properties())
                if (string.Equals(prop.Name, key,
                        StringComparison.OrdinalIgnoreCase))
                    return prop.Value;
            return null;
        }

        private static string RevealScalar(JToken token)
        {
            if (token == null ||
                token.Type == JTokenType.Null ||
                token.Type == JTokenType.Object ||
                token.Type == JTokenType.Array)
                return "";
            return token.ToString().Trim();
        }

        /// <summary>Live-follow journal detail (lane B): exact
        /// sheet/cell shown plus the intended target when the
        /// reveal was throttled/skipped/failed. The old detail
        /// carried only a sheet hash and, for anything not
        /// shown, an empty cell — where OMNIX meant to go was
        /// undiagnosable from the file Ali sends.</summary>
        public static string LiveFollowDetail(string outcome,
            string ribbonTab, string sheet, string address,
            string sheetHash, string intendedSheet,
            string intendedAddress)
        {
            var sb = new StringBuilder();
            sb.Append("outcome=")
              .Append(CleanDetailToken(outcome));
            string ribbon = CleanDetailToken(ribbonTab);
            if (ribbon.Length > 0)
                sb.Append(";ribbon=").Append(ribbon);
            string shownSheet = CleanDetailToken(sheet);
            string shownCell = CleanDetailToken(address);
            if (shownSheet.Length > 0)
                sb.Append(";sheet=").Append(shownSheet);
            if (shownCell.Length > 0)
                sb.Append(";cell=").Append(shownCell);
            string hash = CleanDetailToken(sheetHash);
            if (hash.Length > 0)
                sb.Append(";sheetHash=").Append(hash);
            string wantSheet = CleanDetailToken(intendedSheet);
            string wantCell = CleanDetailToken(intendedAddress);
            if (wantSheet.Length > 0 &&
                wantSheet != shownSheet)
                sb.Append(";intendedSheet=").Append(wantSheet);
            if (wantCell.Length > 0 && wantCell != shownCell)
                sb.Append(";intendedCell=").Append(wantCell);
            return sb.ToString();
        }

        public static void PageSetupWarning(string tool, string stage,
            string sheet, string range, string property, string value,
            Exception exception)
        {
            string detail = "stage=" +
                    ProducerToken("stage", stage, 80) +
                ";sheet=" + ProducerSheet(sheet) +
                ";range=" + ProducerToken("range", range, 80) +
                ";property=" +
                    ProducerToken("property", property, 80) +
                ";value=" + ProducerToken("value", value, 80) +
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
            string full = "stage=" +
                    ProducerToken("stage", stage, 80) +
                ";sheet=" + ProducerSheet(sheet) +
                ";range=" + ProducerToken("range", range, 80) +
                ";property=" +
                    ProducerToken("property", property, 80) +
                ";valueKind=" +
                    ProducerToken("valueKind", valueKind, 20) +
                ";explicit=" + explicitRequest +
                (string.IsNullOrEmpty(capability) ? ""
                    : ";capability=" + ProducerToken(
                        "capability", capability, 100)) +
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
            int domainChars;
            string d = SafeTokenMeasured(domain, 20,
                out domainChars) ?? "plan";
            int transitionChars;
            string t = SafeTokenMeasured(transition, 60,
                out transitionChars) ?? "transition";
            Event(d + "_transition", tool, t, null, null,
                "transition=" + t +
                StampSuffix("transition", transitionChars) +
                StampSuffix("status", transitionChars) +
                (domainChars > 0
                    ? StampSuffix("operation",
                        domainChars + "_transition".Length)
                    : "") +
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
            int aspectChars;
            string aspectToken = SafeTokenMeasured(aspect,
                40, out aspectChars) ?? "other";
            Event("imperfection", null, "observed", null, null,
                "aspect=" + aspectToken +
                StampSuffix("aspect", aspectChars) +
                ";surface=" +
                    ProducerToken("surface", surface, 80) +
                ";expected=" +
                    ProducerToken("expected", expected, 100) +
                ";observed=" +
                    ProducerToken("observed", observed, 100) +
                ";rootCause=imperfection_" + aspectToken +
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
            bool suppressedNow = false;
            lock (UiGate)
            {
                long now = Stopwatch.GetTimestamp();
                string key = a + "|" + (detail ?? "");
                // Lane D: during a build session nothing is
                // suppressed — every click/where/what happened
                // is recorded live and spooled.
                bool programmatic = !BugMonitor.InBuildSession &&
                    (a.StartsWith("show_",
                        StringComparison.Ordinal) ||
                    a == "reference_changed");
                if (programmatic && key == _lastUiAction &&
                    now - _lastUiTicks < Stopwatch.Frequency)
                {
                    // mon2237d26: saturate like every
                    // other session drop counter; wrapping
                    // negative sent the merge delta
                    // backwards and hid the loss.
                    _suppressedUiRepeats = (int)Math.Min(
                        int.MaxValue,
                        (long)_suppressedUiRepeats + 1);
                    _suppressedUiRepeatsTotal = (int)Math.Min(
                        int.MaxValue,
                        (long)_suppressedUiRepeatsTotal + 1);
                    suppressedNow = true;
                }
                else
                {
                    _lastUiAction = key;
                    _lastUiTicks = now;
                    suppressed = _suppressedUiRepeats;
                    _suppressedUiRepeats = 0;
                }
            }
            if (suppressedNow)
            {
                // mon0207d27: this increment had no
                // BugMonitor persist behind it at all;
                // journal it to the drop-counter sidecar
                // (outside UiGate: lock order).
                BugMonitor.NoteSuppressedUiRepeat();
                return;
            }
            long click = Interlocked.Increment(ref _uiClickSeq);
            string particle = "click=" + click +
                (suppressed > 0 ? ";suppressedRepeats=" + suppressed : "") +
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
            int kindChars;
            string kindToken = SafeTokenMeasured(kind, 40,
                out kindChars) ?? "report";
            Event("export_" + kindToken, null,
                status, durationMs, null,
                (kindChars > 0
                    ? StampSuffix("operation",
                        kindChars + "export_".Length)
                          .Substring(1) +
                      (string.IsNullOrEmpty(detail)
                          ? "" : ";" + detail)
                    : detail));
        }

        /// <summary>Proof an emitted activity step was recorded by
        /// the pane (or why it was not): Ali's file held 117 emitted
        /// "activity" events and zero evidence any reached the pane,
        /// so "activity shows nothing" was undiagnosable. Chat now
        /// shows elapsed seconds only (live follow-along is on Excel
        /// itself); the internal history/journal still record every
        /// step. Status shown|not_shown; detail flags/counts only.</summary>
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
            WriteRichEvent("chat_text", role, 40,
                detail, "chatText", text, 32000, null, null);
        }

        /// <summary>Full provider prompt for one round (lane D):
        /// system prompt + history + current turn exactly as sent
        /// (pre-budgeter composition at the gateway), not only
        /// systemChars/historyChars/currentChars. Caller gates on
        /// MonitorFullChatTextEnabled. Secret-redacted here and
        /// again in BugMonitor; API keys never recorded (the key
        /// is a header, never part of the prompt text, and any
        /// secret-shaped text inside is redacted).</summary>
        public static void PromptText(string text, string detail)
        {
            if (text == null) return;
            WriteRichEvent("prompt_text", "prompt", 40,
                detail, "promptText", text,
                BugMonitor.MaxPromptChars, null, null);
        }

        /// <summary>Full model response for one round (lane D),
        /// including native tool-call names/arguments rendered by
        /// the caller. Same gating/redaction as PromptText.</summary>
        public static void ResponseText(string text, string detail)
        {
            if (text == null) return;
            WriteRichEvent("response_text", "response", 40,
                detail, "responseText", text,
                BugMonitor.MaxResponseChars, null, null);
        }

        /// <summary>One formula text written to a cell/range
        /// (lane D), live at stage apply. Detail carries
        /// sheet/address/stage tokens; the formula itself is the
        /// rich field, never a 100-char token.</summary>
        public static void FormulaWritten(string formula,
            string detail)
        {
            if (formula == null) return;
            WriteRichEvent("formula_written", "written", 40,
                detail, "formulaText", formula,
                BugMonitor.MaxFormulaChars, null, null);
        }

        /// <summary>One verification check with expected vs
        /// actual (lane D). Expected/actual are rich fields
        /// (values, formulas, headings), not detail tokens that
        /// split on ';'/'=' and cap at 100 chars.</summary>
        public static void VerificationCheck(bool passed,
            string expected, string actual, string detail)
        {
            var extra = new JObject();
            if (expected != null)
                extra["expectedText"] = expected;
            if (actual != null)
                extra["actualText"] = actual;
            WriteRichEvent("verification_check",
                passed ? "passed" : "failed", 40, detail,
                "expectedText", expected ?? "",
                BugMonitor.MaxExpectedActualChars, null, null,
                extra);
        }

        /// <summary>Every action live with expected/actual
        /// (lane D): tool dispatch intent (tool + arguments) vs
        /// the actual result, stage intent vs outcome. Status is
        /// success/failed/cancelled/error.</summary>
        public static void ActionResult(string action,
            string status, string expected, string actual,
            string detail)
        {
            var extra = new JObject();
            if (actual != null)
                extra["actualText"] = actual;
            WriteRichEvent("action_result",
                string.IsNullOrEmpty(status) ? "recorded"
                    : status, 40,
                (string.IsNullOrEmpty(action) ? "" :
                    "tool=" + action + ";") + (detail ?? ""),
                "expectedText", expected ?? "",
                BugMonitor.MaxExpectedActualChars, null, null,
                extra);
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
            // mon1807d26: raw kind/why; the writer caps
            // and stamps (pre-cleaning lost the length).
            WriteRichEvent("user_visible_outcome",
                kind, 60,
                string.IsNullOrEmpty(evidence) ? null
                    : "evidence=" + evidence,
                "userVisibleText", exactText, 4000,
                whyNoValidAnswer, evidence);
        }

        private static void WriteRichEvent(string eventName, string status,
            int statusMax, string detail, string textField,
            string text, int maxChars, string why,
            string evidence, JObject extraTextFields = null)
        {
            lock (WriteGate)
                WriteRichEventLocked(eventName, status,
                    statusMax, detail, textField, text,
                    maxChars, why, evidence, extraTextFields);
        }

        // Redact one rich field exactly like the main text:
        // shared BugMonitor head+tail truncation + redaction, so
        // journal, spool and mirror store identical text.
        private static string RedactRichField(string text,
            int maxChars, out bool truncated)
        {
            truncated = false;
            return BugMonitor.RedactRichText(
                text, ref truncated, maxChars);
        }

        private static void WriteRichEventLocked(string eventName,
            string rawStatus, int statusMax, string detail,
            string textField, string text, int maxChars,
            string rawWhy, string evidence,
            JObject extraTextFields = null)
        {
            try
            {
                // Same 30s carry-over expiry as WriteEvent: rich
                // text long after a request must not be attributed
                // to that request's trace/provider/model forever.
                // mon1407: carry-over only for terminal
                // particles; the next user chat text inherited
                // the previous request's trace/provider/model.
                var state = Current.Value ??
                    (eventName == "user_visible_outcome" ||
                     eventName == "response_text" ||
                     (eventName == "chat_text" &&
                      string.Equals(rawStatus, "model",
                          StringComparison.OrdinalIgnoreCase))
                        ? LastCompletedWithin(30000) : null);
                string traceId = state != null ? state.TraceId : "no-trace";
                var pair = state != null ? state.Pair : null;
                string provider = pair != null ? pair.Provider : null;
                string model = pair != null ? pair.Model : null;
                // mon2137d26: host is the trace host, else
                // the real process host, else unknown --
                // journal omitted it while the mirror
                // invented one from the summary text.
                int hostChars = state != null
                    ? state.HostChars : 0;
                string host = state != null ? state.Host : null;
                if (string.IsNullOrEmpty(host))
                {
                    host = BugMonitor.CanonicalHost(
                        SafeTokenMeasured(Logger.HostName,
                            32, out hostChars)) ?? "unknown";
                    if (host == "unknown") hostChars = 0;
                }
                int statusChars, whyChars;
                string status = SafeTokenMeasured(
                    rawStatus == null ? null
                        : rawStatus.ToLowerInvariant(),
                    statusMax, out statusChars) ??
                    (eventName == "chat_text" ? "unknown"
                        : "outcome");
                string why = SafeTokenMeasured(rawWhy, 80,
                    out whyChars);
                // Shared head+tail truncation + redaction: the
                // current user turn at a prompt's tail and a tool
                // result's final error line survive the cap; the
                // mirror re-redacts this stored text unchanged.
                bool truncated = false;
                string recorded = BugMonitor.RedactRichText(
                    text, ref truncated, maxChars);
                // mon2207d26: one summary string for
                // journal and mirror (mirror summary
                // lacked the truncated marker).
                string richSummary = eventName + " " +
                    status + " chars=" + text.Length +
                    (truncated ? " truncated" : "");
                long seq;
                DateTime utc;
                BugMonitor.AllocateStamp(out seq, out utc);
                var o = new JObject
                {
                    ["seq"] = seq,
                    ["seqSpace"] = "journal",
                    ["journalSeq"] = seq,
                    ["source"] = "journal",
                    ["sessionId"] = BugMonitor.CurrentSessionId,
                    ["tsUtc"] = BugMonitor.FormatUtc(utc),
                    ["tsLocal"] = BugMonitor.FormatLocal(utc),
                    ["traceId"] = traceId,
                    // mon2207d26: rich particles lacked
                    // thread/process identity the mirror
                    // (and structured journal) carry.
                    ["thread"] =
                        Thread.CurrentThread
                            .ManagedThreadId,
                    ["threadId"] =
                        Thread.CurrentThread
                            .ManagedThreadId,
                    ["processId"] = ProcessId,
                    ["category"] = CategoryOf(eventName),
                    ["event"] = eventName,
                    ["operation"] = eventName,
                    ["status"] = status,
                    ["summary"] = richSummary,
                    ["durationMs"] = state != null
                        ? ElapsedMs(state.StartedTicks) : 0,
                    ["originalChars"] = text.Length,
                    ["recordedChars"] = recorded.Length,
                    ["truncated"] = truncated,
                    [textField] = recorded
                };
                o["host"] = host;
                if (!string.IsNullOrEmpty(provider)) o["provider"] = provider;
                if (!string.IsNullOrEmpty(model)) o["model"] = model;
                // mon1807d26: identity stamps, journal side
                // of the 1737 particles (dual agreement).
                StampIdentity(o, "status", statusChars);
                StampIdentity(o, "whyNoValidAnswer",
                    whyChars);
                StampIdentity(o, "host", hostChars);
                if (state != null)
                {
                    StampIdentity(o, "provider",
                        state.ProviderChars);
                    StampIdentity(o, "model",
                        state.ModelChars);
                    StampIdentity(o, "traceId",
                        state.TraceIdChars);
                }
                StampOfficeVersion(o);
                // mon1237: intent_route (verified successful
                // build) recorded ambiguous/warning and
                // refusal ambiguous; only error/deterministic
                // were mapped.
                string richOutcome = eventName == "user_visible_outcome"
                    ? (status == "error" || status == "refusal" ||
                       status == "content_filter" ? "failure"
                        : status == "deterministic_build" ||
                          status == "intent_route" ? "success"
                        : "ambiguous")
                    : OutcomeOf(status, detail);
                o["outcome"] = richOutcome;
                // Lane D extra rich fields, redacted at their
                // own caps with truncation stamps; the mirror
                // receives the same stored values and re-redacts.
                JObject storedExtra = null;
                if (extraTextFields != null)
                    foreach (JProperty prop in
                        extraTextFields.Properties())
                    {
                        if (!BugMonitor.IsRichTextField(
                                prop.Name) ||
                            prop.Name == textField ||
                            prop.Value == null ||
                            prop.Value.Type !=
                                JTokenType.String)
                            continue;
                        string rawExtra =
                            (string)prop.Value;
                        bool extraCut;
                        string stored = RedactRichField(
                            rawExtra,
                            BugMonitor.RichTextCap(prop.Name),
                            out extraCut);
                        o[prop.Name] = stored;
                        o[prop.Name + "Chars"] =
                            rawExtra.Length;
                        if (extraCut)
                            o[prop.Name + "Truncated"] =
                                true;
                        if (storedExtra == null)
                            storedExtra = new JObject();
                        // Raw to the mirror: it re-redacts at
                        // the same cap and stamps the raw
                        // length, matching the journal Chars.
                        storedExtra[prop.Name] = rawExtra;
                    }
                AddStructuredFields(o, null, detail);
                bool detailCut;
                int detailChars;
                string safeDetail = SafeDetail(detail, 900,
                    out detailCut, out detailChars);
                if (!string.IsNullOrEmpty(safeDetail)) o["detail"] = safeDetail;
                // mon1707d26: journal rich detail/evidence
                // caps were silent while BugMonitor stamped
                // evidenceTruncated (dual disagreement).
                if (detailCut)
                {
                    o["detailTruncated"] = true;
                    o["detailChars"] = detailChars;
                }
                if (!string.IsNullOrEmpty(why)) o["whyNoValidAnswer"] = why;
                string storedEvidence = null;
                bool evidenceCut = false;
                int evidenceChars = 0;
                if (!string.IsNullOrEmpty(evidence))
                {
                    storedEvidence = SafeDetail(evidence,
                        900, out evidenceCut,
                        out evidenceChars);
                    // mon2207d26: whitespace evidence
                    // stored JSON null here, "" in the
                    // mirror; absent on both now.
                    if (storedEvidence != null)
                        o["evidence"] = storedEvidence;
                    if (evidenceCut)
                    {
                        o["evidenceTruncated"] = true;
                        o["evidenceChars"] = evidenceChars;
                    }
                }
                if (!detailCut)
                {
                    o.Remove("detailTruncated");
                    o.Remove("detailChars");
                }
                if (string.IsNullOrEmpty(evidence) ||
                    !evidenceCut)
                {
                    o.Remove("evidenceTruncated");
                    o.Remove("evidenceChars");
                }
                string richSeverity =
                    eventName == "user_visible_outcome"
                        ? (richOutcome == "failure" ? "error"
                            : richOutcome == "success" ? "info"
                            : "warning")
                        : (richOutcome == "failure" ||
                           richOutcome == "ambiguous"
                            ? "warning" : "info");
                o["severity"] = richSeverity;
                bool jsonOk = Logger.RuntimeEventJson(
                    o.ToString(Formatting.None));
                BugMonitor.RecordRichMirrored(
                    richSeverity,
                    CategoryOf(eventName), eventName, status,
                    richSummary,
                    "status=" + status +
                    "; elapsedMs=" + (state != null
                        ? ElapsedMs(state.StartedTicks) : 0) +
                    (string.IsNullOrEmpty(provider) ? "" : "; provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : "; model=" + model) +
                    (string.IsNullOrEmpty(why) ? "" : "; why=" + why) +
                    "; chars=" + text.Length +
                    "; truncated=" + truncated +
                    "; outcome=" + richOutcome +
                    // mon2207d26: structured fields past
                    // the 900 detail cut (or inside the
                    // evidence string) existed only in
                    // the journal; rich path had no
                    // structured prefix like WriteEvent.
                    StructuredPrefix(detail) +
                    IdentityDetailSuffix(o) +
                    (string.IsNullOrEmpty(safeDetail) ? "" : "; " + safeDetail),
                    host, Logger.OfficeVersion, traceId,
                    textField, recorded, text.Length, truncated,
                    provider, model, why, evidence,
                    seq, utc, safeDetail ?? "",
                    detailCut, detailChars, richOutcome,
                    storedEvidence,
                    string.IsNullOrEmpty(evidence)
                        ? (bool?)null : evidenceCut,
                    evidenceChars, storedExtra);
                Logger.RuntimeJourney("seq=" + seq +
                    " tsLocal=" + BugMonitor.FormatLocal(utc) +
                    " trace=" + traceId +
                    " category=" + CategoryOf(eventName) +
                    " event=" + eventName +
                    (string.IsNullOrEmpty(provider) ? "" : " provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : " model=" + model) +
                    " status=" + status + " chars=" + text.Length +
                    (string.IsNullOrEmpty(why) ? "" : " why=" + why));
            }
            catch
            {
                // Journal failures must never interrupt chat execution.
            }
        }

        // Structured tokens extracted from the FULL
        // detail for the journal must reach the mirror
        // too: its stored detail is the 900-char cut,
        // so fields past the cut existed in one monitor
        // only (mon1337 structured, mon2207d26 rich).
        // Duplicate-evidence keys ride EVERY occurrence:
        // verified=false / larger failedWrites / a real
        // errorCode after None past the cut reconciled
        // only on the journal side (mon2207d26).
        private static string StructuredPrefix(
            string detail)
        {
            if (string.IsNullOrEmpty(detail)) return "";
            var detailTokens = ParseDetailTokens(detail);
            var prefix = new StringBuilder();
            foreach (string field in StructuredFields)
            {
                string fieldValue;
                if (detailTokens.TryGetValue(field,
                        out fieldValue) &&
                    !string.IsNullOrEmpty(fieldValue))
                    prefix.Append("; ").Append(field)
                        .Append('=').Append(fieldValue);
            }
            // mon2207d26: tool/capability/skill/mode/
            // type promote outside StructuredFields;
            // past the cut they were journal-only.
            foreach (string field in new[]
                { "tool", "capability", "skill",
                  "mode", "type", "why" })
            {
                string fieldValue;
                if (detailTokens.TryGetValue(field,
                        out fieldValue) &&
                    !string.IsNullOrEmpty(fieldValue))
                    prefix.Append("; ").Append(field)
                        .Append('=').Append(fieldValue);
            }
            foreach (string key in new[]
                { "verified", "failedWrites",
                  "errorCode", "hresult", "hresultHex" })
                foreach (string v in
                    ExtractDetailTokens(detail, key))
                    prefix.Append("; ").Append(key)
                        .Append('=').Append(v);
            return prefix.ToString();
        }

        private static bool WriteEvent(string eventName, string toolName, string status, long? elapsedMs,
            ErrorCode? errorCode, string detail, int? hresult)
        {
            lock (WriteGate)
                return WriteEventLocked(eventName, toolName, status, elapsedMs,
                    errorCode, detail, hresult, true);
        }

        private static bool WriteEventLocked(string eventName,
            string toolName, string status, long? elapsedMs,
            ErrorCode? errorCode, string detail, int? hresult,
            bool mirrorToBugMonitor)
        {
            bool recorded = false;
            try
            {
                var state = Current.Value;
                // Forked branch event after terminal: not
                // attached to the closed trace (terminal
                // events themselves still carry it).
                if (state != null &&
                    state.TerminalClaimed != 0 &&
                    eventName != "request_complete" &&
                    eventName != "request_abort")
                    state = null;
                if (state == null &&
                    (eventName == "request_phase" ||
                     eventName == "activity" ||
                     eventName == "activity_display" ||
                     eventName == "user_visible_outcome"))
                    state = LastCompletedWithin(30000);
                string traceId = state != null ? state.TraceId : "no-trace";
                var pair = state != null ? state.Pair : null;
                string provider = pair != null ? pair.Provider : null;
                string model = pair != null ? pair.Model : null;
                int hostChars = state != null
                    ? state.HostChars : 0;
                string host = state != null ? state.Host : null;
                if (string.IsNullOrEmpty(host))
                {
                    host = BugMonitor.CanonicalHost(
                        SafeTokenMeasured(Logger.HostName,
                            32, out hostChars)) ?? "unknown";
                    if (host == "unknown") hostChars = 0;
                }

                int eventChars, toolChars, statusChars;
                string safeEvent = SafeTokenMeasured(
                    eventName, 80, out eventChars);
                string safeTool = SafeTokenMeasured(
                    toolName, 100, out toolChars);
                // mon1937d26: mirror caps status at 64
                // and lowercases it; journal 80/raw-case
                // stored a different identity and the
                // stamp fired on one side only. Lowercase
                // before the cap so length-changing folds
                // measure identically on both sides.
                string safeStatus = SafeTokenMeasured(
                    status == null ? null
                        : status.ToLowerInvariant(),
                    64, out statusChars);
                bool detailCut;
                int detailChars;
                string safeDetail = SafeDetail(detail, 900,
                    out detailCut, out detailChars);
                string capability = ExtractDetailToken(detail, "capability");
                // mon1407: classify on the ORIGINAL event/status,
                // not the 80-char stored tokens (failure tail cut).
                string category = CategoryOf(eventName, toolName, capability);
                string outcome = OutcomeOf(status, detail);
                // mon0137: errorCode/hresult failure evidence was
                // ignored by outcome (severity/diagnostic said
                // failure, outcome said other/success).
                if (outcome != "ambiguous" &&
                    ((errorCode.HasValue &&
                      errorCode.Value != ErrorCode.None) ||
                     (hresult.HasValue && hresult.Value != 0)))
                    outcome = "failure";
                // mon2137d26: failure-shaped event/status
                // recorded outcome=other here and failure
                // in the mirror (other+warning remap).
                if (outcome == "other" &&
                    (IsFailureStatus(status) ||
                     IsFailureEvent(eventName, status) ||
                     IsTerminalFailure(eventName, status)))
                    outcome = "failure";
                // mon0007: journal duration uncapped while
                // BugMonitor caps: dual records disagreed.
                long durationMs = elapsedMs.HasValue
                    ? BugMonitor.CapDurationMs(elapsedMs.Value) : 0;
                int summaryChars;
                string summary = SummaryOf(category, safeEvent, safeStatus,
                    safeTool, durationMs, errorCode, hresult,
                    out summaryChars);
                long seq;
                DateTime utc;
                BugMonitor.AllocateStamp(out seq, out utc);

                var o = new JObject
                {
                    ["seq"] = seq,
                    ["seqSpace"] = "journal",
                    ["journalSeq"] = seq,
                    ["source"] = "journal",
                    ["sessionId"] = BugMonitor.CurrentSessionId,
                    ["tsUtc"] = BugMonitor.FormatUtc(utc),
                    ["tsLocal"] = BugMonitor.FormatLocal(utc),
                    ["traceId"] = traceId,
                    ["thread"] = Thread.CurrentThread.ManagedThreadId,
                    // mon2207d26: mirror names it
                    // threadId; carry both spellings.
                    ["threadId"] = Thread.CurrentThread.ManagedThreadId,
                    ["processId"] = ProcessId,
                    ["category"] = category,
                    // mon2107d26: null/punctuation event
                    // stored JSON null operation while
                    // the mirror stored "unknown".
                    ["event"] = safeEvent ?? "unknown",
                    ["operation"] = safeEvent ?? "unknown",
                    ["status"] = safeStatus ?? "recorded",
                    ["summary"] = summary,
                    ["durationMs"] = durationMs
                };
                o["host"] = host;
                if (!string.IsNullOrEmpty(provider)) o["provider"] = provider;
                if (!string.IsNullOrEmpty(model)) o["model"] = model;
                if (!string.IsNullOrEmpty(safeTool)) o["tool"] = safeTool;
                // mon1807d26: identity/summary stamps,
                // journal side of the 1737 particles.
                StampIdentity(o, "operation", eventChars);
                StampIdentity(o, "status", statusChars);
                StampIdentity(o, "tool", toolChars);
                StampIdentity(o, "summary", summaryChars);
                StampIdentity(o, "host", hostChars);
                if (state != null)
                {
                    StampIdentity(o, "provider",
                        state.ProviderChars);
                    StampIdentity(o, "model",
                        state.ModelChars);
                    StampIdentity(o, "traceId",
                        state.TraceIdChars);
                }
                StampOfficeVersion(o);
                o["outcome"] = outcome;
                AddStructuredFields(o, safeTool, detail);
                if (elapsedMs.HasValue) o["elapsedMs"] = durationMs;
                // mon1707d26: BugMonitor stamps
                // durationMsCapped; journal silently capped.
                if (elapsedMs.HasValue &&
                    (elapsedMs.Value < 0 ||
                     elapsedMs.Value >
                         30L * 24 * 60 * 60 * 1000))
                    o["durationMsCapped"] = true;
                if (errorCode.HasValue && errorCode.Value != ErrorCode.None) o["errorCode"] = errorCode.Value.ToString();
                // mon1337: errorCode/hresult makes the particle
                // critical even when the detail carried neither.
                if ((errorCode.HasValue &&
                     errorCode.Value != ErrorCode.None) ||
                    (hresult.HasValue && hresult.Value != 0))
                    o["critical"] = true;
                if (hresult.HasValue) o["hresult"] = hresult.Value;
                if (!string.IsNullOrEmpty(safeDetail)) o["detail"] = safeDetail;
                // mon0007: 900-char detail truncation was silent;
                // structured fields came from the full detail, so
                // stored-detail parsers reached another verdict.
                if (detailCut)
                {
                    o["detailTruncated"] = true;
                    o["detailChars"] = detailChars;
                }
                else
                {
                    // mon2207d26: producer detail stamp
                    // in a short detail kept here, deleted
                    // by the mirror override. Measured
                    // truth wins on both.
                    o.Remove("detailTruncated");
                    o.Remove("detailChars");
                }
                // mon2207d26: severity existed only in
                // the mirror; journal readers could not
                // see the recorded severity at all.
                bool failure0 = (hresult.HasValue && hresult.Value != 0) ||
                    (errorCode.HasValue &&
                     errorCode.Value != ErrorCode.None) ||
                    IsFailureStatus(status) ||
                    IsFailureEvent(eventName, status);
                // Mirror upgrades info->warning on
                // failure/ambiguous outcome; same here.
                o["severity"] = IsTerminalFailure(eventName, status)
                    ? "error" : failure0 ||
                        outcome == "ambiguous" ||
                        outcome == "failure" ||
                        safeEvent == "imperfection"
                        ? "warning" : "info";
                bool jsonOk = Logger.RuntimeEventJson(o.ToString(Formatting.None));

                // Bug-monitor flight recorder: every provider/tool stage is
                // a breadcrumb; failures are also persisted to
                // omnix-bugs.json with category + trace correlation.
                // mon2307: ErrorCode.None / S_OK hresult is
                // success evidence, not a failure.
                bool failure = (hresult.HasValue && hresult.Value != 0) ||
                    (errorCode.HasValue &&
                     errorCode.Value != ErrorCode.None) ||
                    IsFailureStatus(status) ||
                    IsFailureEvent(eventName, status);
                string severity = IsTerminalFailure(eventName, status)
                    ? "error" : failure || outcome == "ambiguous" ||
                        safeEvent == "imperfection"
                        ? "warning" : "info";
                // mon1337: structured fields were extracted
                // from the FULL detail for the journal, but the
                // bug-doc mirror carried only the 900-char
                // truncated detail: fields past the cut existed
                // in one monitor and not the other, unrecorded.
                // Prefix the extracted tokens so both agree.
                string structuredPrefix =
                    StructuredPrefix(detail);
                bool monitorOk = !mirrorToBugMonitor ||
                BugMonitor.RecordStructuredMirrored(severity,
                    category, safeEvent, safeStatus, summary,
                    "status=" + (safeStatus ?? "") +
                    "; journalSeq=" + seq +
                    (string.IsNullOrEmpty(safeTool) ? "" : "; tool=" + safeTool) +
                    (elapsedMs.HasValue ? "; elapsedMs=" + durationMs : "") +
                    // mon2107d26: mirror received the
                    // pre-capped duration, so its capped
                    // stamp never fired.
                    (elapsedMs.HasValue &&
                     (elapsedMs.Value < 0 ||
                      elapsedMs.Value >
                          30L * 24 * 60 * 60 * 1000)
                        ? "; durationMsCapped=True" : "") +
                    // mon2207d26: synthetic errorCode=None
                    // first-token shadowed a real detail
                    // errorCode in the mirror.
                    (errorCode.HasValue &&
                     errorCode.Value != ErrorCode.None
                        ? "; errorCode=" + errorCode.Value
                        : "") +
                    (hresult.HasValue ? "; hresult=0x" + hresult.Value.ToString("X8") : "") +
                    (string.IsNullOrEmpty(provider) ? "" : "; provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : "; model=" + model) +
                    "; outcome=" + outcome + structuredPrefix +
                    IdentityDetailSuffix(o) +
                    (string.IsNullOrEmpty(safeDetail) ? "" : "; " + safeDetail),
                    durationMs, host, Logger.OfficeVersion, traceId,
                    seq, utc, safeDetail ?? "",
                    detailCut, detailChars, outcome);

                var line = new StringBuilder();
                line.Append("seq=").Append(seq)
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
                recorded = jsonOk || monitorOk || journeyOk;
            }
            catch
            {
                // Journal failures must never interrupt Office or provider execution.
            }
            return recorded;
        }

        /// <summary>Failure-shaped statuses are warning-severity so
        /// summary.failureCount/lastFailure see them. Exact-match
        /// lists missed Ali's database_apply incomplete_visible and
        /// plan_submit_failed_visible (recorded as info), skill_gate
        /// reject and stage verification_failed.</summary>
        /// <summary>ONE critical predicate for journal and bug
        /// document (mon0307): the two hand-rolled copies disagreed
        /// (timeout critical only in the journal;
        /// failover_recovered critical only in the bug doc via a
        /// raw "fail" substring), so trim protection and
        /// criticalEvents counted a different set than the export.
        /// Severity is known only on the bug-doc side.</summary>
        // mon1137: classifiers never trimmed/folded, so a
        // padded or case-variant status/event from a legacy
        // writer or hand-edited file read as neither failure
        // nor success, category fell to general and critical
        // particles were evictable. One fold for all of them.
        private static string Fold(string value)
        {
            // mon1737d: camelCase/PascalCase machine tokens
            // (errorFree, noError, completedVerified,
            // providerCall) hit no separator rule, so negated
            // forms read as failures and families fell to
            // general. Split case boundaries first (incl.
            // acronym edge HTTPError -> http_error).
            string raw = (value ?? "").Trim();
            var camel = new StringBuilder(raw.Length + 4);
            for (int i = 0; i < raw.Length; i++)
            {
                if (i > 0 && char.IsUpper(raw[i]) &&
                    (char.IsLower(raw[i - 1]) ||
                     char.IsDigit(raw[i - 1]) ||
                     (char.IsUpper(raw[i - 1]) &&
                      i + 1 < raw.Length &&
                      char.IsLower(raw[i + 1]))))
                    camel.Append('_');
                camel.Append(raw[i]);
            }
            string s = camel.ToString().ToLowerInvariant();
            // mon1607: hyphen/space/colon/equals forms of the
            // same machine token ("error-free", "no error",
            // "errors=0") classified differently from the
            // underscore form. Collapse separator runs to "_"
            // ('.' kept: capability ids use it, see CategoryOf).
            // mon1637: slash form too ("error/free",
            // "provider/call" -> provider_call).
            // mon1707: pipe/semicolon/plus/backslash and
            // unicode spaces/dashes (NBSP, non-breaking
            // hyphen from rich-text/legacy writers) are the
            // same separator class.
            bool anySep = false;
            foreach (char c in s)
                if (IsFoldSeparator(c)) { anySep = true; break; }
            if (!anySep) return s;
            var sb = new StringBuilder(s.Length);
            bool sep = false;
            foreach (char c in s)
            {
                if (IsFoldSeparator(c))
                {
                    sep = true;
                    continue;
                }
                if (sep && sb.Length > 0) sb.Append('_');
                sep = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool IsFoldSeparator(char c)
        {
            return c == '-' || c == ' ' || c == '\t' ||
                c == ':' || c == '=' || c == '/' ||
                c == '|' || c == ';' || c == '+' ||
                c == '\\' || c == '\r' || c == '\n' ||
                c == '\u00A0' || c == '\u202F' ||
                c == '\u205F' || c == '\u3000' ||
                (c >= '\u2000' && c <= '\u200A') ||
                (c >= '\u2010' && c <= '\u2014') ||
                c == '\u2212';
        }

        // mon1707: dotted machine tokens ("error.free",
        // "provider.call", "completed.verified") classified
        // differently from the underscore form. Fold keeps
        // '.' for capability ids; classifiers fold it too.
        private static string FoldToken(string value)
        {
            return Fold(value).Replace('.', '_');
        }

        internal static bool IsCriticalEvent(string operation,
            string status, string severity)
        {
            string op = FoldToken(operation);
            string sev = Fold(severity);
            // mon0837: substring matching made look-alike names
            // (my_database_preview, not_write_preview) critical
            // while dual_monitor_disagreement/proactive_audit/
            // request_abort were evictable. Match operation
            // families by prefix/suffix, name the ledger
            // particles explicitly.
            return sev == "error" || sev == "fatal" ||
                op.StartsWith("database_", StringComparison.Ordinal) ||
                op == "page_setup" ||
                op.StartsWith("page_setup_", StringComparison.Ordinal) ||
                op == "request_complete" ||
                op == "request_abort" ||
                op.StartsWith("write_", StringComparison.Ordinal) ||
                op == "skill_gate" ||
                op.StartsWith("skill_gate_", StringComparison.Ordinal) ||
                op == "execution_plan" ||
                op.StartsWith("execution_plan_", StringComparison.Ordinal) ||
                op.EndsWith("_transition", StringComparison.Ordinal) ||
                op.StartsWith("postcondition", StringComparison.Ordinal) ||
                op == "imperfection" ||
                op == "dual_monitor_disagreement" ||
                op == "proactive_audit" ||
                IsFailureStatus(status);
        }

        internal static bool IsFailureStatus(string status)
        {
            string s = FoldToken(status);
            // mon1407: exact negated forms (no_failure,
            // not_cancelled...) hit the failure-tail rules
            // before the reassurance check below.
            if (s == "error_free" || s == "errors_free" ||
                s == "failure_free" || s == "failures_free")
                return false;
            foreach (string neg in new[]
            {
                "no_", "not_", "never_", "without_", "zero_",
                "non_"
            })
                if (s.StartsWith(neg, StringComparison.Ordinal))
                {
                    string rest = s.Substring(neg.Length);
                    if (rest == "failed" || rest == "failure" ||
                        rest == "error" || rest == "timeout" ||
                        rest == "cancelled" || rest == "blocked" ||
                        rest == "rejected" || rest == "exception" ||
                        // mon1507: plural negated forms.
                        rest == "failures" || rest == "errors" ||
                        rest == "timeouts" || rest == "exceptions" ||
                        // mon1607: not_an_error / not_a_failure.
                        rest == "an_error" || rest == "a_failure" ||
                        rest == "an_exception" ||
                        rest == "a_timeout")
                        return false;
                }
            // Negated/recovered statuses are not failures:
            // error_free, no_error, nonempty (contains "empty"),
            // failover_recovered and observed (imperfection) were
            // all counted as failures by substring matching.
            // Reassurance substrings must not hide a real failure
            // tail: failover_failed / no_error_then_failed are
            // failures, failover_recovered / error_free are not.
            bool failureTail =
                s.EndsWith("_failed", StringComparison.Ordinal) ||
                s.EndsWith("_failure", StringComparison.Ordinal) ||
                (s.EndsWith("_error", StringComparison.Ordinal) &&
                 !s.EndsWith("no_error", StringComparison.Ordinal)) ||
                // mon1337: reassurance prefixes masked real
                // timeout/cancelled/blocked tails.
                s.EndsWith("_timeout", StringComparison.Ordinal) ||
                s.EndsWith("_cancelled", StringComparison.Ordinal) ||
                s.EndsWith("_blocked", StringComparison.Ordinal) ||
                s.EndsWith("_rejected", StringComparison.Ordinal) ||
                s.EndsWith("_exception", StringComparison.Ordinal) ||
                // mon2107d26: pane_unavailable (ribbon
                // producers) read info/other; suffixed
                // _unavailable escaped the exact match.
                s.EndsWith("_unavailable", StringComparison.Ordinal) ||
                s.IndexOf("_then_failed", StringComparison.Ordinal) >= 0;
            if (!failureTail &&
                (s == "observed" || s == "recovered" ||
                s.IndexOf("error_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("nonempty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_empty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("non_empty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failure_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("fail_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_failure", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("zero_error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("zero_failure", StringComparison.Ordinal) >= 0 ||
                // mon1437: plural negated forms.
                s.IndexOf("no_errors", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_failures", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("zero_errors", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("zero_failures", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("without_errors", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("without_failures", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("errors_none", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failures_none", StringComparison.Ordinal) >= 0 ||
                // mon1637: singular *_none, leading zero count
                // (anchored: "10_errors" must stay a failure),
                // negated head with benign suffix.
                s.IndexOf("error_none", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failure_none", StringComparison.Ordinal) >= 0 ||
                s == "0_errors" || s == "0_failures" ||
                s == "0_error" || s == "0_failure" ||
                s.StartsWith("0_errors_", StringComparison.Ordinal) ||
                s.StartsWith("0_failures_", StringComparison.Ordinal) ||
                s.StartsWith("not_failed_", StringComparison.Ordinal) ||
                s.StartsWith("never_failed_", StringComparison.Ordinal) ||
                s.StartsWith("not_an_error", StringComparison.Ordinal) ||
                s.StartsWith("not_a_failure", StringComparison.Ordinal) ||
                // mon1507: plural _free / free_of / count-zero.
                s.IndexOf("errors_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failures_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("free_of_errors", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("free_of_failures", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("error_count_zero", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failure_count_zero", StringComparison.Ordinal) >= 0 ||
                // mon1607: *_zero / count_0 / errors_0 forms.
                s.IndexOf("errors_zero", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failures_zero", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("error_zero", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failure_zero", StringComparison.Ordinal) >= 0 ||
                // Exact tail, so errors_01 (one error) is not
                // reassurance by substring.
                s.EndsWith("error_count_0", StringComparison.Ordinal) ||
                s.EndsWith("failure_count_0", StringComparison.Ordinal) ||
                s.EndsWith("errors_0", StringComparison.Ordinal) ||
                s.EndsWith("failures_0", StringComparison.Ordinal) ||
                s.IndexOf("errorless", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("without_error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("without_failure", StringComparison.Ordinal) >= 0 ||
                // mon0907: negated truncation/refusal/malformed
                // read as failures by substring.
                s.IndexOf("not_truncated", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("untruncated", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("truncation_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_truncation", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_malformed", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_malformed", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_refusal", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_refused", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("without_refusal", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_incomplete", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_partial", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failover", StringComparison.Ordinal) >= 0 ||
                s.EndsWith("_recovered", StringComparison.Ordinal)))
                return false;
            // Ali file: runtime_failure, finish_length,
            // text_without_write, not_eligible, length, partial,
            // bounded_limit, safe_stop all recorded info, so
            // failureCount=10 undercounted the real failures.
            return s.IndexOf("unsuccessful", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("not_successful", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("incomplete", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("truncat", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("empty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("malformed", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("refusal", StringComparison.Ordinal) >= 0 ||
                s == "exception" || s == "blocked" || s == "reject" ||
                // mon2307: suffixed forms escaped exact match
                // (provider_exception, ask_mode_blocked,
                // before_write_rejected, gate_rejected,
                // cancelled_provider...).
                s.EndsWith("_exception", StringComparison.Ordinal) ||
                s.EndsWith("_blocked", StringComparison.Ordinal) ||
                s.EndsWith("_rejected", StringComparison.Ordinal) ||
                s.EndsWith("_reject", StringComparison.Ordinal) ||
                s.StartsWith("cancelled_", StringComparison.Ordinal) ||
                s.EndsWith("_cancelled", StringComparison.Ordinal) ||
                s.EndsWith("_timeout", StringComparison.Ordinal) ||
                s.EndsWith("_unavailable", StringComparison.Ordinal) ||
                s == "rejected" || s == "handler_unavailable" ||
                s == "timeout" || s == "plan_mismatch" ||
                s == "cancelled" || s == "not_shown" ||
                // mon0837: PageSetup warning_continued recorded
                // info/other, invisible to failure counts while
                // DiagnosticReport flagged it.
                s == "warning_continued" ||
                s == "stopped" || s == "unavailable" ||
                s == "finish_length" || s == "length" ||
                s == "text_without_write" || s == "not_eligible" ||
                s == "partial" || s == "bounded_limit" ||
                s == "safe_stop" || s == "content_filter" ||
                s.EndsWith("_content_filter", StringComparison.Ordinal) ||
                s == "circuit_open" || s == "no_model_selected" ||
                s == "vision_not_supported" || s == "not_whitelisted" ||
                s == "ask_blocked_write" || s == "no_valid_answer" ||
                s == "provider_error" || s == "tripped" ||
                s == "warn_blocked" || s == "privacy_blocked" ||
                s == "readback_mismatch" || s == "apply_failed" ||
                s == "snapshot_failed" || s == "rollback_failed" ||
                s == "needs_repair" || s == "check_failed" ||
                s == "check_error" ||
                // mon0137: invalid_path export was info/other
                // here but warning in MonitorIntelligence.
                s.StartsWith("invalid_", StringComparison.Ordinal) ||
                IsAmbiguousStatus(s) || s == "unknown_operation";
        }

        /// <summary>Ambiguous outcomes: something may have happened but
        /// was not verified. Never success; counted separately and
        /// warning-severity so summaries cannot hide them.</summary>
        internal static bool IsAmbiguousStatus(string status)
        {
            string s = FoldToken(status);
            if (s.IndexOf("no_verified_progress",
                    StringComparison.Ordinal) >= 0 ||
                s.IndexOf("final_before_readback",
                    StringComparison.Ordinal) >= 0 ||
                s.IndexOf("model_tools_not_verified",
                    StringComparison.Ordinal) >= 0 ||
                s.IndexOf("unknown_outcome",
                    StringComparison.Ordinal) >= 0)
                return true;
            // mon0907: substring matching made "impartial"
            // ambiguous (contains "partial") and negated
            // "not_uncertain" ambiguous. Match whole
            // underscore segments, honouring negation.
            string[] segments = s.Split('_');
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i];
                bool negated = i > 0 &&
                    (segments[i - 1] == "not" ||
                     segments[i - 1] == "no" ||
                     segments[i - 1] == "non" ||
                     segments[i - 1] == "without" ||
                     segments[i - 1] == "never");
                if (seg == "verified" && negated) return true;
                if (negated) continue;
                if (seg == "ambiguous" || seg == "uncertain" ||
                    seg == "unverified" || seg == "partial" ||
                    seg == "incomplete")
                    return true;
            }
            return false;
        }

        internal static bool IsSuccessStatus(string status)
        {
            string s = FoldToken(status);
            return s == "success" || s == "completed" ||
                s == "completed_verified" || s == "checkpoint_verified" ||
                s == "verified" || s == "built" || s == "saved" ||
                s == "exported" || s == "journalled" || s == "pass" ||
                s == "shown" || s == "loaded" || s == "loaded_composition" ||
                s == "readback_verified" || s == "rollback_verified" ||
                s == "applied" || s == "check_passed" ||
                s == "complete" || s == "imported" ||
                s == "error_free" ||
                s.StartsWith("auto_loaded", StringComparison.Ordinal);
        }

        // mon0907d27: one write-evidence rule for
        // OutcomeOf, Diagnose and both structured
        // reconciliations. verified=0.0/0.5/+0 and
        // failedWrites=+3/many read clean success:
        // only an affirmative bool form is verified,
        // only an unsigned integral zero is a clean
        // failed-write count; fractional, signed,
        // overflow and garbage forms are unusable
        // evidence, never success.
        internal static bool VerifiedTokenUnverified(
            string raw)
        {
            if (raw == null) return false;
            string t = raw.Trim().TrimEnd('.');
            if (t.Length == 0) return true;
            if (string.Equals(t, "false",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t, "no",
                    StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(t, "true",
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t, "yes",
                    StringComparison.OrdinalIgnoreCase))
                return false;
            bool value;
            if (BugMonitor.TryBoolParticle(
                    new JValue(t), out value))
                return !value;
            return true;
        }

        internal static bool FailedWritesTokenAmbiguous(
            string raw)
        {
            if (raw == null) return false;
            string t = raw.Trim().TrimEnd('.');
            if (t.Length == 0) return true;
            int i = t[0] == '+' ? 1 : 0;
            if (i >= t.Length) return true;
            for (; i < t.Length; i++)
                if (t[i] != '0' && t[i] != '\u06f0' &&
                    t[i] != '\u0660') return true;
            return false;
        }

        internal static bool HasUnverifiedWriteEvidence(
            string detail)
        {
            foreach (string v in ExtractDetailTokens(
                         detail, "verified"))
                if (VerifiedTokenUnverified(v))
                    return true;
            foreach (string f in ExtractDetailTokens(
                         detail, "failedWrites"))
                if (FailedWritesTokenAmbiguous(f))
                    return true;
            return false;
        }

        /// <summary>Canonical outcome: success|failure|ambiguous|other.
        /// Ambiguous wins over a success-shaped status whenever the
        /// detail says unverified / failed writes / outcome=ambiguous.</summary>
        // Strict detail tokens: key=value at start or after
        // ';' only, every occurrence (worst evidence wins
        // in OutcomeOf).
        private static System.Collections.Generic.List<string>
            ExtractStrictTokens(string detail, string key)
        {
            var values =
                new System.Collections.Generic.List<string>();
            if (string.IsNullOrEmpty(detail)) return values;
            int searchFrom = 0;
            while (searchFrom < detail.Length)
            {
                int at = detail.IndexOf(key, searchFrom,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;
                // Strict boundary (start/;/ {/,) allowing a
                // quote before the key: quoted/spaced/JSON
                // evidence (outcome="failure", {"outcome":..})
                // counts, provider prose does not.
                int i = at - 1;
                if (i >= 0 && (detail[i] == '"' ||
                               detail[i] == '\''))
                    i--;
                while (i >= 0 && (detail[i] == ' ' ||
                       detail[i] == '\t' ||
                       detail[i] == '\r' ||
                       detail[i] == '\n')) i--;
                bool boundary = i < 0 || detail[i] == ';' ||
                    detail[i] == '{' || detail[i] == ',';
                string value;
                int end;
                if (boundary &&
                    TryReadDetailValue(detail,
                        at + key.Length, out value, out end))
                {
                    values.Add(value);
                    searchFrom = Math.Max(end,
                        at + key.Length);
                }
                else searchFrom = at + key.Length;
            }
            return values;
        }

        internal static string OutcomeOf(string status, string detail)
        {
            string s = FoldToken(status);
            // Exact token match, not substring: xoutcome=ambiguous
            // and outcome=ambiguousness flipped successes to
            // ambiguous/failure.
            // mon1707: conflicting duplicate evidence
            // (outcome=success then outcome=failure,
            // verified=true then verified=false) read as
            // clean success because only the first token
            // was seen. Every occurrence counts; the
            // worst evidence wins.
            // Boundary tokens only (integration mon0337):
            // provider text "reason=provider said
            // outcome=ambiguous" forged the outcome through
            // the space token boundary.
            var outcomeTokens = ExtractStrictTokens(
                detail, "outcome");
            if (IsAmbiguousStatus(s) ||
                outcomeTokens.Exists(t => string.Equals(t,
                    "ambiguous",
                    StringComparison.OrdinalIgnoreCase)))
                return "ambiguous";
            // An explicit outcome=failure in the detail defeats a
            // success-shaped status (never count it success).
            if (outcomeTokens.Exists(t => string.Equals(t,
                    "failure",
                    StringComparison.OrdinalIgnoreCase)))
                return "failure";
            if (IsFailureStatus(s)) return "failure";
            // mon0007: verified=false / failedWrites>0 is
            // ambiguous whatever the status (Diagnose already
            // said so; OutcomeOf disagreed), and an explicit
            // outcome=success token (CompleteRequest intent-route
            // / deterministic paths) was ignored as "other".
            // long parse: failedWrites=9999999999 overflowed int
            // and read as success.
            // mon1337: verified=false. (sentence dot in token),
            // verified=0/no, failedWrites overflow (long.TryParse
            // fails) and 3.0 all read as verified success.
            // mon0907d27: shared write-evidence rule
            // (see VerifiedTokenUnverified).
            if (HasUnverifiedWriteEvidence(detail))
                return "ambiguous";
            // mon0137: detail-carried errorCode/hresult evidence
            // (parsers of the stored detail reached "other" while
            // severity/diagnostic said failure). None/S_OK is
            // success evidence, never failure.
            foreach (string codeToken in ExtractDetailTokens(
                         detail, "errorCode"))
                if (!string.IsNullOrEmpty(codeToken) &&
                    !string.Equals(codeToken, "None",
                        StringComparison.OrdinalIgnoreCase))
                    return "failure";
            foreach (string hrToken in ExtractDetailTokens(
                         detail, "hresult"))
            {
                if (string.IsNullOrEmpty(hrToken)) continue;
                long hrValue;
                bool parsed = hrToken.StartsWith("0x",
                        StringComparison.OrdinalIgnoreCase)
                    ? long.TryParse(hrToken.Substring(2),
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out hrValue)
                    : long.TryParse(hrToken, out hrValue);
                if (parsed && hrValue != 0) return "failure";
            }
            // Deterministic build completion is success
            // evidence (integration lane), after every
            // failure/ambiguity check above.
            if (s == "deterministic_build") return "success";
            if (s == "observed") return "other"; // imperfection
            if (IsSuccessStatus(s) ||
                outcomeTokens.Exists(t => string.Equals(t,
                    "success",
                    StringComparison.OrdinalIgnoreCase)))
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
            // mon1237: errorType (exception-object path) was
            // never extracted from detail, splitting identity
            // from the exceptionType alias.
            "errorType",
            // PageSetup particles, transition ledger, activity
            // correlation, imperfections:
            "valueKind", "expected", "observed", "actual", "address",
            "before", "explicit",
            "continued", "properties", "activityId", "generation",
            "lines", "kind", "transition", "fromState", "toState",
            "stepId", "stepIndex", "stepCount", "attempt",
            "checkKind", "checkKinds", "checkCount", "provenance",
            "aspect", "surface", "reason", "version", "rejections",
            "stepMs", "totalMs", "click", "suppressedRepeats",
            // mon0137: wait-phase attribution particles.
            "waitingFor", "waitMs", "phaseElapsedMs",
            "previousPhase", "previousElapsedMs",
            // mon0237: audit identity particles.
            "checkId", "auditCategory", "auditRunId",
            // mon1337: detail-only why/truncated/errorCode and
            // truncation markers were never promoted.
            "whyNoValidAnswer", "truncated", "errorCode",
            "detailTruncated", "detailChars", "originalChars",
            "recordedChars",
            // mon1807d26: identity truncation particles
            // ride the detail so the bug-doc mirror (fed
            // pre-cleaned identity) records the original
            // lengths the journal measured.
            "operationTruncated", "operationChars",
            "categoryTruncated", "categoryChars",
            "statusTruncated", "statusChars",
            "traceIdTruncated", "traceIdChars",
            "hostTruncated", "hostChars",
            "officeVersionTruncated", "officeVersionChars",
            "toolTruncated", "toolChars",
            "capabilityTruncated", "capabilityChars",
            "skillTruncated", "skillChars",
            "modeTruncated", "modeChars",
            "providerTruncated", "providerChars",
            "modelTruncated", "modelChars",
            "whyNoValidAnswerTruncated", "whyNoValidAnswerChars",
            "summaryTruncated", "summaryChars",
            "stageTruncated", "stageChars",
            "sheetTruncated", "sheetChars",
            "rangeTruncated", "rangeChars",
            "propertyTruncated", "propertyChars",
            "rootCauseTruncated", "rootCauseChars",
            "phaseTruncated", "phaseChars",
            "stepTruncated", "stepChars",
            "targetTruncated", "targetChars",
            "exceptionTypeTruncated", "exceptionTypeChars",
            "errorTypeTruncated", "errorTypeChars",
            "valueKindTruncated", "valueKindChars",
            "expectedTruncated", "expectedChars",
            "observedTruncated", "observedChars",
            "actualTruncated", "actualChars",
            "addressTruncated", "addressChars",
            "beforeTruncated", "beforeChars",
            "kindTruncated", "kindChars",
            "transitionTruncated", "transitionChars",
            "fromStateTruncated", "fromStateChars",
            "toStateTruncated", "toStateChars",
            "stepIdTruncated", "stepIdChars",
            "checkKindTruncated", "checkKindChars",
            "checkKindsTruncated", "checkKindsChars",
            "provenanceTruncated", "provenanceChars",
            "aspectTruncated", "aspectChars",
            "surfaceTruncated", "surfaceChars",
            "reasonTruncated", "reasonChars",
            "versionTruncated", "versionChars",
            "waitingForTruncated", "waitingForChars",
            "previousPhaseTruncated", "previousPhaseChars",
            "checkIdTruncated", "checkIdChars",
            "auditCategoryTruncated", "auditCategoryChars",
            "auditRunIdTruncated", "auditRunIdChars",
            // mon1837d26: PageSetup value= producer cap.
            "valueTruncated", "valueChars",
            // mon2107d26: capped-duration/wait stamps
            // and elapsed/hresult particles existed on
            // one side only.
            "durationMsCapped", "waitMsCapped",
            "previousElapsedMsCapped", "elapsedMs",
            "hresult",
            // mon2337d26: dual-monitor disagreement
            // particles were detail-only, so neither
            // monitor promoted them and the export
            // could not surface count/kinds/facets.
            "disagreements", "disagreementsOmitted",
            "disagreementKinds", "facetsChanged",
            "previousRunId",
            // mon0007d27: proactive-audit run summary
            // particles were message-text only, so the
            // journal/export could not surface overall,
            // checks, counts or persist truth.
            "overall", "checksRun", "checksSkipped",
            "findingCount", "auditErrors",
            "auditWarnings", "auditInfos",
            "dualDisagreements", "findingsPersisted",
            "findingsQueued", "skippedAreas",
            "snapshotPersisted", "snapshotQueued",
            // Lane B: reveal/live-follow target particles
            // were detail-only, so the export could not
            // surface where OMNIX actually went (sheet was
            // promoted, cell/slide/paragraph were not).
            "cell", "intendedSheet", "intendedCell",
            "slide", "paragraph", "shape", "index",
            "story", "row", "column", "chart", "table",
            "ribbon", "sheetHash"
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
                "waitMs", "phaseElapsedMs", "previousElapsedMs",
                "detailChars", "originalChars", "recordedChars",
                "operationChars", "categoryChars", "statusChars", "traceIdChars", "hostChars", "officeVersionChars", "toolChars", "capabilityChars", "skillChars", "modeChars", "providerChars", "modelChars", "whyNoValidAnswerChars", "summaryChars", "stageChars", "sheetChars", "rangeChars", "propertyChars", "rootCauseChars", "phaseChars", "stepChars", "targetChars", "exceptionTypeChars", "errorTypeChars", "valueKindChars", "expectedChars", "observedChars", "actualChars", "addressChars", "beforeChars", "kindChars", "transitionChars", "fromStateChars", "toStateChars", "stepIdChars", "checkKindChars", "checkKindsChars", "provenanceChars", "aspectChars", "surfaceChars", "reasonChars", "versionChars", "waitingForChars", "previousPhaseChars", "checkIdChars", "auditCategoryChars", "auditRunIdChars", "valueChars",
                "elapsedMs", "hresult",
                "disagreements", "disagreementsOmitted",
                "checksRun", "checksSkipped",
                "findingCount", "auditErrors",
                "auditWarnings", "auditInfos",
                "dualDisagreements"
            });

        internal static void AddStructuredFields(JObject o, string tool,
            string detail)
        {
            if (o == null) return;
            var tokens = ParseDetailTokens(detail);
            // mon2107d26: tool carried only in detail
            // was promoted by the mirror, dropped here.
            string detailTool;
            if (o["tool"] == null &&
                tokens.TryGetValue("tool", out detailTool) &&
                !string.IsNullOrEmpty(detailTool))
                SafeTokenStamped(o, "tool", detailTool,
                    100);
            // mon2107d26: exception type=/hresult=
            // detail tokens never promoted (mirror
            // summary lastFailure read them absent).
            string typeToken;
            // mon2207d26: explicit exceptionType wins
            // over the type alias (mirror order);
            // journal promoted the alias first.
            if (o["exceptionType"] == null &&
                !tokens.ContainsKey("exceptionType") &&
                tokens.TryGetValue("type", out typeToken) &&
                !string.IsNullOrEmpty(typeToken))
                SafeTokenStamped(o, "exceptionType",
                    typeToken, 100);
            if (o["hresult"] == null)
            {
                string hrToken;
                if (!tokens.TryGetValue("hresult",
                        out hrToken))
                    tokens.TryGetValue("hresultHex",
                        out hrToken);
                long hrValue;
                bool hrParsed = false;
                if (!string.IsNullOrEmpty(hrToken))
                    hrParsed = hrToken.StartsWith("0x",
                            StringComparison
                                .OrdinalIgnoreCase)
                        ? long.TryParse(
                            hrToken.Substring(2),
                            System.Globalization
                                .NumberStyles.HexNumber,
                            System.Globalization
                                .CultureInfo
                                .InvariantCulture,
                            out hrValue)
                        : long.TryParse(hrToken,
                            out hrValue);
                else hrValue = 0;
                if (hrParsed)
                    o["hresult"] = hrValue >= int.MinValue &&
                        hrValue <= int.MaxValue
                        ? (int)hrValue
                        : unchecked((int)hrValue);
            }
            // mon1807d26: structured identity caps were
            // silent on the journal side.
            string capability;
            tokens.TryGetValue("capability", out capability);
            if (!string.IsNullOrEmpty(capability))
                SafeTokenStamped(o, "capability",
                    capability, 100);
            string skill;
            tokens.TryGetValue("skill", out skill);
            if (!string.IsNullOrEmpty(skill))
                SafeTokenStamped(o, "skill", skill, 160);
            string mode;
            tokens.TryGetValue("mode", out mode);
            if (!string.IsNullOrEmpty(mode))
                SafeTokenStamped(o, "mode",
                    mode.ToLowerInvariant(), 32);
            // mon1937d26: mirror re-caps waitingFor at
            // 64 lowercase after the generic 100 loop;
            // journal kept 100/raw-case, so wait phases
            // split between the two monitors.
            string waitingFor;
            tokens.TryGetValue("waitingFor", out waitingFor);
            if (!string.IsNullOrEmpty(waitingFor))
                SafeTokenStamped(o, "waitingFor",
                    waitingFor.ToLowerInvariant(), 64);
            foreach (string field in StructuredFields)
            {
                string value;
                tokens.TryGetValue(field, out value);
                if (string.IsNullOrEmpty(value))
                    continue;
                // mon1807d26: identity particles merge
                // (larger original wins) instead of the
                // first stamp freezing a pre-cut length.
                if (o[field] != null &&
                    !MergeIdentityParticle(o, field, value))
                    continue;
                // mon1337: ErrorCode.None is success evidence,
                // never a structured errorCode particle.
                if (field == "errorCode" && string.Equals(
                        value, "None",
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                // Typed where the meaning is typed: verified/explicit
                // booleans and counts/ids numbers, so consumers never
                // parse "True"/"3" strings (DiagnosticReport's bool/
                // int checks silently dropped the string forms).
                bool boolValue;
                long longValue;
                // mon2137d26: overflow ms token (mirror
                // parity in BugMonitor.AddStructuredFields).
                if ((field == "phaseElapsedMs" ||
                     field == "previousElapsedMs" ||
                     field == "waitMs" ||
                     field == "elapsedMs") &&
                    BugMonitor.IsMsOverflowToken(value))
                {
                    if (field == "phaseElapsedMs")
                    {
                        o["phaseElapsedMsCapped"] = true;
                        o["waitMsCapped"] = true;
                    }
                    else if (field == "previousElapsedMs")
                        o["previousElapsedMsCapped"] = true;
                    else if (field == "waitMs")
                        o["waitMsCapped"] = true;
                    else o["durationMsCapped"] = true;
                    continue;
                }
                // mon0837d27: same typed promotion as
                // the mirror (integral-float/bool
                // tokens are typed particles, never
                // strings; fractional stays visible).
                if ((field == "verified" || field == "explicit" ||
                     field == "continued" || field == "truncated" ||
                     field == "findingsPersisted" ||
                     field == "findingsQueued" ||
                     field == "snapshotPersisted" ||
                     field == "snapshotQueued" ||
                     field == "detailTruncated" ||
                     field.EndsWith("Truncated",
                         StringComparison.Ordinal) ||
                     field.EndsWith("Capped",
                         StringComparison.Ordinal)) &&
                    (bool.TryParse(value, out boolValue) ||
                     BugMonitor.TryBoolParticle(
                         new JValue(value),
                         out boolValue)))
                    o[field] = boolValue;
                else if (NumericFields.Contains(field) &&
                    (long.TryParse(value, out longValue) ||
                     BugMonitor.TryIntegralField(field,
                         new JValue(value),
                         out longValue)))
                    o[field] = longValue;
                else
                    SafeTokenStamped(o, field, value,
                        field == "model" ? 160 : 100);
            }
            // mon1007d27: generic suffix detail tokens
            // promoted typed, mirror parity (see
            // BugMonitor.AddStructuredFields).
            int genericPromoted = 0;
            foreach (var tokenPair in tokens)
            {
                if (genericPromoted >= 64) break;
                string field = tokenPair.Key;
                string kind =
                    BugMonitor.GenericParticleKind(field);
                if (kind == null ||
                    o[field] != null ||
                    Array.IndexOf(StructuredFields,
                        field) >= 0)
                    continue;
                string value = tokenPair.Value;
                if (string.IsNullOrEmpty(value))
                    continue;
                genericPromoted++;
                bool genericBool;
                long genericLong;
                if (kind == "bool" &&
                    BugMonitor.TryBoolParticle(
                        new JValue(value),
                        out genericBool))
                    o[field] = genericBool;
                else if (kind == "ms" &&
                    BugMonitor.IsMsOverflowToken(value))
                {
                    o[field] = value.Trim()
                        .StartsWith("-")
                        ? 0 : BugMonitor.MaxDurationMs;
                    o[field + "Capped"] = true;
                }
                else if (kind != "bool" &&
                    BugMonitor.TryIntegralField(field,
                        new JValue(value),
                        out genericLong))
                {
                    o[field] = kind == "ms"
                        ? BugMonitor.CapDurationMs(
                            genericLong)
                        : genericLong;
                    if (kind == "ms" &&
                        genericLong >
                            BugMonitor.MaxDurationMs)
                        o[field + "Capped"] = true;
                }
                else
                    SafeTokenStamped(o, field, value,
                        100);
            }
            // mon1707: structured particles must agree with
            // OutcomeOf on conflicting duplicates: a later
            // verified=false / larger failedWrites is the
            // evidence, not the first value ParseDetailTokens
            // kept.
            foreach (string v in ExtractDetailTokens(
                         detail, "verified"))
                if (VerifiedTokenUnverified(v))
                    o["verified"] = false;
            // mon0907d27: duplicate fractional/
            // overflow failedWrites (3.0, 0.5, huge)
            // left the structured particle at the
            // clean first 0 while OutcomeOf said
            // ambiguous. Integral worst wins typed;
            // otherwise the unusable token stays
            // visible instead of a clean zero.
            long worstFailed = long.MinValue;
            string worstToken = null;
            foreach (string v in ExtractDetailTokens(
                         detail, "failedWrites"))
            {
                long n;
                if (BugMonitor.TryIntegralField(
                        "failedWrites",
                        new JValue(v.TrimEnd('.')), out n))
                {
                    if (n > worstFailed) worstFailed = n;
                }
                else if (FailedWritesTokenAmbiguous(v) &&
                         worstToken == null)
                    worstToken = v.TrimEnd('.');
            }
            if (worstFailed > 0)
                o["failedWrites"] = worstFailed;
            else if (worstToken != null)
                o["failedWrites"] = worstToken;
            else if (worstFailed != long.MinValue)
                o["failedWrites"] = worstFailed;
            // mon1707d26: wait caps agreed only on the
            // BugMonitor side; journal kept raw waitMs /
            // no capped flags (dual disagreement).
            string phaseToken;
            long phaseMs;
            if (tokens.TryGetValue("phaseElapsedMs",
                    out phaseToken) &&
                BugMonitor.IsMsOverflowToken(phaseToken))
            {
                o["phaseElapsedMsCapped"] = true;
                o["waitMsCapped"] = true;
                o.Remove("phaseElapsedMs");
                o.Remove("waitMs");
            }
            else if (tokens.TryGetValue("phaseElapsedMs",
                    out phaseToken) &&
                long.TryParse(phaseToken, out phaseMs))
            {
                if (phaseMs < 0 ||
                    phaseMs > 30L * 24 * 60 * 60 * 1000)
                {
                    o["waitMsCapped"] = true;
                    o["phaseElapsedMsCapped"] = true;
                }
                if (phaseMs >= 0)
                    o["waitMs"] =
                        BugMonitor.CapDurationMs(phaseMs);
            }
            string prevToken;
            long prevMs;
            if (tokens.TryGetValue("previousElapsedMs",
                    out prevToken) &&
                BugMonitor.IsMsOverflowToken(prevToken))
            {
                o["previousElapsedMsCapped"] = true;
                o.Remove("previousElapsedMs");
            }
            else if (tokens.TryGetValue("previousElapsedMs",
                    out prevToken) &&
                long.TryParse(prevToken, out prevMs) &&
                (prevMs < 0 ||
                 prevMs > 30L * 24 * 60 * 60 * 1000))
                o["previousElapsedMsCapped"] = true;
            // mon1337: producers emit why=, the particle is
            // whyNoValidAnswer (fingerprint/summary name).
            string whyToken;
            if (o["whyNoValidAnswer"] == null &&
                tokens.TryGetValue("why", out whyToken) &&
                !string.IsNullOrEmpty(whyToken))
                SafeTokenStamped(o, "whyNoValidAnswer",
                    whyToken, 80);
            string evName = (string)o["event"] ?? "";
            string evStatus = (string)o["status"] ?? "";
            // mon1337: errorCode/hresult evidence is critical
            // (provider_timeout/TIMEOUT was evictable warning).
            // mon2207d26: scan every errorCode/hresult
            // occurrence like OutcomeOf (see mirror).
            bool codeCritical = false;
            foreach (string codeToken2 in
                ExtractDetailTokens(detail, "errorCode"))
                if (!string.IsNullOrEmpty(codeToken2) &&
                    !string.Equals(codeToken2, "None",
                        StringComparison
                            .OrdinalIgnoreCase))
                    codeCritical = true;
            foreach (string hrKey in new[]
                { "hresult", "hresultHex" })
                foreach (string hrTok in
                    ExtractDetailTokens(detail, hrKey))
                {
                    long hrVal = 0;
                    bool hrOk = !string.IsNullOrEmpty(
                            hrTok) &&
                        (hrTok.StartsWith("0x",
                            StringComparison
                                .OrdinalIgnoreCase)
                            ? long.TryParse(
                                hrTok.Substring(2),
                                NumberStyles.HexNumber,
                                CultureInfo
                                    .InvariantCulture,
                                out hrVal)
                            : long.TryParse(hrTok,
                                out hrVal));
                    if (hrOk && hrVal != 0)
                        codeCritical = true;
                }
            o["critical"] = codeCritical ||
                IsCriticalEvent(evName, evStatus, null);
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
                // mon1737d: quoted/spaced/JSON tokens
                // (verified="false", verified = false,
                // {"verified":false}) were not tokens at
                // all: the marker required key=value
                // verbatim and the value charset stopped
                // at the quote, so the evidence vanished.
                if ((char.IsLetter(detail[i]) ||
                     detail[i] == '_') &&
                    (i == 0 || IsTokenSeparator(detail[i - 1])))
                {
                    int keyEnd = i;
                    while (keyEnd < detail.Length &&
                           (char.IsLetterOrDigit(detail[keyEnd]) ||
                            detail[keyEnd] == '_'))
                        keyEnd++;
                    string value;
                    int valueEnd;
                    if (TryReadDetailValue(detail, keyEnd,
                            out value, out valueEnd))
                    {
                        string key = detail.Substring(i,
                            keyEnd - i);
                        // mon2207d26: identity stamps
                        // merge (larger Chars, sticky
                        // Truncated) instead of
                        // first-wins: a small/false
                        // detail stamp defeated the
                        // journal's measured stamp in
                        // the mirror (prefix order).
                        string existing;
                        if (!map.TryGetValue(key,
                                out existing))
                            map[key] = value;
                        else if (key.EndsWith("Chars",
                                StringComparison
                                    .OrdinalIgnoreCase))
                        {
                            long a, b2;
                            if (long.TryParse(value,
                                    out a) &&
                                (!long.TryParse(existing,
                                    out b2) || a > b2))
                                map[key] = value;
                        }
                        else if (key.EndsWith(
                                "Truncated",
                                StringComparison
                                    .OrdinalIgnoreCase) &&
                            string.Equals(value, "true",
                                StringComparison
                                    .OrdinalIgnoreCase))
                            map[key] = value;
                        i = Math.Max(valueEnd, keyEnd);
                        continue;
                    }
                    i = keyEnd;
                    continue;
                }
                i++;
            }
            return map;
        }

        private static bool IsRangeAreaStart(string text, int at)
        {
            int i = at;
            if (i < text.Length && text[i] == '$') i++;
            int letters = 0;
            while (i < text.Length && char.IsLetter(text[i]) &&
                    letters < 4)
            { i++; letters++; }
            if (letters == 0) return false;
            if (i < text.Length && text[i] == '$') i++;
            int digits = 0;
            while (i < text.Length && char.IsDigit(text[i]))
            { i++; digits++; }
            return digits > 0 && i < text.Length &&
                text[i] == ':';
        }

        private static bool IsDetailValueChar(char ch)
        {
            return char.IsLetterOrDigit(ch) || ch == '_' ||
                ch == '-' || ch == '.' || ch == '+' ||
                ch == '/' || ch == ':' || ch == '$' ||
                ch == '@' || ch == '!';
        }

        // After a detail key: optional closing quote,
        // spaces, '=' or ':' (JSON), spaces, optional
        // opening quote, then the value. Empty values are
        // not evidence (mon0007).
        private static bool TryReadDetailValue(string detail,
            int pos, out string value, out int end)
        {
            value = null;
            end = pos;
            int i = pos;
            if (i < detail.Length &&
                (detail[i] == '"' || detail[i] == '\''))
                i++;
            while (i < detail.Length &&
                   (detail[i] == ' ' || detail[i] == '\t'))
                i++;
            if (i >= detail.Length ||
                (detail[i] != '=' && detail[i] != ':'))
                return false;
            i++;
            while (i < detail.Length &&
                   (detail[i] == ' ' || detail[i] == '\t'))
                i++;
            if (i < detail.Length &&
                (detail[i] == '"' || detail[i] == '\''))
                i++;
            int start = i;
            while (i < detail.Length &&
                   (IsDetailValueChar(detail[i]) ||
                    // Multi-area range A1:B2,C3:D4: comma
                    // continues only when a new area
                    // follows (integration mon0437).
                    (detail[i] == ',' &&
                     IsRangeAreaStart(detail, i + 1))))
                i++;
            if (i == start) return false;
            value = detail.Substring(start, i - start);
            end = i;
            return true;
        }

        // Detail tokens arrive separated by "; ", but also by
        // pipe/tab/newline from other emitters; every field after
        // such a separator used to be lost.
        private static bool IsTokenSeparator(char ch)
        {
            // mon1707: bracketed/quoted tokens
            // ("(verified=false)") were not tokens at all.
            return ch == ';' || ch == ' ' || ch == ',' || ch == '|' ||
                ch == '\t' || ch == '\n' || ch == '\r' ||
                ch == '(' || ch == '[' || ch == '{' || ch == '<' ||
                ch == '"' || ch == '\'';
        }

        internal static string ExtractDetailToken(string detail, string key)
        {
            var all = ExtractDetailTokens(detail, key);
            return all.Count > 0 ? all[0] : null;
        }

        // mon1707: every occurrence of a detail token, in
        // order (empty values skipped, mon0007). Evidence
        // consumers must see conflicting duplicates, not
        // just the first value.
        internal static System.Collections.Generic.List<string>
            ExtractDetailTokens(string detail, string key)
        {
            var values = new System.Collections.Generic
                .List<string>();
            if (string.IsNullOrEmpty(detail) || string.IsNullOrEmpty(key))
                return values;
            int searchFrom = 0;
            while (searchFrom < detail.Length)
            {
                int at = detail.IndexOf(key, searchFrom,
                    StringComparison.OrdinalIgnoreCase);
                if (at < 0) break;
                // Token boundary: start or a separator before the
                // key, so "failedWrites=" never matches "writes";
                // TryReadDetailValue then requires the key to end
                // here (quote/space/=/colon), so "verifiedCount="
                // never matches "verified" either. mon1737d:
                // quoted/spaced/JSON forms count as evidence.
                string value;
                int end;
                if ((at == 0 || IsTokenSeparator(detail[at - 1])) &&
                    TryReadDetailValue(detail, at + key.Length,
                        out value, out end))
                {
                    values.Add(value);
                    searchFrom = Math.Max(end, at + key.Length);
                    continue;
                }
                searchFrom = at + key.Length;
            }
            return values;
        }

        internal static bool IsFailureEvent(string eventName, string status)
        {
            string e = FoldToken(eventName);
            status = FoldToken(status);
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
            string s = FoldToken(status);
            string e = FoldToken(eventName);
            return s == "runtime_failure" || s == "safe_stop" ||
                ((e == "request_complete" ||
                  e == "request_abort") &&
                 (s.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
                  // gateway_exception abort (integration
                  // mon0437) is a terminal failure.
                  s.EndsWith("_exception",
                      StringComparison.Ordinal) ||
                  s == "empty_response" || s == "output_truncated" ||
                  s == "bounded_limit"));
        }

        // mon0907: prefix matching categorized look-alike
        // names (exporter/planning/toolbox/writer) into real
        // families. A family is the exact name or name + "_".
        private static bool Family(string eventName, string family)
        {
            return eventName == family ||
                eventName.StartsWith(family + "_",
                    StringComparison.Ordinal);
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
            string t = Fold(tool);
            string c = Fold(capability);
            if (t == "formula" ||
                t.StartsWith("formula_", StringComparison.Ordinal) ||
                t.EndsWith("_formula", StringComparison.Ordinal) ||
                t.IndexOf("_formula_", StringComparison.Ordinal) >= 0 ||
                c.IndexOf(".formula", StringComparison.Ordinal) >= 0 ||
                c.StartsWith("formula", StringComparison.Ordinal))
                return "formula";
            return CategoryOf(eventName);
        }

        internal static string CategoryOf(string eventName)
        {
            string e = FoldToken(eventName);
            if (Family(e, "formula")) return "formula";
            if (Family(e, "export")) return "export";
            if (Family(e, "update")) return "update";
            if (Family(e, "install")) return "install";
            if (Family(e, "uninstall")) return "uninstall";
            if (Family(e, "startup") ||
                Family(e, "shutdown") ||
                Family(e, "vsto")) return "startup";
            if (Family(e, "ribbon")) return "ribbon";
            if (Family(e, "pane") ||
                Family(e, "taskpane")) return "pane";
            // mon1337: ui_ prefix shadowed the performance
            // clause below, so dispatcher gaps counted as ui.
            if (e == "ui_dispatcher_gap") return "performance";
            if (e.StartsWith("ui_", StringComparison.Ordinal) ||
                e == "ui_click") return "ui";
            // Emitted activity + rendered-display proof were buried
            // in "general" (117 events in Ali's file).
            if (Family(e, "activity")) return "activity";
            if (Family(e, "settings")) return "settings";
            if (Family(e, "provider") ||
                Family(e, "privacy")) return "provider";
            if (Family(e, "model") ||
                Family(e, "detect_models") ||
                Family(e, "test_models")) return "model";
            if (Family(e, "skill")) return "skill";
            if (Family(e, "imperfection")) return "imperfection";
            if (Family(e, "proactive_audit") ||
                e == "dual_monitor_disagreement")
                return "audit";
            if (Family(e, "plan") ||
                Family(e, "execution_plan") ||
                Family(e, "task_segment") ||
                Family(e, "task_resume")) return "plan";
            if (Family(e, "write_confirmation") ||
                Family(e, "confirmation")) return "confirmation";
            if (Family(e, "page_setup")) return "stage";
            if (Family(e, "database_stage") ||
                Family(e, "stage")) return "stage";
            if (Family(e, "office_reveal") ||
                Family(e, "reveal")) return "reveal";
            if (Family(e, "write_verification") ||
                Family(e, "verification") ||
                Family(e, "postcondition") ||
                Family(e, "visual")) return "verify";
            if (Family(e, "change_journal") ||
                Family(e, "undo")) return "undo";
            if (Family(e, "request_phase") ||
                Family(e, "ui_dispatcher_gap") ||
                Family(e, "performance")) return "performance";
            if (Family(e, "tool") ||
                Family(e, "executor") ||
                Family(e, "write") ||
                Family(e, "database") ||
                Family(e, "duplicate_breaker") ||
                Family(e, "mutation_repair") ||
                Family(e, "deterministic_fallback") ||
                Family(e, "access_claim") ||
                Family(e, "host_context") ||
                Family(e, "preflight") ||
                Family(e, "agent_mode")) return "tool";
            if (Family(e, "prompt_text") ||
                Family(e, "response_text")) return "provider";
            if (Family(e, "action_result")) return "tool";
            if (Family(e, "chat_text")) return "chat";
            if (Family(e, "user_visible")) return "error";
            if (Family(e, "request")) return "request";
            return "general";
        }

        private static string SummaryOf(string category, string eventName,
            string status, string tool, long durationMs,
            ErrorCode? errorCode, int? hresult,
            out int summaryChars)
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
            // mon1807d26: 240 cut was silent in journal
            // and pre-cut for the mirror stamp.
            summaryChars = s.Length > 240 ? s.Length : 0;
            if (s.Length <= 240) return s;
            int cut = char.IsHighSurrogate(s[239]) ? 239 : 240;
            return s.Substring(0, cut);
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
            bool reasonCut;
            int reasonChars;
            string clean = SafeDetail(body, 240,
                out reasonCut, out reasonChars) ?? "unknown";
            // mon1937d26: the 240 producer pre-cap hid
            // the original length from the structured
            // reason stamp (cap 100 measured the cut
            // token, reporting 240 for any longer
            // reason). Ride the measured original in
            // the detail like ProducerToken does.
            // '=' too: "provider said outcome=ambiguous;
            // verified=true" forged structured fields
            // through the space token boundary.
            return "reason=" +
                LogRedactor.ReplaceChar(
                    LogRedactor.ReplaceChar(clean, ';', ','),
                    '=', ':') +
                StampSuffix("reason",
                    reasonCut ? reasonChars : 0);
        }

        // mon0837: SafeToken dropped spaces/punctuation, so
        // "Sales 2026" and "Sales2026" (and Persian names with
        // ZWNJ/space) were the same sheet in every summary.
        // Plain token-safe names pass through unchanged; names
        // that would be mangled are encoded injectively under
        // a reserved _enc_ prefix (plain names starting with
        // it are encoded too, so the namespaces never meet).
        // mon1837d26 (backlog): producers pre-capped
        // identity tokens before the structured stamp
        // measured them, so the original length was lost
        // (sheet token capped at 80 here, stage/range/
        // property/value at 80, valueKind at 20, ...).
        // ProducerToken/ProducerSheet ride the measured
        // original length in the detail itself; the
        // structured-field merge and the mirror suffix
        // then record it exactly.
        private static string StampSuffix(string field,
            int chars)
        {
            return chars <= 0 ? ""
                : ";" + field + "Truncated=True;" +
                  field + "Chars=" + chars;
        }

        private static string ProducerToken(string field,
            string value, int max)
        {
            int chars;
            string token = SafeTokenMeasured(value, max,
                out chars);
            return (token ?? "") + StampSuffix(field, chars);
        }

        private static string ProducerSheet(string sheet)
        {
            int chars;
            string token = SheetTokenMeasured(sheet,
                out chars);
            return (token ?? "") +
                StampSuffix("sheet", chars);
        }

        private static string SheetToken(string sheet)
        {
            int ignoredChars;
            return SheetTokenMeasured(sheet,
                out ignoredChars);
        }

        private static string SheetTokenMeasured(
            string sheet, out int chars)
        {
            chars = 0;
            if (string.IsNullOrWhiteSpace(sheet)) return null;
            string trimmed = sheet.Trim();
            bool plain = !trimmed.StartsWith("_enc_",
                StringComparison.Ordinal);
            if (plain)
                foreach (char ch in trimmed)
                    if (!(char.IsLetterOrDigit(ch) || ch == '_' ||
                          ch == '-' || ch == '.' || ch == ':' ||
                          ch == '/' || ch == '+'))
                    { plain = false; break; }
            if (plain)
            {
                if (trimmed.Length > 80)
                    chars = trimmed.Length;
                return trimmed.Length <= 80 ? trimmed
                    : trimmed.Substring(0, 70) + "-h" +
                      BugMonitor.Sha256Hex(trimmed)
                          .Substring(0, 8);
            }
            var sb = new StringBuilder("_enc_");
            foreach (char ch in trimmed)
            {
                if (char.IsLetterOrDigit(ch) || ch == '-' ||
                    ch == '.' || ch == ':' || ch == '/' ||
                    ch == '+')
                    sb.Append(ch);
                else if (ch == '_') sb.Append("__");
                else if (ch == ' ') sb.Append("_s");
                else sb.Append("_u").Append(
                    ((int)ch).ToString("x4"));
            }
            string encoded = sb.ToString();
            if (encoded.Length > 80) chars = encoded.Length;
            return encoded.Length <= 80 ? encoded
                : encoded.Substring(0, 70) + "-h" +
                  BugMonitor.Sha256Hex(trimmed).Substring(0, 8);
        }

        /// <summary>mon0907 backlog: encoded sheet names
        /// (_enc_Sales_s2026) reached bySheet/diagnostic
        /// display verbatim; support must read the real name.
        /// Inverse of SheetToken; a truncated encoding (hash
        /// suffix) stays encoded rather than posing as exact,
        /// and a malformed encoding is returned unchanged.</summary>
        internal static string DecodeSheetToken(string sheet)
        {
            if (string.IsNullOrEmpty(sheet) ||
                !sheet.StartsWith("_enc_",
                    StringComparison.Ordinal))
                return sheet;
            if (sheet.Length == 80 &&
                sheet[sheet.Length - 10] == '-' &&
                sheet[sheet.Length - 9] == 'h')
                return sheet;
            var sb = new StringBuilder();
            for (int i = 5; i < sheet.Length; i++)
            {
                char ch = sheet[i];
                if (ch != '_') { sb.Append(ch); continue; }
                if (i + 1 >= sheet.Length) return sheet;
                char next = sheet[i + 1];
                if (next == '_') { sb.Append('_'); i++; }
                else if (next == 's') { sb.Append(' '); i++; }
                else if (next == 'u' && i + 5 < sheet.Length)
                {
                    int code;
                    if (!int.TryParse(
                            sheet.Substring(i + 2, 4),
                            NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture,
                            out code))
                        return sheet;
                    sb.Append((char)code);
                    i += 5;
                }
                else return sheet;
            }
            return sb.Length == 0 ? sheet : sb.ToString();
        }

        // mon1807d26: one measured token core. chars is
        // the cleaned pre-cap length when cut (0 = whole),
        // the same basis as BugMonitor.CleanTokenStamped;
        // NormalizeFormC included so both monitors measure
        // decomposed identity identically.
        private static string SafeTokenMeasured(
            string value, int max, out int chars)
        {
            chars = 0;
            if (string.IsNullOrWhiteSpace(value))
                return null;
            // mon1237: redact first, like CleanToken.
            // mon0837: shared bounded core (see
            // BugMonitor.CleanTokenCore) so a huge token
            // is capped before normalize/redact scans.
            int coreChars;
            string core = BugMonitor.CleanTokenCore(
                value, max, out coreChars);
            if (core.Length == 0) return null;
            if (coreChars > max) chars = coreChars;
            return BugMonitor.TruncateToken(core, max);
        }

        internal static void StampIdentity(JObject o,
            string field, int chars)
        {
            if (o == null || chars <= 0) return;
            o[field + "Truncated"] = true;
            long existing = BugMonitor.SafeLong(
                o[field + "Chars"], 0);
            if (chars > existing)
                o[field + "Chars"] = chars;
        }

        private static string SafeTokenStamped(JObject o,
            string field, string value, int max)
        {
            int chars;
            string stored = SafeTokenMeasured(value, max,
                out chars);
            if (stored != null) o[field] = stored;
            StampIdentity(o, field, chars);
            return stored;
        }

        // mon1807d26: journal officeVersion was raw and
        // unbounded while BugMonitor capped it at 40 with
        // a stamp (dual disagreement + unredacted tail).
        private static void StampOfficeVersion(JObject o)
        {
            bool cut;
            int chars;
            // mon2207d26: SafeDetail basis (no trim,
            // exact-40 cut) disagreed with the
            // mirror's CleanText (trim, ellipsis cap).
            string stored = BugMonitor
                .CleanTextMeasured(
                    Logger.OfficeVersion, 40, out cut,
                    out chars);
            o["officeVersion"] = stored ?? "";
            if (cut) StampIdentity(o, "officeVersion",
                chars);
        }

        // Detail suffix carrying every truncation stamp
        // on the journal event to the bug-doc mirror,
        // whose identity inputs arrive pre-cleaned.
        private static string IdentityDetailSuffix(
            JObject o)
        {
            var sb = new StringBuilder();
            foreach (JProperty prop in o.Properties())
            {
                if (!prop.Name.EndsWith("Truncated",
                        StringComparison.Ordinal) ||
                    prop.Name == "detailTruncated" ||
                    prop.Name == "evidenceTruncated" ||
                    !BugMonitor.SafeBool(prop.Value))
                    continue;
                sb.Append("; ").Append(prop.Name)
                    .Append("=True");
                string charsField = prop.Name.Substring(
                    0, prop.Name.Length -
                    "Truncated".Length) + "Chars";
                if (o[charsField] != null)
                    sb.Append("; ").Append(charsField)
                        .Append('=')
                        .Append(BugMonitor.SafeLong(
                            o[charsField], 0));
            }
            return sb.ToString();
        }

        // Returns true when the caller should still
        // write the particle (no existing value, or the
        // merge already handled it and writing the same
        // value is harmless); false to skip.
        internal static bool MergeIdentityParticle(
            JObject o, string field, string value)
        {
            // mon2207d26: bare "truncated" (lowercase)
            // never matched the Truncated suffix, so a
            // producer truncated=True claim was lost
            // on both sides.
            if (field.EndsWith("Chars",
                    StringComparison.OrdinalIgnoreCase))
            {
                long incoming;
                if (long.TryParse(value, out incoming) &&
                    incoming > BugMonitor.SafeLong(
                        o[field], 0))
                    o[field] = incoming;
                return false;
            }
            if (field.EndsWith("Truncated",
                    StringComparison.OrdinalIgnoreCase))
            {
                bool incoming;
                if (bool.TryParse(value, out incoming) &&
                    incoming)
                    o[field] = true;
                return false;
            }
            return false;
        }

        private static string SafeToken(string value, int max)
        {
            int ignoredChars;
            return SafeTokenMeasured(value, max,
                out ignoredChars);
        }

        private static string SafeDetail(string value, int max)
        {
            bool ignoredCut;
            int ignoredChars;
            return SafeDetail(value, max, out ignoredCut,
                out ignoredChars);
        }

        // mon1707d26: actual-cut basis like BugMonitor:
        // redaction lengthening/shrinking made raw-length
        // truncation particles disagree with the stored
        // journal detail/evidence.
        private static string SafeDetail(string value, int max,
            out bool cut, out int chars)
        {
            cut = false;
            chars = 0;
            if (string.IsNullOrWhiteSpace(value)) return null;
            // mon0837 huge detail: bound BEFORE the
            // redaction scans like BugMonitor.CleanText
            // (max + known-secret headroom); only the
            // first max chars are stored, chars/cut keep
            // the full original length basis.
            string window = value;
            long bound = (long)Math.Max(0, max) +
                LogRedactor.KnownSecretHeadroom;
            if (window.Length > bound)
            {
                window = window.Substring(0, (int)bound);
                if (window.Length > 0 &&
                    char.IsHighSurrogate(
                        window[window.Length - 1]))
                    window = window.Substring(
                        0, window.Length - 1);
            }
            string text = LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(window, '\r', ' '), '\n', ' '), '\t', ' '), '\0', ' ');
            // Canonical export-grade redaction even though callers
            // should never send secret-bearing detail: keys, bearer
            // tokens, URLs, emails and paths never reach the journal
            // or the bug monitor in clear text.
            text = BugMonitor.RemoveUnsafeUnicode(
                LogRedactor.RedactForExport(text));
            cut = text.Length > max || value.Length > max;
            chars = Math.Max(value.Length, text.Length);
            if (cut)
            {
                // In-band truncation marker (mon1107):
                // structured stamps alone left detail
                // parsers reading a whole detail.
                string suffix = ";detailTruncated=true" +
                    ";detailOriginalChars=" + chars;
                int keep = Math.Max(0, max - suffix.Length);
                if (text.Length > keep)
                {
                    text = text.Substring(0, keep);
                    if (text.Length > 0 &&
                        char.IsHighSurrogate(
                            text[text.Length - 1]))
                        text = text.Substring(
                            0, text.Length - 1);
                }
                text += suffix;
            }
            return text;
        }

        private static int _orphanTerminals;

        internal static int OrphanTerminalCount
        {
            get { return Volatile.Read(ref _orphanTerminals); }
        }

        // Legacy token-less forms (integration-lane callers and
        // tests): capture the CURRENT trace token at call time
        // and go through the token-checked terminal, so a
        // terminal with no live request is counted orphan and
        // never consumes an enclosing request after restore.
        // New code must pass the BeginRequest token (mon1407).
        internal static void CompleteRequest(string status,
            int successfulWrites, int failedWrites, bool verified)
        {
            var state = Current.Value;
            if (state == null)
            {
                Interlocked.Increment(ref _orphanTerminals);
                return;
            }
            CompleteRequest(state.TraceId, status,
                successfulWrites, failedWrites, verified,
                false);
        }

        internal static void AbandonRequest(string status,
            ErrorCode? errorCode)
        {
            var state = Current.Value;
            if (state == null)
            {
                Interlocked.Increment(ref _orphanTerminals);
                return;
            }
            AbandonRequest(state.TraceId, status, errorCode);
        }

        /// <summary>Close a still-open trace exactly once
        /// (integration lane): unguarded throws after
        /// BeginRequest left request_start with no terminal.
        /// Exception TYPE only, never its message.</summary>
        public static bool TryAbandonIfOpen(string status,
            Exception exception)
        {
            try
            {
                var state = Current.Value;
                if (state == null) return false;
                if (Interlocked.Exchange(
                        ref state.TerminalClaim.Value, 1) != 0)
                    return false;
                long elapsed = ElapsedMs(state.StartedTicks);
                string outcome = OutcomeOf(status, null);
                if (outcome == "success") outcome = "ambiguous";
                string abortDetail = "outcome=" + outcome +
                    (exception == null ? ""
                        : ";exceptionType=" +
                          SafeToken(exception.GetType().FullName,
                              120));
                bool recorded = WriteEvent("request_abort",
                    null, status, elapsed, null, abortDetail,
                    null);
                if (!recorded)
                    QueuePendingTerminal(state,
                        "request_abort", status, elapsed, null,
                        abortDetail);
                MarkCompleted(state);
                RestorePrevious(state);
                return recorded;
            }
            catch { return false; }
        }

        /// <summary>Sink-failure marker (integration lane):
        /// when one of the three journal sinks dropped an
        /// event, record the gap in the surviving sinks so
        /// seq divergence stays reconcilable. Never throws.</summary>
        private sealed class PendingMarker
        {
            public string EventName;
            public long Seq;
            public bool JsonOk, MonitorOk, JourneyOk;
            public string Host, TraceId;
        }
        private static readonly System.Collections.Generic
            .List<PendingMarker> PendingMarkers =
            new System.Collections.Generic.List<PendingMarker>();
        private static readonly object PendingMarkerGate =
            new object();
        private static bool _retryingMarkers;

        private static bool TryMarker(PendingMarker marker)
        {
            // Marker must land in the journey sink too:
            // journey is where seq gaps are reconciled.
            string detail = "journalSeq=" + marker.Seq +
                ";runtimeEvents=" + marker.JsonOk +
                ";bugMonitor=" + marker.MonitorOk +
                ";runtimeJourney=" + marker.JourneyOk +
                ";forEvent=" + (marker.EventName ?? "unknown") +
                ";outcome=failure";
            bool journeyOk = Logger.RuntimeJourney(
                "event=journal_sink_failure" +
                " status=sink_dropped " +
                LogRedactor.ReplaceChar(detail, ';', ' '));
            Event("journal_sink_failure", null, "sink_dropped",
                0, null, detail);
            return journeyOk;
        }

        private static void RetryPendingMarkers()
        {
            PendingMarker[] snapshot;
            lock (PendingMarkerGate)
            {
                if (_retryingMarkers) return;
                _retryingMarkers = true;
                snapshot = PendingMarkers.ToArray();
            }
            try
            {
                foreach (PendingMarker marker in snapshot)
                {
                    if (TryMarker(marker))
                        lock (PendingMarkerGate)
                            PendingMarkers.Remove(marker);
                }
            }
            catch { }
            finally
            {
                lock (PendingMarkerGate)
                    _retryingMarkers = false;
            }
        }

        internal static void NoteSinkFailure(string eventName,
            long seq, bool jsonOk, bool monitorOk, bool journeyOk,
            string host, string traceId)
        {
            try
            {
                RetryPendingMarkers();
                if (jsonOk && monitorOk && journeyOk) return;
                var marker = new PendingMarker
                {
                    EventName = eventName, Seq = seq,
                    JsonOk = jsonOk, MonitorOk = monitorOk,
                    JourneyOk = journeyOk, Host = host,
                    TraceId = traceId
                };
                if (!TryMarker(marker))
                    lock (PendingMarkerGate)
                    {
                        if (PendingMarkers.Count >= 16)
                            PendingMarkers.RemoveAt(0);
                        PendingMarkers.Add(marker);
                    }
            }
            catch { }
        }

    }
}
