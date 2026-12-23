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
        }

        private static readonly int ProcessId = GetProcessId();
        private static int GetProcessId() { try { using(var process=Process.GetCurrentProcess()) return process.Id; } catch { return 0; } }

        private static readonly AsyncLocal<TraceState> Current = new AsyncLocal<TraceState>();
        // Terminal UI particles (request_phase/activity incomplete)
        // fire just after CompleteRequest cleared the trace and were
        // recorded no-trace in Ali's file. Carry the last completed
        // trace briefly for those, then expire.
        private static TraceState _lastCompleted;
        private static long _lastCompletedTicks;
        private static long _sequence;

        public static string CurrentTraceId
        {
            get { return Current.Value != null ? Current.Value.TraceId : "no-trace"; }
        }

        public static void BeginRequest(string host, bool mutationRequested, int userChars, int historyTurns, bool hasImages)
        {
            var state = new TraceState
            {
                TraceId = NewTraceId(),
                Host = SafeToken(host, 40),
                MutationRequested = mutationRequested,
                StartedTicks = Stopwatch.GetTimestamp()
            };
            Current.Value = state;
            BugMonitor.CurrentTraceId = state.TraceId;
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
                Current.Value = new TraceState { TraceId = SafeToken(traceId, 80) };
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
            state.Provider = SafeToken(providerId, 80);
            state.Model = SafeToken(modelId, 160);
            Event("provider_selected", null, "selected", null, null, null);
        }

        public static void CompleteRequest(string status, int successfulWrites, int failedWrites, bool verified)
        {
            var state = Current.Value;
            long elapsed = state != null ? ElapsedMs(state.StartedTicks) : 0;
            // Ambiguous is not success: a "success" status whose writes
            // were never verified (or that also had failed writes) must
            // not be counted as a verified success by any summary.
            string outcome = OutcomeOf(status, null);
            if (outcome == "success" && state != null &&
                state.MutationRequested && successfulWrites == 0)
                outcome = "failure";
            else if (outcome == "success" && (!verified || failedWrites > 0))
                outcome = "ambiguous";
            else if (outcome == "other" && verified && failedWrites == 0)
                outcome = "success";
            Event("request_complete", null, SafeToken(status, 40), elapsed, null,
                "successfulWrites=" + Math.Max(0, successfulWrites) +
                "; failedWrites=" + Math.Max(0, failedWrites) +
                "; verified=" + verified +
                "; outcome=" + outcome);
            _lastCompleted = state;
            _lastCompletedTicks = Stopwatch.GetTimestamp();
            Current.Value = null;
            BugMonitor.CurrentTraceId = null;
        }

        public static void AbandonRequest(string status, ErrorCode? errorCode)
        {
            var state = Current.Value;
            long elapsed = state != null ? ElapsedMs(state.StartedTicks) : 0;
            Event("request_abort", null, SafeToken(status, 40), elapsed, errorCode,
                "outcome=" + OutcomeOf(status, null));
            Current.Value = null;
            BugMonitor.CurrentTraceId = null;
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
                    return;
                }
                _lastUiAction = key;
                _lastUiTicks = now;
                suppressed = _suppressedUiRepeats;
                _suppressedUiRepeats = 0;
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
            try
            {
                // Same 30s carry-over expiry as WriteEvent: rich
                // text long after a request must not be attributed
                // to that request's trace/provider/model forever.
                var state = Current.Value ??
                    (_lastCompleted != null &&
                     ElapsedMs(_lastCompletedTicks) < 30000
                        ? _lastCompleted : null);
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
                string recorded = redacted.Length > maxChars
                    ? redacted.Substring(0, maxChars) : redacted;
                if (recorded.Length > 0 &&
                    char.IsHighSurrogate(recorded[recorded.Length - 1]))
                    recorded = recorded.Substring(0,
                        recorded.Length - 1);
                long seq = Interlocked.Increment(ref _sequence);
                DateTime utc = BugMonitor.MonotonicUtcNow();
                var o = new JObject
                {
                    ["seq"] = seq,
                    ["sessionId"] = BugMonitor.CurrentSessionId,
                    ["tsUtc"] = BugMonitor.FormatUtc(utc),
                    ["tsLocal"] = BugMonitor.FormatLocal(utc),
                    ["traceId"] = traceId,
                    ["category"] = CategoryOf(eventName),
                    ["event"] = eventName,
                    ["operation"] = eventName,
                    ["status"] = status,
                    ["summary"] = eventName + " " + status +
                        " chars=" + text.Length +
                        (truncated ? " truncated" : ""),
                    ["durationMs"] = 0,
                    ["officeVersion"] = Logger.OfficeVersion ?? "",
                    ["originalChars"] = text.Length,
                    ["recordedChars"] = recorded.Length,
                    ["truncated"] = truncated,
                    [textField] = recorded
                };
                if (!string.IsNullOrEmpty(host)) o["host"] = host;
                if (!string.IsNullOrEmpty(provider)) o["provider"] = provider;
                if (!string.IsNullOrEmpty(model)) o["model"] = model;
                string richOutcome = eventName == "user_visible_outcome"
                    ? (status == "error" ? "failure"
                        : status == "deterministic_build" ? "success"
                        : "ambiguous")
                    : OutcomeOf(status, detail);
                o["outcome"] = richOutcome;
                AddStructuredFields(o, null, detail);
                string safeDetail = SafeDetail(detail, 900);
                if (!string.IsNullOrEmpty(safeDetail)) o["detail"] = safeDetail;
                if (!string.IsNullOrEmpty(why)) o["whyNoValidAnswer"] = why;
                if (!string.IsNullOrEmpty(evidence))
                    o["evidence"] = SafeDetail(evidence, 900);
                Logger.RuntimeEventJson(o.ToString(Formatting.None));
                BugMonitor.RecordRich(
                    eventName == "user_visible_outcome"
                        ? (status == "error" ? "error"
                            : status == "deterministic_build" ? "info"
                            : "warning")
                        : "info",
                    CategoryOf(eventName), eventName, status,
                    eventName + " " + status + " chars=" + text.Length,
                    "status=" + status +
                    (string.IsNullOrEmpty(provider) ? "" : "; provider=" + provider) +
                    (string.IsNullOrEmpty(model) ? "" : "; model=" + model) +
                    (string.IsNullOrEmpty(why) ? "" : "; why=" + why) +
                    "; chars=" + text.Length +
                    "; truncated=" + truncated +
                    "; outcome=" + richOutcome +
                    (string.IsNullOrEmpty(safeDetail) ? "" : "; " + safeDetail),
                    host, Logger.OfficeVersion, traceId,
                    textField, recorded, text.Length, truncated,
                    provider, model, why, evidence);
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

        private static void WriteEvent(string eventName, string toolName, string status, long? elapsedMs,
            ErrorCode? errorCode, string detail, int? hresult)
        {
            try
            {
                var state = Current.Value;
                if (state == null && _lastCompleted != null &&
                    (eventName == "request_phase" ||
                     eventName == "activity" ||
                     eventName == "activity_display" ||
                     eventName == "user_visible_outcome") &&
                    ElapsedMs(_lastCompletedTicks) < 30000)
                    state = _lastCompleted;
                string traceId = state != null ? state.TraceId : "no-trace";
                string provider = state != null ? state.Provider : null;
                string model = state != null ? state.Model : null;
                string host = state != null ? state.Host : null;

                string safeEvent = SafeToken(eventName, 80);
                string safeTool = SafeToken(toolName, 100);
                string safeStatus = SafeToken(status, 80);
                string safeDetail = SafeDetail(detail, 900);
                string capability = ExtractDetailToken(detail, "capability");
                string category = CategoryOf(safeEvent, safeTool, capability);
                string outcome = OutcomeOf(safeStatus, detail);
                long durationMs = elapsedMs.HasValue
                    ? Math.Max(0, elapsedMs.Value) : 0;
                string summary = SummaryOf(category, safeEvent, safeStatus,
                    safeTool, durationMs, errorCode, hresult);
                long seq = Interlocked.Increment(ref _sequence);
                DateTime utc = BugMonitor.MonotonicUtcNow();

                var o = new JObject
                {
                    ["seq"] = seq,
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
                AddStructuredFields(o, safeTool, detail);
                if (elapsedMs.HasValue) o["elapsedMs"] = durationMs;
                if (errorCode.HasValue) o["errorCode"] = errorCode.Value.ToString();
                if (hresult.HasValue) o["hresult"] = hresult.Value;
                if (!string.IsNullOrEmpty(safeDetail)) o["detail"] = safeDetail;

                Logger.RuntimeEventJson(o.ToString(Formatting.None));

                // Bug-monitor flight recorder: every provider/tool stage is
                // a breadcrumb; failures are also persisted to
                // omnix-bugs.json with category + trace correlation.
                bool failure = hresult.HasValue || errorCode.HasValue ||
                    IsFailureStatus(safeStatus) ||
                    IsFailureEvent(safeEvent, safeStatus);
                string severity = IsTerminalFailure(safeEvent, safeStatus)
                    ? "error" : failure || outcome == "ambiguous" ||
                        safeEvent == "imperfection"
                        ? "warning" : "info";
                BugMonitor.RecordStructured(severity,
                    category, safeEvent, safeStatus, summary,
                    "status=" + (safeStatus ?? "") +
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
                Logger.RuntimeJourney(line.ToString());
            }
            catch
            {
                // Journal failures must never interrupt Office or provider execution.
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
                s.IndexOf("error_free", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("no_error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("nonempty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("failover", StringComparison.Ordinal) >= 0 ||
                s.EndsWith("_recovered", StringComparison.Ordinal))
                return false;
            // Ali file: runtime_failure, finish_length,
            // text_without_write, not_eligible, length, partial,
            // bounded_limit, safe_stop all recorded info, so
            // failureCount=10 undercounted the real failures.
            return s.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("error", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("incomplete", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("truncat", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("empty", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("malformed", StringComparison.Ordinal) >= 0 ||
                s.IndexOf("refusal", StringComparison.Ordinal) >= 0 ||
                s == "exception" || s == "blocked" || s == "reject" ||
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
                s.StartsWith("auto_loaded", StringComparison.Ordinal);
        }

        /// <summary>Canonical outcome: success|failure|ambiguous|other.
        /// Ambiguous wins over a success-shaped status whenever the
        /// detail says unverified / failed writes / outcome=ambiguous.</summary>
        internal static string OutcomeOf(string status, string detail)
        {
            string s = (status ?? "").ToLowerInvariant();
            string d = (detail ?? "").ToLowerInvariant();
            if (IsAmbiguousStatus(s) ||
                d.IndexOf("outcome=ambiguous", StringComparison.Ordinal) >= 0)
                return "ambiguous";
            // Explicit outcome token wins over status shape:
            // CompleteRequest failure was lost when status was
            // request_complete (not a failure-shaped status).
            if (d.IndexOf("outcome=failure", StringComparison.Ordinal) >= 0)
                return "failure";
            if (s == "deterministic_build") return "success";
            if (d.IndexOf("outcome=success", StringComparison.Ordinal) >= 0 &&
                !IsFailureStatus(s))
                return "success";
            if (s == "observed") return "other"; // imperfection
            if (IsFailureStatus(s)) return "failure";
            if (IsSuccessStatus(s))
            {
                if (d.IndexOf("verified=false", StringComparison.Ordinal) >= 0)
                    return "ambiguous";
                string failed = ExtractDetailToken(detail, "failedWrites");
                int failedCount;
                if (failed != null &&
                    int.TryParse(failed, out failedCount) && failedCount > 0)
                    return "ambiguous";
                return "success";
            }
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
            "stepMs", "totalMs", "click", "suppressedRepeats"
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
                "stepMs", "totalMs", "click", "suppressedRepeats"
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
            string evName = (string)o["event"] ?? "";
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
                        detail[valueEnd] == '!'))
                    valueEnd++;
                if (keyStart < eq && valueEnd > eq + 1 &&
                    (keyStart == 0 || detail[keyStart - 1] == ';' ||
                     detail[keyStart - 1] == ' ' ||
                     detail[keyStart - 1] == ','))
                {
                    string key = detail.Substring(keyStart,
                        eq - keyStart);
                    if (!map.ContainsKey(key))
                        map[key] = detail.Substring(eq + 1,
                            valueEnd - eq - 1);
                }
                i = Math.Max(valueEnd, eq + 1);
            }
            return map;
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
                    detail[at - 1] == ' ' || detail[at - 1] == ',')
                {
                    int start = at + marker.Length, end = start;
                    while (end < detail.Length &&
                           (char.IsLetterOrDigit(detail[end]) ||
                            detail[end] == '_' || detail[end] == '-' ||
                            detail[end] == '.' || detail[end] == '+' ||
                            detail[end] == '/' || detail[end] == ':' ||
                            detail[end] == '$' || detail[end] == '!'))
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
            string e = eventName ?? "";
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
            string s = status ?? "";
            return s == "runtime_failure" || s == "safe_stop" ||
                ((eventName == "request_complete" ||
                  eventName == "request_abort") &&
                 (s.IndexOf("fail", StringComparison.Ordinal) >= 0 ||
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
            string e = eventName ?? "";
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
            return "reason=" + LogRedactor.ReplaceChar(clean, ';', ',');
        }

        private static string SafeToken(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var sb = new StringBuilder();
            foreach (char ch in value.Trim())
            {
                if (sb.Length >= max) break;
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.' || ch == ':' || ch == '/' || ch == '+')
                    sb.Append(ch);
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        private static string SafeDetail(string value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string text = LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(LogRedactor.ReplaceChar(value, '\r', ' '), '\n', ' '), '\t', ' '), '\0', ' ');
            // Canonical export-grade redaction even though callers
            // should never send secret-bearing detail: keys, bearer
            // tokens, URLs, emails and paths never reach the journal
            // or the bug monitor in clear text.
            text = LogRedactor.RedactForExport(text);
            if (text.Length > max) text = text.Substring(0, max);
            return text;
        }
    }
}
