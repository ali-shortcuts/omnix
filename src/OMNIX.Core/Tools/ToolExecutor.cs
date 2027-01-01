using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using System.Threading.Tasks;
using OMNIX.Core.Context;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;
using OMNIX.Core.Security;
using OMNIX.Core.Util;

namespace OMNIX.Core.Tools
{
    /// <summary>
    /// Layer 7 — executes ONLY whitelisted tools. Read tools run directly; write tools first
    /// produce a preview, require explicit user confirmation, then apply through the host
    /// adapter so native Office undo (Ctrl+Z) keeps working.
    ///
    /// Tool execution is cancellation/scope-aware. This is a security boundary, not only a UX
    /// feature: when an Office document/window changes while an AI request is in flight, no late
    /// provider tool call may read from or mutate the newly-active document.
    /// </summary>
    public sealed class ToolExecutor
    {
        /// <summary>UI wires this: returns true when the user confirmed the change.</summary>
        public Agent.ExecutionPlan Execution { get; private set; } = new Agent.ExecutionPlan();

        /// <summary>Mode the current request started in (gateway
        /// snapshot). Effective mode is the more restrictive of this
        /// and the live setting, so a mid-request switch can tighten
        /// (to Ask/Plan) immediately but never loosen.</summary>
        public AgentMode? RequestMode { get; set; }

        public AgentMode EffectiveMode()
        {
            AgentMode live = AgentMode.Plan;
            try { live = Settings.SettingsManager.Instance.Settings.AgentMode; }
            catch { /* unreadable settings: safe Plan default */ }
            return RequestMode.HasValue
                ? AgentModePolicy.MoreRestrictive(RequestMode.Value, live)
                : AgentModePolicy.NormalizeMode(live);
        }

        public Func<string, string> ConversationSearch { get; set; }

        /// <summary>UI observes every tool result (e.g. cell citations for chips).</summary>
        public Action<ToolResult> ResultObserver { get; set; }

        // Metadata only: never publish document values, credentials or full tool arguments.
        public Action<string, string> OperationProgress { get; set; }
        /// <summary>Same progress path with the activity identity:
        /// the emitted monitor particle and the rendered/not-shown
        /// particle share this activityId for exact correlation.</summary>
        public Action<string, string, long> OperationProgressWithId
        { get; set; }

        /// <summary>Resolved provider display name + model (metadata only),
        /// reported per round after failover resolution so the composer
        /// waiting row names who is actually being waited on.</summary>
        public Action<string, string> ProviderProgress { get; set; }

        public Agent.RequestPhaseTracker PhaseTracker { get; private set; } = new Agent.RequestPhaseTracker();
        public void ReportProvider(string providerName, string model)
        {
            PhaseTracker.SetProvider(providerName, model);
            try { ProviderProgress?.Invoke(providerName, model); }
            catch (Exception ex) { Logger.Error("ui", "Provider progress display failed", ex); }
        }

        private string _lastActivityLabel = "";
        private string _lastActivityMonitorKey = "";
        private long _lastEmittedActivityId;
        private string _lastActivityUiKey = "";
        private string _lastActivityStepKey = "";
        // Monotonic ms (Stopwatch), never wall clock: an NTP/manual
        // step backwards made totalMs decrease mid-request. -1 = unset.
        private long _activityStepStartedMs = -1;
        private long _activityBurstStartedMs = -1;

        private static long ActivityNowMs()
        {
            // Divide first: timestamp*1000 overflows long after
            // ~106 days at a 1GHz counter frequency.
            long ts = System.Diagnostics.Stopwatch.GetTimestamp();
            long freq = System.Diagnostics.Stopwatch.Frequency;
            return ts / freq * 1000 + ts % freq * 1000 / freq;
        }

        /// <summary>Single live-activity path: every section/tool/
        /// instruction/database-stage step goes through here —
        /// internal activity history AND a bug-monitor "activity"
        /// event (label/phase only, never arguments, document
        /// values or skill content). Chat shows elapsed seconds
        /// only; live follow-along is on Excel itself.</summary>
        public void EmitActivity(string label, string phase)
        {
            // Stage/skill/tool progress reached the pane but
            // never the phase tracker: heartbeats and wait-phase
            // attribution stayed at plan_compile/tool_call_received
            // for the whole build (office_write/readback never
            // appeared). Transition centrally for known
            // non-terminal phases; per-tool terminal outcomes
            // must not end the request phase mid-repair, and
            // unknown labels (inspect/visual) must not collapse
            // to context_read. ReportRequestPhase re-enters here
            // with the tracker phase already set: same-phase
            // check makes that a no-op.
            string trackerPhase = TrackerPhaseFor(phase);
            if (trackerPhase != null &&
                trackerPhase != PhaseTracker.Phase)
            {
                string diagnostic =
                    PhaseTracker.Transition(trackerPhase);
                RuntimeDiagnosticJournal.Event("request_phase",
                    null, PhaseTracker.Phase, null, null,
                    diagnostic);
            }
            if (!string.IsNullOrEmpty(label))
            {
                // Every load_skill emission (auto/pinned/gate/model)
                // names where/why once, centrally.
                if (label.StartsWith("load_skill", StringComparison.Ordinal) &&
                    label.IndexOf("at=", StringComparison.Ordinal) < 0)
                    label += " · at=skill_library · why=load_know_how";
                _lastActivityLabel = label;
            }
            // Per-step speed: a distinct label/phase ends the previous
            // step; heartbeats re-emitting the same step must not reset
            // its clock. context_read starts a new request burst.
            long nowMs = ActivityNowMs();
            string stepKey = (_lastActivityLabel ?? "") + "|" + (phase ?? "");
            bool newStep = stepKey != _lastActivityStepKey;
            long stepMs = 0, totalMs = 0;
            bool newBurst = phase == "context_read" ||
                _activityBurstStartedMs < 0;
            if (newBurst)
            {
                _activityBurstStartedMs = nowMs;
                // First line of a request: stepMs is not the idle gap
                // since the previous request's last step.
                _activityStepStartedMs = nowMs;
            }
            else if (newStep && _activityStepStartedMs >= 0)
                stepMs = Math.Max(0, nowMs - _activityStepStartedMs);
            if (newStep)
            {
                _lastActivityStepKey = stepKey;
                _activityStepStartedMs = nowMs;
            }
            totalMs = Math.Max(0, nowMs - _activityBurstStartedMs);
            // Monitor gets the activity KIND only (first label
            // segment: tool/skill/stage i/N/thinking); sheet names,
            // titles and ranges stay in the local pane, matching
            // the database_stage targetHash privacy rule.
            string kind = (_lastActivityLabel ?? "").Split(
                new[] { " · " }, StringSplitOptions.None)[0];
            // Heartbeats re-emit the same kind+phase (45 identical
            // provider_request_sent activity events in Ali's file,
            // evicting real evidence); request_phase heartbeat
            // already proves liveness, so only changes and terminal
            // phases are monitor particles. Display still updates.
            string monitorKey = kind + "|" + (phase ?? "");
            bool terminal = phase == "failed" || phase == "complete" ||
                phase == "timeout" || phase == "cancelled" ||
                phase == "incomplete";
            // Correlation: a deduped heartbeat reuses the id of the
            // emitted particle it repeats, so the rendered proof
            // always joins to an emitted activity event instead of
            // carrying a fresh id nothing emitted.
            long activityId = _lastEmittedActivityId;
            if (terminal || monitorKey != _lastActivityMonitorKey)
            {
                activityId = RuntimeDiagnosticJournal.NextActivityId();
                _lastEmittedActivityId = activityId;
                _lastActivityMonitorKey = monitorKey;
                // Particle carries where/why (canonical safe tokens
                // only) + previous-step/total speed; target/sheet/
                // query text never leaves the pane.
                string detail = "activityId=" + activityId +
                    ";kind=" + kind +
                    ";stepMs=" + stepMs + ";totalMs=" + totalMs;
                foreach (string seg in (_lastActivityLabel ?? "").Split(
                    new[] { " · " }, StringSplitOptions.None))
                {
                    if (seg.StartsWith("at=", StringComparison.Ordinal) ||
                        seg.StartsWith("why=", StringComparison.Ordinal))
                        detail += ";" + seg;
                }
                RuntimeDiagnosticJournal.Event("activity", null,
                    phase ?? "", stepMs, null, detail);
            }
            // Speed lane: identical consecutive label+phase (stream
            // heartbeats, repeated phase reports) must not queue
            // another dispatcher render of the same line; the pane
            // elapsed timer already ticks. Terminal phases always
            // render. Monitor dedupe above is unchanged.
            string uiKey = (_lastActivityLabel ?? "") + "|" + (phase ?? "");
            // context_read starts a new request burst: never let the
            // previous request's last line suppress this request's
            // first identical line (activity would look dead).
            if (terminal || phase == "context_read" ||
                uiKey != _lastActivityUiKey)
            {
                _lastActivityUiKey = terminal ? "" : uiKey;
                try
                {
                    if (OperationProgressWithId != null)
                        OperationProgressWithId.Invoke(
                            _lastActivityLabel, phase, activityId);
                    else
                        OperationProgress?.Invoke(_lastActivityLabel, phase);
                }
                catch (Exception ex) { Logger.Error("ui", "Activity display failed", ex); }
            }

        }

        private static string TrackerPhaseFor(string phase)
        {
            string p = (phase ?? "").Trim().ToLowerInvariant()
                .Replace('-', '_').Replace(' ', '_');
            switch (p)
            {
                case "apply": case "repair":
                    return "stage_execution";
                case "verify": return "stage_verify";
                case "preview": return "confirmation_wait";
                case "complete": case "failed":
                case "cancelled": case "timeout":
                case "incomplete": case "verified":
                    return null;
            }
            foreach (string known in
                Agent.RequestPhaseTracker.KnownPhases)
                if (p == known &&
                    !Agent.RequestPhaseTracker
                        .IsTerminalPhase(known))
                    return known;
            return null;
        }

        public void ReportRequestPhase(string phase, string detail = null,
            string activityLabel = null)
        {
            string diagnostic = PhaseTracker.Transition(phase, detail);
            RuntimeDiagnosticJournal.Event("request_phase", null,
                PhaseTracker.Phase, null, null, diagnostic);
            // Detail is monitor-only diagnostic text (round=/nativeTools=…);
            // internal history gets the explicit safe label, or keeps
            // the previous tool/stage label when none is given.
            EmitActivity(activityLabel, PhaseTracker.Phase);
        }
        public void ReportPhaseHeartbeat()
        {
            if (!PhaseTracker.HeartbeatDue()) return;
            RuntimeDiagnosticJournal.Event("request_phase", null, "heartbeat",
                PhaseTracker.PhaseElapsedMs, null, PhaseTracker.Diagnostic());
            EmitActivity(null, PhaseTracker.Phase);
        }

        /// <summary>Leave confirmation_wait the moment the outcome
        /// is known: the tracker otherwise stayed in
        /// user_apply_or_cancel through apply/verify, conflating
        /// user reading time with Office work in the next
        /// transition's previousElapsedMs. Monitor-only transition;
        /// the apply/cancel activity lines follow as before.</summary>
        private void ExitConfirmationWait(string tool, bool confirmed)
        {
            string diagnostic = PhaseTracker.Transition(
                confirmed ? "stage_execution" : "incomplete",
                "tool=" + tool + ";confirmed=" + (confirmed ? "1" : "0"));
            RuntimeDiagnosticJournal.Event("request_phase", null,
                PhaseTracker.Phase, null, null, diagnostic);
        }

        private void NotifyOperation(ToolCall call, string phase)
        {
            // Internal activity history records exact tool incl.
            // load_skill (name/target only, never skill content).
            try
            {
                string target = TargetDetail(call);
                // Where it goes + why + safe scope counts, so history
                // reads e.g. "search_document · at=document ·
                // why=find_in_document · queryChars=12 · inspect".
                EmitActivity(
                    call.Name + CapabilityDetail(call) +
                    (target.Length > 0 ? " · " + target : "") +
                    " · " + Localization.ActivityLabels.WhereWhy(call.Name) +
                    SafeScopeDetail(call), phase);
            }
            catch (Exception ex) { Logger.Error("ui", "Operation progress display failed", ex); }
        }

        // Action indicator: name the concrete target (sheet/range/slide) in the
        // local status line while the real Office selection follows it. Local
        // pane only; this label is never sent to a provider.
        private static int PrivacyRank(Settings.PrivacyMode mode)
        {
            return mode == Settings.PrivacyMode.LocalOnly ? 2
                : mode == Settings.PrivacyMode.AskBeforeSending ? 1 : 0;
        }

        private static string TargetDetail(ToolCall call)
        {
            if (call == null) return "";
            try
            {
                var args = ToolArguments.Parse(call.ArgumentsJson);
                return VisualLoop.TargetLabel(
                    args.Get("sheet", ""),
                    args.Get("address", args.Get("range", "")),
                    args.Get("slide", ""));
            }
            catch { return ""; }
        }

        // Scope of a call as COUNTS ONLY (query/text length, array
        // rows/cols/items): the user sees how much is being read,
        // searched or written; the values themselves — which may be
        // document text or secrets — never enter the activity label.
        private static string SafeScopeDetail(ToolCall call)
        {
            try
            {
                var args = ToolArguments.Parse(call.ArgumentsJson);
                var parts = new List<string>();
                foreach (string key in new[] { "query", "search_text",
                    "searchText", "find" })
                {
                    var token = args.Token(key);
                    if (token != null && token.Type == JTokenType.String)
                    {
                        parts.Add("queryChars=" +
                            ((string)token).Length);
                        break;
                    }
                }
                foreach (string key in new[] { "values", "data", "rows" })
                {
                    var array = args.Token(key) as JArray;
                    if (array == null) continue;
                    int cols = 0;
                    foreach (var row in array)
                    {
                        var cells = row as JArray;
                        if (cells != null && cells.Count > cols)
                            cols = cells.Count;
                    }
                    parts.Add("rows=" + array.Count);
                    if (cols > 0) parts.Add("cols=" + cols);
                    break;
                }
                if (parts.Count == 0)
                {
                    foreach (string key in new[] { "items", "slides",
                        "sections", "steps", "paragraphs" })
                    {
                        var array = args.Token(key) as JArray;
                        if (array == null) continue;
                        parts.Add("items=" + array.Count);
                        break;
                    }
                }
                if (parts.Count == 0)
                {
                    foreach (string key in new[] { "text", "content",
                        "value", "notes", "formula" })
                    {
                        var token = args.Token(key);
                        if (token != null &&
                            token.Type == JTokenType.String &&
                            ((string)token).Length > 0)
                        {
                            parts.Add("chars=" + ((string)token).Length);
                            break;
                        }
                    }
                }
                return parts.Count == 0 ? "" :
                    " · " + string.Join(" · ", parts);
            }
            catch { return ""; }
        }

        // Per-request artificial-pacing budget: the preset is a
        // total, not a per-stage multiplier (250 ms × ~80-150
        // stages was 20-37 s of pure delay per build). Reset in
        // ResetVisualLoop at request start.
        private readonly PaceBudget _paceBudget = new PaceBudget();

        // Time-sliced pace/verify yield, shared by PaceAsync
        // and PaceVerify: every stage used to pay TWO
        // Background dispatcher round trips (pace before
        // apply, yield before verify) even at Instant pace
        // with the budget spent — 160-300 queued continuations
        // per build, each behind rendering/elapsed/neon work,
        // which is itself a dispatcher gap. One yield per
        // gate interval still paints the reveal and runs
        // queued input at ~25 fps; Stop/scope stay per-stage
        // synchronous checks, only the round trip is sliced.
        // Reset in ResetVisualLoop so a request's first stage
        // always yields (first reveal paints immediately).
        private readonly UiYieldGate _paceYieldGate =
            new UiYieldGate();

        private async Task PaceYieldAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_paceYieldGate.ShouldYield(UiYieldGate.NowMs()))
                await UiPump.YieldAsync(ct);
            ct.ThrowIfCancellationRequested();
        }

        private async Task PaceAsync(IHostAdapter adapter, CancellationToken ct)
        {
            if (!(adapter is IVisibleOfficeExecutionHost)) return;
            var settings = Settings.SettingsManager.Instance.Settings;
            int delay = _paceBudget.Grant(
                VisualLoop.EffectivePaceMs(settings.ExecutionStepDelayMs, settings.ExecutionTeachingMode),
                settings.ExecutionTeachingMode);
            if (delay <= 0)
            {
                // Instant mode, or pacing budget spent: no timer
                // wait at all (Task.Delay(1) still costs ~15 ms of
                // Windows timer granularity per stage). Yield once
                // so the selection reveal can paint and Stop can
                // run.
                ct.ThrowIfCancellationRequested();
                // UiPump posts the continuation at Background
                // priority: Task.Yield resumes at Normal, ahead of
                // Input, so tab clicks starved behind every stage
                // and the pane looked hung (Ali v0.3). UiPump only
                // touches the dispatcher when already on its
                // thread, so no orphan-dispatcher hang.
                // Cancellable yield: Stop must land even
                // while the Background queue is flooded, and
                // dispatcher shutdown must not hang the build
                // on a posted operation that will never run.
                // Time-sliced via _paceYieldGate (see above).
                await PaceYieldAsync(ct);
            }
            else
            {
                await Task.Delay(delay, ct).ConfigureAwait(true);
                // The delay already let input/rendering run;
                // do not pay a gated yield right after it.
                _paceYieldGate.NoteYield(UiYieldGate.NowMs());
            }
            EnsureRequestScope(ct);
        }

        // ---- Visual verification loop (docs/VISUAL-LOOP.md) ----
        // Gateway wires these probes per provider round. Both must return true
        // or nothing is captured: vision must be KNOWN capable (unknown = no
        // capture, no send) and the privacy gate must allow sending document
        // content to that provider. Null probes (deterministic callers) fail
        // closed: no automatic capture.
        public Func<bool> VisionCapabilityProbe { get; set; }
        public Func<bool> PrivacyImageSendProbe { get; set; }

        private int _visualCapturesUsed;
        private int _structuralChecksUsed;
        private int _visualRepairsUsed;
        // Bounded build_database spec-repair attempts per request (code-enforced).
        private readonly SpecRetryBudget _specRetryBudget = new SpecRetryBudget();
        private ToolCall _lastBuiltStageCall;
        private readonly HashSet<string> _visualFixesTried = new HashSet<string>(StringComparer.Ordinal);

        // ---- Skill gate (load_skill before gated builds) ----
        // Per-request state: gateway resets it at request start, load_skill
        // (model-called) or the gateway auto-load marks skills loaded.
        private readonly SkillGateState _skillGate = new SkillGateState();

        public void ResetSkillGate() { _skillGate.Reset(); }

        // The prefix rides inside the same 2,600-char slice budget.
        private const string AutoLoadedPrefix =
            "OMNIX AUTO-LOADED SKILL (already loaded for this request; " +
            "follow it exactly and call load_skill again only if the " +
            "domain or host changes):\n";

        /// <summary>Skill transition ledger particle: from/to state,
        /// skill id(s), version and provenance (pinned / auto /
        /// composition / gate / model load_skill) for every load and
        /// gate decision.</summary>
        private static void SkillLedger(string transition, string tool,
            string skill, string version, string provenance,
            string fromState, string toState, string extra)
        {
            RuntimeDiagnosticJournal.Transition("skill", transition,
                tool,
                "skill=" + (skill ?? "none") +
                ";version=" + (version ?? "unknown") +
                ";provenance=" + provenance +
                ";fromState=" + fromState +
                ";toState=" + toState +
                (string.IsNullOrEmpty(extra) ? "" : ";" + extra));
        }

        /// <summary>
        /// Belt-and-braces auto-load for weak models: when the request text
        /// clearly matches a skill, the gateway calls this before the first
        /// provider round, marks the skill loaded for the gate and injects
        /// the returned section into the system prompt. Returns "" when no
        /// skill matches. Never throws.
        /// </summary>
        public string AutoLoadSkillForRequest(string hostName, string requestText, bool persian,
            string pinnedSkillId = null)
        {
            try
            {
                var host = Agent.SkillPackParser.ParseHost(hostName);
                // User picker pin wins over auto-routing (exactly that pack);
                // an invalid/other-host pin resolves to Auto, never throws.
                var pinned = Agent.SkillPicker.Resolve(
                    Agent.Skills.Packs, host, pinnedSkillId);
                if (pinned != null)
                {
                    _skillGate.MarkLoaded(pinned.Id);
                    RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                        "auto_loaded_pinned", null, null,
                        "skill=" + pinned.Id + "; version=" + pinned.DisplayVersion);
                    SkillLedger("loaded", ToolNames.LoadSkill, pinned.Id,
                        pinned.DisplayVersion, "user_pinned",
                        "unloaded", "loaded", "host=" + host);
                    EmitActivity("load_skill · " + pinned.Id, "skill_load");
                    string pinnedPrefix = "OMNIX USER-PINNED SKILL (the user picked this skill in the "
                        + "picker; already loaded for this request; follow it exactly "
                        + "and call load_skill again only if the domain or host changes):\n";
                    return pinnedPrefix + SkillGate.RenderSlice(pinned,
                        requestText, persian,
                        SkillGate.MaxSliceChars - pinnedPrefix.Length);
                }
                var selected = Agent.SkillSelector.Select(
                    Agent.Skills.Packs, host, requestText);
                var pack = SkillGate.Primary(selected, host);
                // Novel domain (no template): auto-load the composition
                // slice — primitives the model combines like digits.
                if (host == Agent.SkillHost.Excel &&
                    CompositionPrimitives.IsNovelDomain(requestText))
                {
                    _skillGate.MarkLoaded("excel-database");
                    _skillGate.MarkLoaded("afghan-business");
                    RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                        "auto_loaded_composition", null, null,
                        "skill=composition; version=1");
                    SkillLedger("loaded", ToolNames.LoadSkill,
                        "excel-database+afghan-business", "1",
                        "composition_auto", "unloaded", "loaded",
                        "host=" + host);
                    EmitActivity("load_skill · composition", "skill_load");
                    return AutoLoadedPrefix +
                           CompositionPrimitives.RenderSlice(requestText,
                               persian,
                               SkillGate.MaxSliceChars - AutoLoadedPrefix.Length);
                }
                if (pack == null)
                {
                    SkillLedger("loaded", ToolNames.LoadSkill, "none",
                        "unknown", "auto_none", "unloaded", "unloaded",
                        "host=" + host);
                    EmitActivity("load_skill · none", "skill_load");
                    return "";
                }
                // Primary + second skill: e.g. afghan-business lexicon and
                // the excel-database checklist both ride along, budgeted
                // inside the same slice cap.
                var ordered = SkillGate.OrderedForAutoLoad(selected, host);
                foreach (var loaded in ordered) _skillGate.MarkLoaded(loaded.Id);
                RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                    "auto_loaded", null, null,
                    "skill=" + string.Join("+", ordered.Select(o => o.Id)) +
                    "; version=" + pack.Version);
                SkillLedger("loaded", ToolNames.LoadSkill,
                    string.Join("+", ordered.Select(o => o.Id)),
                    pack.Version, "auto", "unloaded", "loaded",
                    "host=" + host);
                EmitActivity("load_skill · " +
                    string.Join("+", ordered.Select(o => o.Id)), "skill_load");
                return AutoLoadedPrefix +
                       SkillGate.RenderOrderedSlices(ordered, requestText,
                           persian,
                           SkillGate.MaxSliceChars - AutoLoadedPrefix.Length);
            }
            catch (Exception ex)
            {
                Logger.Error("gateway", "Skill auto-load failed; gate still applies.", ex);
                return "";
            }
        }

        /// <summary>
        /// Gate check before a gated builder runs. Returns null to proceed,
        /// or the recoverable block result (nothing built, WriteNotStarted
        /// so it never counts as a failed write). Never throws: a skill
        /// system failure must not brick builds.
        /// </summary>
        private ToolResult SkillGateBlock(ToolCall call, IHostAdapter adapter)
        {
            try
            {
                var packs = Agent.Skills.Packs;
                var host = Agent.SkillPackParser.ParseHost(
                    adapter != null ? adapter.Host.ToString() : "Excel");
                var requirement = SkillGate.RequirementFor(
                    packs, host, call.Name, call.ArgumentsJson, Execution.OriginalRequest);
                if (requirement == null) return null;

                var decision = _skillGate.Check(requirement);
                if (decision == SkillGateDecision.Allow)
                {
                    string loadedId = _skillGate.LoadedAcceptable(requirement);
                    var loaded = packs.FirstOrDefault(p => p.Id == loadedId);
                    RuntimeDiagnosticJournal.Event("skill_gate", call.Name, "pass",
                        null, null, "skill=" + loadedId +
                        "; version=" + (loaded != null ? loaded.Version : "?"));
                    SkillLedger("gate_pass", call.Name, loadedId,
                        loaded != null ? loaded.Version : "unknown",
                        "gate", "loaded", "gate_passed",
                        "host=" + host);
                    return null;
                }
                if (decision == SkillGateDecision.RejectLoadFirst)
                {
                    RuntimeDiagnosticJournal.Event("skill_gate", call.Name, "reject",
                        null, null, "skill=" + requirement.PreferredId +
                        "; rejections=" + _skillGate.Rejections);
                    SkillLedger("gate_reject", call.Name,
                        requirement.PreferredId, "unknown", "gate",
                        "unloaded", "gate_rejected",
                        "rejections=" + _skillGate.Rejections +
                        ";host=" + host);
                    return new ToolResult
                    {
                        Success = false,
                        WriteNotStarted = true,
                        ContentForModel = SkillGate.RejectionText(requirement)
                    };
                }
                var pack = packs.First(p => p.Id == requirement.PreferredId);
                RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                    "auto_loaded_after_gate", null, null,
                    "skill=" + pack.Id + "; version=" + pack.DisplayVersion +
                    "; tool=" + call.Name);
                SkillLedger("gate_auto_loaded", call.Name, pack.Id,
                    pack.DisplayVersion, "gate_auto", "unloaded",
                    "loaded", "host=" + host);
                bool persian = Localization.Strings.IsPersian(
                    Settings.SettingsManager.Instance.Settings.UiLanguage);
                // A novel-domain build auto-loads the composition digits,
                // not only the pack checklist: the model was rejected for
                // building without the skill, so hand it the exact digits
                // it must compose from. The gate state already marked the
                // preferred pack; mark both composition packs too.
                string autoSlice;
                if (host == Agent.SkillHost.Excel &&
                    CompositionPrimitives.IsNovelDomain(
                        Execution.OriginalRequest))
                {
                    _skillGate.MarkLoaded("excel-database");
                    _skillGate.MarkLoaded("afghan-business");
                    autoSlice = CompositionPrimitives.RenderSlice(
                        Execution.OriginalRequest, persian,
                        SkillGate.AutoLoadSliceBudget(requirement));
                }
                else
                {
                    autoSlice = SkillGate.RenderSlice(pack,
                        Execution.OriginalRequest, persian,
                        SkillGate.AutoLoadSliceBudget(requirement));
                }
                EmitActivity("load_skill · " + pack.Id, "skill_load");
                return new ToolResult
                {
                    Success = false,
                    WriteNotStarted = true,
                    SkillGateAutoLoaded = true,
                    ContentForModel = SkillGate.AutoLoadText(requirement,
                        autoSlice)
                };
            }
            catch (Exception ex)
            {
                Logger.Error("gateway", "Skill gate failed open for " + call.Name, ex);
                return null;
            }
        }

        private ToolResult ExecuteLoadSkill(ToolCall call, IHostAdapter adapter)
        {
            var args = ToolArguments.Parse(call.ArgumentsJson);
            string query = args.Get("domain", "");
            if (string.IsNullOrWhiteSpace(query)) query = args.Get("name", "");
            if (string.IsNullOrWhiteSpace(query)) query = args.Get("skill", "");
            if (string.IsNullOrWhiteSpace(query)) query = args.Get("query", "");
            var host = Agent.SkillPackParser.ParseHost(
                adapter != null ? adapter.Host.ToString() : "Excel");
            var packs = Agent.Skills.Packs;
            var pack = SkillGate.Resolve(packs, host, query, Execution.OriginalRequest);
            // Unknown domain: no template fits, so load_skill returns the
            // composition slice (primitives + rules + novel examples) and
            // satisfies the gate for excel-database/afghan-business.
            string domainText = (query + " " + Execution.OriginalRequest).Trim();
            string normalizedQuery = query.Trim().ToLowerInvariant()
                .Replace('_', '-').Replace(' ', '-');
            bool explicitId = packs.Any(pk =>
                string.Equals(pk.Id, normalizedQuery,
                    StringComparison.OrdinalIgnoreCase));
            // The gate rejection names afghan-business even for a novel
            // domain, so an explicit builder id on a novel-domain request
            // must return the composition digits — returning only the
            // pack checklist satisfied the gate without the model ever
            // seeing the primitives it has to compose from. An explicit
            // "composition" domain asks for the digits directly.
            bool explicitComposition = normalizedQuery == "composition" ||
                normalizedQuery == "primitives" || normalizedQuery == "digits" ||
                normalizedQuery == "compose" ||
                normalizedQuery == "compositional" ||
                normalizedQuery == "ترکیبی";
            bool builderId = normalizedQuery == "afghan-business" ||
                normalizedQuery == "excel-database";
            if (host == Agent.SkillHost.Excel &&
                (explicitComposition ||
                 ((!explicitId || builderId) &&
                  CompositionPrimitives.IsNovelDomain(domainText))))
            {
                _skillGate.MarkLoaded("excel-database");
                _skillGate.MarkLoaded("afghan-business");
                RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                    "loaded_composition", null, null,
                    "skill=composition; version=1");
                SkillLedger("loaded", ToolNames.LoadSkill,
                    "excel-database+afghan-business", "1",
                    "model_load_skill_composition", "unloaded",
                    "loaded", "host=" + host);
                bool fa = Localization.Strings.IsPersian(
                    Settings.SettingsManager.Instance.Settings.UiLanguage);
                return ToolResult.Ok(
                    CompositionPrimitives.RenderSlice(domainText, fa));
            }
            if (pack == null)
            {
                RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                    "unresolved", null, null, "host=" + host);
                SkillLedger("loaded", ToolNames.LoadSkill, "none",
                    "unknown", "model_load_skill_unresolved",
                    "unloaded", "unloaded", "host=" + host);
                return ToolResult.Fail(
                    "No skill matched. Call load_skill with one exact domain/skill: " +
                    SkillGate.CatalogText(packs, host) +
                    " — or a domain term such as تانگ تیل, طلا فروشی, خوراکه فروشی, fuel.");
            }
            bool persian = Localization.Strings.IsPersian(
                Settings.SettingsManager.Instance.Settings.UiLanguage);
            // Always slice with the original request: id-only query
            // ("afghan-business") otherwise drops domain rules.
            string sliceQuery = (query + " " + Execution.OriginalRequest).Trim();
            // Domain load (not an explicit id) also loads the second
            // relevant pack; an explicit id loads exactly that pack.
            var ordered = new List<Agent.SkillPack> { pack };
            if (!explicitId)
            {
                var selected = Agent.SkillSelector.Select(
                    packs, host, Execution.OriginalRequest);
                var second = selected.FirstOrDefault(pk =>
                    !string.Equals(pk.Id, pack.Id, StringComparison.OrdinalIgnoreCase));
                if (second != null) ordered.Add(second);
            }
            foreach (var loaded in ordered) _skillGate.MarkLoaded(loaded.Id);
            RuntimeDiagnosticJournal.Event("skill_load", ToolNames.LoadSkill,
                "loaded", null, null,
                "skill=" + string.Join("+", ordered.Select(o => o.Id)) +
                "; version=" + pack.Version);
            SkillLedger("loaded", ToolNames.LoadSkill,
                string.Join("+", ordered.Select(o => o.Id)),
                pack.Version,
                explicitId ? "model_load_skill_explicit"
                           : "model_load_skill_domain",
                "unloaded", "loaded", "host=" + host);
            // No UiNote: skill loading is background/model-only, not UI clutter.
            return ToolResult.Ok(RenderOrderedSlices(ordered, sliceQuery, persian));
        }

        // Single ordered-slice renderer lives in SkillGate (separator
        // counts against the cap); this wrapper keeps call sites short.
        private static string RenderOrderedSlices(
            List<Agent.SkillPack> ordered, string query, bool persian)
        {
            return SkillGate.RenderOrderedSlices(ordered, query, persian);
        }

        /// <summary>Gateway calls this at request start; budgets are per request.</summary>
        public void ResetVisualLoop()
        {
            _visualCapturesUsed = 0;
            _structuralChecksUsed = 0;
            _visualRepairsUsed = 0;
            _specRetryBudget.Reset();
            _paceBudget.Reset();
            _paceYieldGate.Reset();
            _lastBuiltStageCall = null;
            _visualFixesTried.Clear();
        }

        private bool Probe(Func<bool> probe)
        {
            if (probe == null) return false;
            try { return probe(); } catch { return false; }
        }

        /// <summary>
        /// Final-result visual check. After a database build / layout-sensitive
        /// write / passed verify_execution_plan / such a failure, either:
        ///  - vision model: capture the built region (selection is first moved
        ///    to the built range/summary stage/slide, so Excel captures that
        ///    range, PowerPoint that slide, Word that view) and attach the
        ///    bounded PNG with a short layout checklist; or
        ///  - no-vision/unknown model: NO image is captured or sent; a
        ///    structural layout report from re-read data is appended instead.
        /// Advisory only: structured verification already ran and stays
        /// authoritative. A capture/check failure never fails the tool;
        /// Stop/scope loss always propagates. Null probes fail closed.
        /// </summary>
        private void TryAttachVisualCapture(ToolCall call, ToolResult result, IHostAdapter adapter, CancellationToken ct)
        {
            if (call == null || result == null || adapter == null) return;
            if (result.CapturedPng != null && result.CapturedPng.Length > 0) return;
            bool vision = Probe(VisionCapabilityProbe);
            bool privacy = Probe(PrivacyImageSendProbe);
            string capabilityId = null;
            try { capabilityId = ToolArguments.Parse(call.ArgumentsJson).Get("capability", null); }
            catch { }
            int used = vision ? _visualCapturesUsed : _structuralChecksUsed;
            // Decide with vision forced on tells us whether this moment is
            // check-worthy at all; the vision flag then picks the path.
            var decision = VisualLoop.Decide(
                call.Name, capabilityId, result.Success, result.WriteNotStarted,
                used, ct.IsCancellationRequested, true, privacy);
            if (!decision.Capture) return;
            try
            {
                EnsureRequestScope(ct);
                NotifyOperation(call, "visual");
                // Target the finished result before looking at it: database
                // builds reveal their last (summary/final) stage, other tools
                // reveal their own sheet/range/slide target.
                ToolCall target = call.Name == ToolNames.BuildDatabase && _lastBuiltStageCall != null
                    ? _lastBuiltStageCall : call;
                Reveal(adapter, target, OfficeExecutionStage.Verify);
                EnsureRequestScope(ct);
                bool persian = Localization.Strings.IsPersian(
                    Settings.SettingsManager.Instance.Settings.UiLanguage);
                int repairsRemaining =
                    VisualLoop.MaxVisualRepairsPerRequest - _visualRepairsUsed;

                if (vision)
                {
                    byte[] png = adapter.CaptureCurrentViewAsImage();
                    EnsureRequestScope(ct);
                    if (png != null && VisualLoop.IsCaptureSizeAcceptable(png.Length))
                    {
                        _visualCapturesUsed++;
                        result.CapturedPng = png;
                        result.ContentForModel = (result.ContentForModel ?? "") +
                            VisualLoop.VerdictPrompt(persian, decision.Trigger, repairsRemaining);
                        AppendUiNote(result, "S.Visual.Checking");
                        RuntimeDiagnosticJournal.Event("visual_capture", call.Name,
                            decision.Trigger.ToString(), null, null,
                            "bytes=" + png.Length + "; used=" + _visualCapturesUsed);
                        return;
                    }
                    RuntimeDiagnosticJournal.Event("visual_capture", call.Name,
                        png == null || png.Length == 0 ? "empty" : "oversized_dropped",
                        null, null, "bytes=" + (png != null ? png.Length : 0));
                    // A failed capture still spends budget: otherwise every
                    // later write re-captures (and re-checks) unbounded.
                    _visualCapturesUsed++;
                    // Fall through to the structural check: seeing failed,
                    // but the layout can still be checked without an image.
                }

                var layout = ReadStructuralLayout(call, adapter, ct);
                var report = VisualLoop.StructuralCheck(layout, persian);
                _structuralChecksUsed++;
                result.ContentForModel = (result.ContentForModel ?? "") + "\n" +
                    report.Summary(persian) +
                    VisualLoop.StructuralPrompt(persian, repairsRemaining);
                AppendUiNote(result, "S.Visual.Structural");
                RuntimeDiagnosticJournal.Event("visual_structural", call.Name,
                    decision.Trigger.ToString(), null, null,
                    "score=" + report.Score + "; issues=" + report.Issues.Count +
                    "; used=" + _structuralChecksUsed);
                // Non-bug layout imperfections are monitor particles
                // too (Ali): score/issues only, never layout content.
                if (report.Issues.Count > 0)
                    RuntimeDiagnosticJournal.Imperfection("layout",
                        call.Name, "score100",
                        "score" + report.Score,
                        "issues=" + report.Issues.Count +
                        ";trigger=" + decision.Trigger);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Seeing is advisory; never turn a verified write into a failure.
                RuntimeDiagnosticJournal.Event("visual_capture", call.Name, "failed",
                    null, null, "type=" + ex.GetType().Name + ";" +
                    RuntimeDiagnosticJournal.FailureReason(ex.Message));
                Logger.Error("ui", "Visual check failed for " + call.Name, ex);
            }
        }

        private static void AppendUiNote(ToolResult result, string key)
        {
            string note = Localization.Strings.T(key,
                Settings.SettingsManager.Instance.Settings.UiLanguage);
            result.UiNote = string.IsNullOrEmpty(result.UiNote) ? note : result.UiNote + " · " + note;
        }

        /// <summary>
        /// Re-read real layout metrics from the host adapter
        /// (IStructuralLayoutHost: Excel column widths/row heights/merged
        /// title/print area/chart series, Word paragraph/table metrics,
        /// PowerPoint shape bounds/text overflow), merged with exact
        /// create_data_table header/row lengths from the call and
        /// selection/document-map fallbacks. Values themselves are never
        /// copied into the report — only lengths/counts/positions.
        /// </summary>
        private VisualLoop.StructuralLayout ReadStructuralLayout(
            ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            var layout = new VisualLoop.StructuralLayout();
            var structuralHost = adapter as IStructuralLayoutHost;
            if (structuralHost != null)
            {
                try
                {
                    EnsureRequestScope(ct);
                    layout = VisualLoop.MergeStructural(layout,
                        structuralHost.ReadStructuralLayout());
                    EnsureRequestScope(ct);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            // create_data_table: exact headers/rows/title from the call.
            try
            {
                var args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}");
                var headers = args["headers"] as JArray;
                if (headers != null)
                {
                    for (int c = 0; c < headers.Count && c < 24; c++)
                    {
                        while (layout.Columns.Count <= c)
                            layout.Columns.Add(new VisualLoop.LayoutColumn());
                        int headerLen = ((string)headers[c] ?? "").Length;
                        if (headerLen > layout.Columns[c].LongestContentChars)
                            layout.Columns[c].LongestContentChars = headerLen;
                    }
                    var rows = args["rows"] as JArray;
                    if (rows != null)
                        foreach (var row in rows.OfType<JArray>())
                            for (int c = 0; c < row.Count && c < layout.Columns.Count; c++)
                            {
                                int len = (row[c] != null && row[c].Type == JTokenType.String)
                                    ? ((string)row[c]).Length : 0;
                                if (len > layout.Columns[c].LongestContentChars)
                                    layout.Columns[c].LongestContentChars = len;
                            }
                    layout.TitleChars = ((string)args["title"] ?? "").Length;
                }
            }
            catch { }

            EnsureRequestScope(ct);
            string selection = null;
            try { selection = adapter.ReadSelection(); } catch { }
            EnsureRequestScope(ct);
            if (!string.IsNullOrEmpty(selection) && layout.Columns.Count == 0)
            {
                bool inValues = false;
                foreach (string rawLine in selection.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r');
                    if (line.StartsWith("Title: "))
                        layout.TitleChars = Math.Max(layout.TitleChars, line.Length - 7);
                    if (line == "Values:") { inValues = true; continue; }
                    if (line.StartsWith("Formulas")) break;
                    if (!inValues) continue;
                    string[] cells = line.Split(new[] { " | " }, StringSplitOptions.None);
                    for (int c = 0; c < cells.Length && c < 24; c++)
                    {
                        while (layout.Columns.Count <= c)
                            layout.Columns.Add(new VisualLoop.LayoutColumn());
                        int len = cells[c].Trim().Length;
                        if (len > layout.Columns[c].LongestContentChars)
                            layout.Columns[c].LongestContentChars = len;
                    }
                    if (layout.Columns.Count >= 24) break;
                }
            }

            var indexed = adapter as IIndexedHostAdapter;
            if (indexed != null)
            {
                try
                {
                    EnsureRequestScope(ct);
                    string map = indexed.ReadDocumentMap(0) ?? "";
                    EnsureRequestScope(ct);
                    layout.HasChart = MaxMapCount(map, "charts=") > 0;
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            return layout;
        }

        private static int MaxMapCount(string map, string key)
        {
            int best = 0, at = 0;
            while ((at = map.IndexOf(key, at, StringComparison.Ordinal)) >= 0)
            {
                int i = at + key.Length, value = 0; bool any = false;
                while (i < map.Length && char.IsDigit(map[i]))
                { value = value * 10 + (map[i] - '0'); i++; any = true; }
                if (any && value > best) best = value;
                at = i;
            }
            return best;
        }

        public Func<WritePreview, CancellationToken, Task<bool>> WriteConfirmation { get; set; }
        /// <summary>Pane skill selection for model self-access.</summary>
        public Func<string> SkillSelectionGetter { get; set; }
        public Action<string> SkillSelectionSetter { get; set; }

        /// <summary>
        /// Per-workspace request token provider. WorkspaceController sets this only while one
        /// request owns the executor. Existing non-UI callers can leave it null.
        /// </summary>
        public Func<CancellationToken> RequestCancellationTokenProvider { get; set; }

        /// <summary>
        /// Fail-closed request scope check, normally bound to the document identity captured when
        /// Send was pressed. Returning false aborts the tool loop before Office COM is touched.
        /// </summary>
        public Func<bool> RequestScopeValidator { get; set; }

        /// <summary>
        /// Compatibility overload used by AiGateway and deterministic callers. Interactive
        /// WorkspaceController binds this executor to its current request token and document scope.
        /// </summary>
        public Task<ToolResult> ExecuteAsync(ToolCall call, IHostAdapter adapter)
        {
            CancellationToken ct = CancellationToken.None;
            var tokenProvider = RequestCancellationTokenProvider;
            if (tokenProvider != null)
            {
                try { ct = tokenProvider(); }
                catch { throw new OperationCanceledException("OMNIX request scope is no longer available."); }
            }
            return ExecuteAsync(call, adapter, ct);
        }

        public async Task<ToolResult> ExecuteAsync(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            // Lane B: every write tool runs inside a no-drop
            // monitor session (spool live, caps raised), not
            // only build_database / predicted database
            // requests. A long multi-write mutation outside a
            // predicted build hit the document/breadcrumb caps
            // and dropped exactly the action/reveal evidence
            // (Ali v0.3: 272 dropped). Nested sessions count,
            // so build_database inside this is unchanged.
            // Normalize first: a namespaced/hyphenated dialect
            // name ("functions.build_database") must open the
            // session exactly like the canonical name -- the
            // gateway normalizes before dispatch today, but the
            // no-drop guarantee must not depend on caller order.
            if (call != null && ToolNames.IsWriteTool(
                    ToolNames.Normalize(call.Name)))
            {
                using (BugMonitor.BeginBuildSession(
                    "write_tool"))
                    return await ExecuteAsyncCore(call, adapter,
                        ct).ConfigureAwait(true);
            }
            return await ExecuteAsyncCore(call, adapter, ct)
                .ConfigureAwait(true);
        }

        private async Task<ToolResult> ExecuteAsyncCore(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            EnsureRequestScope(ct);

            if (call == null || !ToolNames.IsWhitelisted(call.Name))
            {
                RuntimeDiagnosticJournal.Event("executor_reject", call != null ? call.Name : null,
                    "not_whitelisted", null, null, null);
                // Lane B: a rejected call is still an action:
                // expected (tool + exact arguments the model
                // emitted) vs actual (rejected) was missing, so
                // a hallucinated tool name/args left no trace
                // beyond the name.
                RecordActionResult(call, "failed",
                    "rejected: tool not whitelisted");
                return ToolResult.Fail("Tool not whitelisted: " + (call != null ? call.Name : "(null)"));
            }

            long dispatchTimer = RuntimeDiagnosticJournal.StartTimer();
            try
            {
                Logger.Gateway("Tool dispatch: " + call.Name);
                RuntimeDiagnosticJournal.Event("executor_dispatch", call.Name,
                    ToolNames.IsWriteTool(call.Name) ? "write" : "read", null, null,
                    "host=" + (adapter != null ? adapter.HostDisplayName : "none") + CapabilityDetail(call));
                // Ask mode (Q&A only): block EVERY tool — writes, reads,
                // skills, document/settings access — before anything else;
                // recoverable, so the model answers instead of retrying.
                ToolResult result = null;
                string skillSlice = null;
                AgentMode agentMode = EffectiveMode();
                if (AgentModePolicy.IsToolBlocked(agentMode, call.Name))
                {
                    RuntimeDiagnosticJournal.Event("agent_mode", call.Name,
                        "ask_blocked_write", null, null, "mode=ask");
                    result = new ToolResult
                    {
                        Success = false,
                        WriteNotStarted = true,
                        ContentForModel = AgentModePolicy.BlockedText(call.Name)
                    };
                }
                // Skill gate: gated builders (build_database, table/slide/
                // document builds) run only after the matching skill was
                // loaded in this request via load_skill (or auto-load).
                if (result == null) result = SkillGateBlock(call, adapter);
                if (result != null && result.SkillGateAutoLoaded)
                {
                    // Skill loading is an internal transition, never a
                    // terminal failure returned to the model. The gate
                    // marked the matching skill loaded; continue the
                    // exact same call immediately.
                    RuntimeDiagnosticJournal.Event("skill_gate", call.Name,
                        "auto_continue", null, null,
                        "stage=skill;rootCause=skill_gate_auto_loaded;continued=true");
                    SkillLedger("gate_auto_continue", call.Name, "auto",
                        "unknown", "gate_auto", "loaded",
                        "gate_passed", "continued=true");
                    skillSlice = result.ContentForModel;
                    result = null;
                }
                if (result == null)
                {
                    EnsureRequestScope(ct);
                    NotifyOperation(call, "inspect");
                    EnsureRequestScope(ct);
                    Reveal(adapter, call, OfficeExecutionStage.Inspect);
                    await PaceAsync(adapter, ct).ConfigureAwait(true);
                    result = call.Name == ToolNames.UpdateOmnixSettings
                        ? await ExecuteUpdateSettingsAsync(call, adapter, ct).ConfigureAwait(true)
                        : call.Name == ToolNames.BuildDatabase
                        ? await ExecuteDatabaseAsync(call, adapter, ct).ConfigureAwait(true)
                        : ToolNames.IsWriteTool(call.Name)
                        ? await ExecuteWriteAsync(call, adapter, ct).ConfigureAwait(true)
                        : call.Name == ToolNames.VerifyExecutionPlan
                            ? await ExecuteVerificationAsync(call, adapter, ct).ConfigureAwait(true)
                        : call.Name == ToolNames.SubmitExecutionPlan
                            ? await ExecuteSubmitPlanAsync(call, adapter, ct).ConfigureAwait(true)
                            : ExecuteRead(call, adapter, ct);
                }
                TryAttachVisualCapture(call, result, adapter, ct);
                string phase = result != null && result.Success ? "complete"
                    : result != null && result.SkillGateAutoLoaded ? "skill_load"
                    : result != null && result.WriteCancelledByUser ? "cancelled"
                    : "failed";
                if (result != null && result.Success && call.Name == ToolNames.VerifyExecutionPlan)
                    phase = Execution.Complete ? "verified" : "incomplete";
                NotifyOperation(call, phase);
                try { ResultObserver?.Invoke(result); }
                catch (Exception ex) { Logger.Error("ui", "Tool result observer failed", ex); }
                Logger.Gateway("Tool result: " + call.Name + "; success=" + result.Success);
                RuntimeDiagnosticJournal.Event("executor_result", call.Name,
                    result != null && result.Success ? "success" : "failed",
                    RuntimeDiagnosticJournal.ElapsedMs(dispatchTimer), null,
                    result != null && result.Success ? null :
                    RuntimeDiagnosticJournal.FailureReason(
                        result == null ? null : result.ContentForModel));
                // Lane D: every action live with expected/actual.
                RecordActionResult(call,
                    result != null && result.Success
                        ? "success" : "failed",
                    result == null ? "null result" :
                        "success=" + result.Success +
                        ";appliedWrites=" + result.AppliedWrites +
                        ";verifiedWrites=" +
                        result.VerifiedWrites +
                        ";failedWrites=" + result.FailedWrites +
                        "\n" + (result.ContentForModel ?? ""));
                if (result != null && result.Success &&
                    ToolNames.IsWriteTool(call.Name))
                    RecordFormulasFromArguments(call);
                return result;
            }
            catch (OperationCanceledException)
            {
                NotifyOperation(call, "cancelled");
                RuntimeDiagnosticJournal.Event("executor_result", call != null ? call.Name : null,
                    "cancelled", RuntimeDiagnosticJournal.ElapsedMs(dispatchTimer), null, null);
                RecordActionResult(call, "cancelled",
                    "cancelled by user/scope");
                // Cancellation/scope loss is a request boundary. Never convert it into a
                // model-visible TOOL ERROR because the caller must abort the entire tool loop.
                throw;
            }
            catch (OmnixException ex)
            {
                NotifyOperation(call, "failed");
                RuntimeDiagnosticJournal.Event("executor_result", call != null ? call.Name : null,
                    "omnix_error", RuntimeDiagnosticJournal.ElapsedMs(dispatchTimer), ex.Code, null);
                RecordActionResult(call, "failed",
                    "error=" + ex.Code + "\n" + ex.Message);
                return ToolResult.Fail("TOOL ERROR [" + ex.Code + "]: " + ex.Message);
            }
            catch (Exception ex)
            {
                NotifyOperation(call, "failed");
                RuntimeDiagnosticJournal.ExceptionEvent("executor_result", call != null ? call.Name : null,
                    "exception", RuntimeDiagnosticJournal.ElapsedMs(dispatchTimer), ex);
                RecordActionResult(call, "failed",
                    "exception=" + ex.GetType().Name +
                    "\n" + ex.Message);
                Logger.Error("gateway", "Tool execution failed: " + call.Name, ex);
                return ToolResult.Fail("TOOL ERROR: " + ex.Message);
            }
        }

        private static AgentMode CurrentAgentMode()
        {
            try { return Settings.SettingsManager.Instance.Settings.AgentMode; }
            catch { return AgentMode.Plan; }
        }

        // Tightening (or Ask) chosen while a modal confirmation was
        // open wins over the approval click: the database stage
        // runner already enforced this; ordinary writes and settings
        // changes applied anyway.
        private static bool ModeTightenedAfterConfirmation(AgentMode before)
        {
            AgentMode live = CurrentAgentMode();
            return live == AgentMode.Ask ||
                   AgentModePolicy.IsTightened(before, live);
        }

        private void EnsureRequestScope(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var validator = RequestScopeValidator;
            if (validator == null) return;

            bool valid = false;
            try { valid = validator(); }
            catch { valid = false; }
            if (!valid)
                throw new OperationCanceledException("The active Office document changed while the AI request was running.", ct);
        }

        // Re-entrancy guard: plan steps execute through ExecuteAsync,
        // whose write path must never re-enter pending-plan execution
        // on a mismatch (that would recurse instead of repairing).
        private bool _executingPlanSteps;

        private async Task<ToolResult> ExecuteSubmitPlanAsync(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            var targets = adapter as Agent.IPlanTargetInspectionHost;
            string accepted;
            try { accepted = Execution.Submit(call.ArgumentsJson, adapter.Host,
                targets == null ? (Func<string,bool>)null : targets.CreationTargetExists); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return NotStarted("PLAN ERROR: " + ex.Message); }
            // OMNIX executes the accepted plan itself, step by step,
            // through the same governed write path (mode, confirmation,
            // skill gate, postconditions). The model no longer has to
            // call execute_office_capability itself (Ali photo root).
            // Plan-submit is a transition, never a terminal state.
            return await ExecutePendingPlanStepsAsync(accepted, adapter, ct)
                .ConfigureAwait(true);
        }

        private async Task<ToolResult> ExecutePendingPlanStepsAsync(
            string accepted, IHostAdapter adapter, CancellationToken ct)
        {
            var log = new System.Text.StringBuilder(accepted);
            int stage = 0, applied = 0, verified = 0, failed = 0;
            // Snapshot once: PendingStepCalls() shrinks as steps pass,
            // so re-reading it per stage mislabelled stage ranges and
            // cost O(n^2) on compiled plans.
            var pendingSteps = Execution.PendingStepCalls();
            bool wasExecuting = _executingPlanSteps;
            _executingPlanSteps = true;
            try
            {
                foreach (var step in pendingSteps)
                {
                    if (stage % 6 == 0) log.Append("\nSTAGE ").Append(stage / 6 + 1).Append(" (steps ").Append(stage + 1).Append("-").Append(Math.Min(stage + 6, pendingSteps.Count)).Append(")");
                    stage++;
                    ct.ThrowIfCancellationRequested();
                    var r = await ExecuteAsync(step, adapter, ct).ConfigureAwait(true);
                    log.Append("\nSTEP ").Append(step.Name).Append(": ")
                       .Append(r != null && r.Success ? "done" : "FAILED")
                       .Append(" — ").Append(r == null ? "" : r.ContentForModel);
                    if (r != null)
                    {
                        applied += Math.Max(r.AppliedWrites, r.Success && ToolNames.IsWriteTool(step.Name) ? 1 : 0);
                        verified += r.VerifiedWrites; // verified only when native postconditions passed; never inflate from apply success
                        failed += r.FailedWrites;
                    }
                    if (r == null || !r.Success)
                        return new ToolResult
                        {
                            Success = false, ContentForModel = log.ToString(),
                            // Earlier steps may already have applied:
                            // claiming not-started hid real writes from
                            // the duplicate breaker and gateway counts.
                            WriteNotStarted = applied == 0 && r != null && r.WriteNotStarted,
                            WriteCancelledByUser = r != null && r.WriteCancelledByUser,
                            SkillGateAutoLoaded = r != null && r.SkillGateAutoLoaded,
                            AppliedButUnverified = r != null && r.AppliedButUnverified,
                            AppliedWrites = applied, VerifiedWrites = verified,
                            FailedWrites = failed + (r != null && r.FailedWrites == 0 && !r.WriteNotStarted ? 1 : 0)
                        };
                    if (Execution.Complete) break;
                }
            }
            finally { _executingPlanSteps = wasExecuting; }
            // Complete with zero verified writes in this call is
            // only honest when nothing was pending (already verified
            // earlier); steps that ran but never verified must not
            // report success.
            bool planVerified = Execution.Complete &&
                (verified > 0 || pendingSteps.Count == 0);
            log.Append("\nPLAN ").Append(planVerified ? "COMPLETE — all steps executed and verified by OMNIX." : "INCOMPLETE — pending or unverified steps remain; inspect and repair.");
            return new ToolResult { Success = planVerified, ContentForModel = log.ToString(), AppliedWrites = applied, VerifiedWrites = verified, FailedWrites = failed + (planVerified ? 0 : 1), AppliedButUnverified = applied > verified };
        }

        private async Task<ToolResult> ExecuteVerificationAsync(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            var verifier = adapter as Agent.IPlanVerificationHost;
            if (verifier == null) return ToolResult.Fail("Native plan verification is unavailable.");
            NotifyOperation(call, "verify");
            string text = await Execution.VerifyAllAsync(verifier, ct, () => EnsureRequestScope(ct)).ConfigureAwait(true);
            return Execution.Complete ? ToolResult.Ok(text) : ToolResult.Fail(text);
        }

        private ToolResult ExecuteRead(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            EnsureRequestScope(ct);
            switch (call.Name)
            {
                case ToolNames.LoadSkill:
                    return ExecuteLoadSkill(call, adapter);
                case ToolNames.GetOfficeTemplate:
                    var templateArgs = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}");
                    return ToolResult.Ok(Agent.OfficePlaybooks.Template(templateArgs, adapter.Host));
                case ToolNames.SubmitExecutionPlan:
                    var targets=adapter as Agent.IPlanTargetInspectionHost;
                    try
                    {
                        return ToolResult.Ok(Execution.Submit(call.ArgumentsJson, adapter.Host,
                            targets==null?(Func<string,bool>)null:targets.CreationTargetExists));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // Plan validation/inspection failure: nothing was
                        // executed; must not consume breaker executed streaks.
                        return NotStarted("PLAN ERROR: " + ex.Message);
                    }
                case ToolNames.VerifyExecutionPlan:
            var verifier = adapter as Agent.IPlanVerificationHost;
                    if (verifier == null) return ToolResult.Fail("Native plan verification is unavailable.");
                    NotifyOperation(call, "verify");
                    return ToolResult.Ok(Execution.VerifyAll(verifier));
                case ToolNames.ListOmnixTools:
                    return ToolResult.Ok(ModelSelfAccess.ListTools(
                        ToolArguments.Parse(call.ArgumentsJson).Get("query", "")));
                case ToolNames.ReadOmnixSettings:
                    return ToolResult.Ok(ModelSelfAccess.ReadSettings(
                        Settings.SettingsManager.Instance.Settings,
                        id => Settings.SettingsManager.Instance.HasApiKey(id),
                        adapter.Host.ToString(),
                        SkillSelectionGetter != null ? SkillSelectionGetter() : null));
                case ToolNames.ReadOfficeAccess:
                {
                    var access = adapter as IOfficeAccessHost;
                    return ToolResult.Ok("confirmationHandlerAvailable=" + (WriteConfirmation != null) + "; " +
                        (access != null ? access.ReadOfficeAccess() : "accessInspection=not_supported; do not assume denied"));
                }
                case ToolNames.SearchConversation:
                    // Saved turns can quote document/website text; fence
                    // them like every other document-derived payload.
                    return ConversationSearch != null
                        ? ToolResult.Ok(UntrustedData.Wrap("CONVERSATION SEARCH RESULT",
                            ConversationSearch(ToolArguments.Parse(call.ArgumentsJson).Get("query", ""))))
                        : ToolResult.Fail("Conversation search is unavailable in this workspace.");
                case ToolNames.SearchOfficeReference:
                {
                    var args = ToolArguments.Parse(call.ArgumentsJson);
                    return ToolResult.Ok(Reference.OfficeReference.Search(args.Get("host", adapter.HostDisplayName), args.Get("query", ""), args.Integer("offset", 0, 0, 10000)));
                }
                case ToolNames.ListOfficeCapabilities:
                {
                    var capabilityHost = adapter as IOfficeCapabilityHost;
                    if (capabilityHost == null) return ToolResult.Fail("Capability catalog is unavailable for this host.");
                    var args = ToolArguments.Parse(call.ArgumentsJson);
                    string query = args.Get("query", "");
                    int offset = args.Integer("offset", 0, 0, 100000);
                    return ToolResult.Ok(capabilityHost.ListCapabilities(query, offset));
                }
                case ToolNames.ShowOfficeTool:
                {
                    // Governed exact-tab access: resolve tab+control (or an
                    // exact control/capability/tab query) in the Office map,
                    // activate that exact native tab through the real
                    // IRibbonUI, and return the wired execution path. The
                    // Ribbon button is never ExecuteMso-clicked; a non-exact
                    // query searches the map and activates nothing.
                    var args = ToolArguments.Parse(call.ArgumentsJson);
                    string tab = args.Get("tab", "");
                    string control = args.Get("control", "");
                    string query = args.Get("query", "");
                    var entry = OfficeRibbonMap.Resolve(adapter.Host, tab, control, query);
                    if (entry == null)
                    {
                        string needle = control.Length > 0 ? control : query;
                        var candidates = OfficeRibbonMap.Candidates(adapter.Host, needle);
                        if (candidates.Count > 1 && tab.Length == 0)
                        {
                            var lines = new System.Text.StringBuilder();
                            lines.AppendLine("ambiguousControl=" + needle +
                                "; nothing was activated. Re-call show_office_tool with the exact tab+control:");
                            foreach (var c in candidates)
                                lines.AppendLine(OfficeRibbonMap.Describe(c));
                            return ToolResult.Ok(lines.ToString());
                        }
                        return ToolResult.Ok(OfficeRibbonMap.Search(adapter.Host,
                            needle.Length > 0 ? needle : tab,
                            args.Integer("offset", 0, 0, 100000)));
                    }
                    string activation;
                    if (entry.TabIdMso.Length == 0)
                        activation = "tabActivated=false; reason=" + entry.Tab +
                            " is Backstage/contextual/optional and cannot be activated directly" +
                            (entry.Note.Length > 0 ? " (" + entry.Note + ")" : "");
                    else
                    {
                        var ribbon = adapter as IOfficeRibbonHost;
                        string error = null;
                        bool ok = ribbon != null &&
                            ribbon.TryActivateRibbonTab(entry.TabIdMso, out error);
                        activation = ok
                            ? "tabActivated=true; tab=" + entry.Tab +
                              "; tabIdMso=" + entry.TabIdMso +
                              " (real IRibbonUI.ActivateTabMso)"
                            : "tabActivated=false; tab=" + entry.Tab +
                              "; tabIdMso=" + entry.TabIdMso +
                              "; reason=" + (ribbon == null
                                  ? "host adapter has no Ribbon navigation"
                                  : error);
                    }
                    string next = entry.Wiring.Length == 0
                        ? "executionPath=none; status=" + entry.Status +
                          " - tell the user this control is not available through OMNIX and why; never invent a path"
                        : entry.Wiring.StartsWith("tool:", System.StringComparison.Ordinal)
                            ? "executionPath=call tool " + entry.Wiring.Substring(5) +
                              " with its schema arguments"
                            : "executionPath=call execute_office_capability {capability:<one of " +
                              entry.Wiring + ">, args:{...}} (exact args via list_office_capabilities); " +
                              "preview/confirmation follows the mode, high-risk always confirms";
                    NotifyOperation(call, "inspect");
                    return ToolResult.Ok(activation + "\n" +
                        OfficeRibbonMap.Describe(entry) + "\n" +
                        "controlClicked=false (no ExecuteMso, no simulated click; " +
                        "the wired Object Model operation is the real execution)\n" +
                        next + "\n" + OfficeRibbonMap.Governance);
                }
                case ToolNames.ReadDocumentMap:
                case ToolNames.ReadDocumentSection:
                {
                    var indexed = adapter as IIndexedHostAdapter;
                    if (indexed == null) return ToolResult.Fail("Structured navigation is unavailable for this host.");
                    var args = ToolArguments.Parse(call.ArgumentsJson);
                    EnsureRequestScope(ct);
                    string data = call.Name == ToolNames.ReadDocumentMap
                        ? indexed.ReadDocumentMap(args.Integer("offset", 0, 0, 1000000))
                        : indexed.ReadDocumentSection(args);
                    var readResult = ToolResult.Ok(
                        UntrustedData.Wrap("BOUNDED DOCUMENT NAVIGATION RESULT", data));
                    // Read-only source chip(s) for the exact section read, so
                    // Ask-mode answers are traceable to sheet/range, paragraph
                    // or slide. Derived from validated arguments only.
                    if (call.Name == ToolNames.ReadDocumentSection)
                    {
                        var cites = ReadOnlyCitations.Derive(
                            adapter.Host.ToString(), call.ArgumentsJson);
                        if (cites.Count > 0) readResult.Citations = cites;
                    }
                    return readResult;
                }
                case ToolNames.ReadSelection:
                {
                    EnsureRequestScope(ct);
                    string text = adapter.ReadSelection();
                    return ToolResult.Ok(UntrustedData.Wrap("READ_SELECTION RESULT", text));
                }
                case ToolNames.ReadDocument:
                case ToolNames.ReadPresentation:
                {
                    EnsureRequestScope(ct);
                    string text = adapter.ReadDocument(6000);
                    return ToolResult.Ok(UntrustedData.Wrap("READ_DOCUMENT RESULT", text));
                }
                case ToolNames.SearchDocument:
                {
                    var search = adapter as IDocumentSearchProvider;
                    if (search == null)
                        return ToolResult.Fail(
                            "search_document is unavailable for the active Office host.");
                    var searchArgs = ToolArguments.Parse(call.ArgumentsJson);
                    string query = DocumentSearchPolicy.NormalizeQuery(
                        searchArgs.Get("query", ""));
                    string queryError = DocumentSearchPolicy.QueryError(query);
                    if (queryError != null) return ToolResult.Fail(queryError);
                    int requested;
                    if (!int.TryParse(searchArgs.Get("max_results", ""),
                            out requested))
                        requested = DocumentSearchPolicy.ResultDefaultCount;
                    int maxResults = DocumentSearchPolicy.ClampResults(requested);
                    EnsureRequestScope(ct);
                    string text = search.SearchDocument(query, maxResults,
                        DocumentSearchPolicy.OutputMaxChars);
                    // Snippets are document content: fence them exactly like
                    // every other document-derived payload.
                    return ToolResult.Ok(UntrustedData.Wrap(
                        "SEARCH_DOCUMENT RESULT", text));
                }
                case ToolNames.CaptureChartAsImage:
                {
                    var args = ToolArguments.Parse(call.ArgumentsJson);
                    EnsureRequestScope(ct);
                    byte[] png = adapter.CaptureChartAsImage(args.Get("chart", ""));
                    if (png == null || png.Length == 0) return ToolResult.Fail("No chart found to capture.");
                    return VisionCaptureResult("Excel chart", call.Name, png);
                }
                case ToolNames.CaptureSlideAsImage:
                {
                    var args = ToolArguments.Parse(call.ArgumentsJson);
                    int slide = 0;
                    int.TryParse(args.Get("slide", "0"), out slide);
                    EnsureRequestScope(ct);
                    byte[] png = adapter.CaptureSlideAsImage(slide);
                    if (png == null || png.Length == 0) return ToolResult.Fail("No slide available to capture.");
                    return VisionCaptureResult("PowerPoint slide", call.Name, png);
                }
                case ToolNames.CaptureCurrentViewAsImage:
                {
                    EnsureRequestScope(ct);
                    byte[] png = adapter.CaptureCurrentViewAsImage();
                    if (png == null || png.Length == 0)
                        return ToolResult.Fail("The current Office view could not be captured as an image.");
                    return VisionCaptureResult(adapter.HostDisplayName + " current view/selection", call.Name, png);
                }
                default:
                    return ToolResult.Fail("Unhandled read tool: " + call.Name);
            }
        }

        private static ToolResult VisionCaptureResult(string source, string toolName, byte[] png)
        {
            string oversized = VisualLoop.OversizedCaptureMessage(
                png == null ? 0 : png.Length);
            if (oversized != null) return ToolResult.Fail(oversized);
            return new ToolResult
            {
                Success = true,
                ContentForModel = "OMNIX captured the " + source + ". The PNG attached to this tool-result message is the visual source; inspect it directly and combine it with the structured Office context. Do not claim to see anything outside this captured view.",
                UiNote = source + " captured for Vision",
                CapturedPng = png
            };
        }


        private async Task<ToolResult> ExecuteUpdateSettingsAsync(
            ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            EnsureRequestScope(ct);
            var settings = Settings.SettingsManager.Instance.Settings;
            string error;
            var change = ModelSelfAccess.Parse(call.ArgumentsJson, settings,
                adapter != null ? adapter.Host.ToString() : "", out error);
            if (change == null)
            {
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "parse_error", null, null,
                    "fields=none;errorChars=" + (error != null ? error.Length : 0));
                return NotStarted("SETTINGS ERROR: " + error);
            }
            if (WriteConfirmation == null)
            {
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "confirmation_unavailable", null, null,
                    "fields=" + string.Join(",", change.Fields.ToArray()));
                return NotStarted("Settings confirmation is unavailable; nothing was changed.");
            }
            var preview = new WritePreview
            {
                ToolName = call.Name,
                Title = Localization.Strings.IsPersian(settings.UiLanguage)
                    ? "تنظیمات OMNIX" : "OMNIX settings",
                ArgumentsJson = call.ArgumentsJson,
                Safety = WriteSafety.DestructiveExisting,
                SummaryEn = "Change OMNIX settings",
                SummaryFa = "تغییر تنظیمات OMNIX",
                DetailsEn = string.Join("\n", change.LinesEn.ToArray()),
                DetailsFa = string.Join("\n", change.LinesFa.ToArray()),
                Before = ModelSelfAccess.ReadSettings(settings,
                    id => Settings.SettingsManager.Instance.HasApiKey(id),
                    adapter != null ? adapter.Host.ToString() : "",
                    SkillSelectionGetter != null ? SkillSelectionGetter() : null),
                After = string.Join("\n", change.LinesEn.ToArray())
            };
            RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                "confirmation_shown", null, null,
                "fields=" + string.Join(",", change.Fields.ToArray()));
            ReportRequestPhase("confirmation_wait",
                "tool=" + call.Name,
                "confirmation · " + call.Name);
            bool confirmed;
            AgentMode modeBeforeSettingsConfirmation = CurrentAgentMode();
            try { using (AiGateway.UserWaitClock.Measure()) confirmed = await WriteConfirmation(preview, ct).ConfigureAwait(true); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "confirmation_exception", null, null, "type=" + ex.GetType().Name);
                ExitConfirmationWait(call.Name, false);
                return NotStarted("Settings confirmation failed; nothing was changed.");
            }
            EnsureRequestScope(ct);
            if (!confirmed ||
                ModeTightenedAfterConfirmation(modeBeforeSettingsConfirmation))
                ExitConfirmationWait(call.Name, false);
            else
                ExitConfirmationWait(call.Name, true);
            if (confirmed &&
                ModeTightenedAfterConfirmation(modeBeforeSettingsConfirmation))
            {
                RuntimeDiagnosticJournal.Event("agent_mode", call.Name,
                    "mode_tightened_after_confirmation", null, null,
                    "from=" + modeBeforeSettingsConfirmation);
                return CancelledByUser("The agent mode was tightened while the confirmation was open; settings were NOT changed.");
            }
            if (!confirmed)
            {
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "cancelled", null, null,
                    "fields=" + string.Join(",", change.Fields.ToArray()));
                return CancelledByUser(
                    "The user cancelled the OMNIX settings change. Do not retry without asking why.");
            }
            if (AgentModePolicy.IsToolBlocked(EffectiveMode(), call.Name))
                return NotStarted(AgentModePolicy.BlockedText(call.Name));
            // Settings may have tightened (another host/pane) while
            // the confirmation dialog was open: confirming a stale
            // preview must not undo that tightening. Re-read the
            // Before snapshot and refuse if it moved.
            string beforeNow = ModelSelfAccess.ReadSettings(settings,
                id => Settings.SettingsManager.Instance.HasApiKey(id),
                adapter != null ? adapter.Host.ToString() : "",
                SkillSelectionGetter != null ? SkillSelectionGetter() : null);
            bool staleSettingsConfirmation =
                !string.Equals(beforeNow, preview.Before,
                    StringComparison.Ordinal);
            if (staleSettingsConfirmation)
            {
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "changed_during_confirmation", null, null,
                    "fields=" + string.Join(",", change.Fields.ToArray()));
                return NotStarted(
                    "Settings changed while confirmation was open, so " +
                    "this change was not applied. Review the current " +
                    "settings and try again.");
            }
            // Snapshot everything Apply can touch: if persistence is
            // refused (corrupt/future-schema file, lock timeout) the
            // confirmed change must not stay live in this host while
            // disk/other hosts keep the old (possibly tightened)
            // values, and must not be reported as saved.
            var beforePendingProvider = settings.PendingProviderId;
            var beforePendingModel = settings.PendingModel;
            var beforeLanguage = settings.UiLanguage;
            var beforeMode = settings.AgentMode;
            var beforeDelay = settings.ExecutionStepDelayMs;
            var beforeTheme = settings.Theme;
            var beforePrivacy = settings.Privacy;
            var beforeTeaching = settings.ExecutionTeachingMode;
            var beforeVision = settings.VisionOverride;
            var beforeLocale = settings.BusinessLocale;
            string beforeSkill = SkillSelectionGetter != null
                ? SkillSelectionGetter() : null;
            ModelSelfAccess.Apply(change, settings, SkillSelectionSetter);
            Settings.SettingsManager.Instance.Save();
            if (!Settings.SettingsManager.Instance.LastSaveSucceeded)
            {
                settings.PendingProviderId = beforePendingProvider;
                settings.PendingModel = beforePendingModel;
                settings.UiLanguage = beforeLanguage;
                settings.AgentMode =
                    AgentModePolicy.MoreRestrictive(beforeMode,
                        Settings.SettingsManager.Instance.BaseAgentMode);
                settings.ExecutionStepDelayMs = beforeDelay;
                settings.Theme = beforeTheme;
                // Most restrictive of snapshot and disk base: a remote
                // tightening merged during the failed save survives.
                settings.Privacy = PrivacyRank(beforePrivacy) >=
                        PrivacyRank(Settings.SettingsManager.Instance.BasePrivacy)
                    ? beforePrivacy
                    : Settings.SettingsManager.Instance.BasePrivacy;
                settings.ExecutionTeachingMode = beforeTeaching;
                settings.VisionOverride =
                    beforeVision == VisionOverride.No ||
                    Settings.SettingsManager.Instance.BaseVisionOverride !=
                        VisionOverride.No
                        ? beforeVision
                        : VisionOverride.No;
                settings.BusinessLocale = beforeLocale;
                if (change.HasSkill && SkillSelectionSetter != null)
                    SkillSelectionSetter(beforeSkill);
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "save_failed_rolled_back", null, null,
                    "fields=" + string.Join(",", change.Fields.ToArray()));
                return NotStarted(
                    "Settings could not be saved (the settings file " +
                    "is locked or unreadable), so this change was " +
                    "not applied; nothing was applied or verified.");
            }
            RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                "applied", null, null,
                "fields=" + string.Join(",", change.Fields.ToArray()) +
                ";providerPending=" + (!string.IsNullOrWhiteSpace(settings.PendingProviderId)) +
                ";modePending=" + (!string.IsNullOrWhiteSpace(settings.PendingAgentMode)) +
                ";privacyPending=" + (!string.IsNullOrWhiteSpace(settings.PendingPrivacy)));
            if (!string.IsNullOrWhiteSpace(settings.PendingAgentMode) ||
                !string.IsNullOrWhiteSpace(settings.PendingPrivacy))
                RuntimeDiagnosticJournal.Event("settings_change", call.Name,
                    "loosening_deferred", null, null,
                    "mode=" + settings.AgentMode +
                    ";pendingMode=" + (settings.PendingAgentMode ?? "none") +
                    ";privacy=" + settings.Privacy +
                    ";pendingPrivacy=" + (settings.PendingPrivacy ?? "none"));
            // Counted applied+verified: the read-back of current
            // settings is in the result itself. Uncounted, the
            // gateway treated it as an unverified Office write and
            // trapped a settings-only success in plan verification
            // ("No execution plan exists") ending in failure.
            var settingsResult = ToolResult.Ok(
                "OMNIX settings updated after user confirmation: " +
                string.Join("; ", change.LinesEn.ToArray()) +
                ". Provider/model changes and any mode/privacy loosening apply at the next request, never mid-write. " +
                "Current settings: " + ModelSelfAccess.ReadSettings(settings,
                    id => Settings.SettingsManager.Instance.HasApiKey(id),
                    adapter != null ? adapter.Host.ToString() : "",
                    SkillSelectionGetter != null ? SkillSelectionGetter() : null));
            // Read back above from live settings: applied and verified.
            settingsResult.AppliedWrites = 1;
            settingsResult.VerifiedWrites = 1;
            return settingsResult;
        }

        private async Task<ToolResult> ExecuteWriteAsync(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            EnsureRequestScope(ct);

            // Bounded visual repair: after an automatic capture, safe layout
            // fixes (format_range autofit/wrap/alignment only) may run at most
            // MaxVisualRepairsPerRequest times, never the same fix+target twice.
            string visualFixKey = null;
            if (_visualCapturesUsed + _structuralChecksUsed > 0)
            {
                var keys = ArgumentKeys(call.ArgumentsJson);
                if (VisualLoop.IsSafeVisualRepair(call.Name, keys))
                {
                    visualFixKey = VisualLoop.FixKindOf(keys) + "|" + TargetDetail(call);
                    if (!VisualLoop.MayRepair(_visualRepairsUsed,
                            _visualFixesTried.Contains(visualFixKey), ct.IsCancellationRequested))
                    {
                        return new ToolResult
                        {
                            Success = false,
                            WriteNotStarted = true,
                            ContentForModel = "Visual repair budget exhausted (max " +
                                VisualLoop.MaxVisualRepairsPerRequest +
                                " safe layout fixes per request, no repeats). Stop repairing layout and report what remains."
                        };
                    }
                }
            }

            // Duplicate suppression: OMNIX already executed this exact
            // plan step itself; a model re-calling it must not mutate
            // a second time (CI NativeContractGatewayRegression:
            // "Contract path repeated or skipped mutation").
            bool duplicateVerified;
            if (call.Name != ToolNames.BuildDatabase &&
                Execution.IsExactAppliedStep(call, out duplicateVerified))
            {
                RuntimeDiagnosticJournal.Event("execution_plan",
                    call.Name, "duplicate_suppressed", null, null,
                    "stage=plan;rootCause=duplicate_applied_step;continued=true;verified=" +
                    duplicateVerified);
                return new ToolResult
                {
                    Success = duplicateVerified,
                    WriteNotStarted = true,
                    ContentForModel = duplicateVerified
                        ? "OMNIX already executed and verified this exact plan step itself. Do not repeat it; continue with the next step or finish."
                        : "OMNIX already applied this exact plan step itself but its postconditions have not passed. Do not repeat the identical write; inspect the target and repair with different arguments, retaining the original checks."
                };
            }
            // PLAN REQUIRED is a real gate for the no-plan case.
            // Auto-continue only after a fully verified plan: a distinct
            // further write appends a small segment instead of hitting
            // "plan already completed". With NO plan the gate stays a
            // real gate (PLAN REQUIRED, no preview, no mutation): the
            // gateway recovery prompts the model to submit a plan with
            // native checks, then OMNIX executes it itself. Auto-planning
            // an unplanned write with empty checks would bypass those
            // postconditions and the preview contract.
            string autoPlanError = null;
            if (Execution.Required && Execution.HasPlan && Execution.Complete &&
                call.Name != ToolNames.BuildDatabase)
            {
                try
                {
                    var autoArgs = OMNIX.Core.AiGateway.Http.ProviderProtocol
                        .ParseObjectBounded(call.ArgumentsJson ?? "{}");
                    var autoPlan = new Newtonsoft.Json.Linq.JObject
                    {
                        ["append"] = true,
                        ["steps"] = new Newtonsoft.Json.Linq.JArray
                        {
                            new Newtonsoft.Json.Linq.JObject
                            {
                                // Collision-proof: auto-(verified+1)
                                // could equal a model-authored step id
                                // and reject a legitimate next write.
                                ["id"] = "auto-" + Guid.NewGuid()
                                    .ToString("N").Substring(0, 8),
                                ["tool"] = call.Name,
                                ["args"] = autoArgs,
                                ["checks"] = new Newtonsoft.Json.Linq.JArray()
                            }
                        }
                    };
                    var targets = adapter as Agent.IPlanTargetInspectionHost;
                    Execution.Submit(autoPlan.ToString(
                        Newtonsoft.Json.Formatting.None), adapter.Host,
                        targets == null ? (Func<string,bool>)null
                            : targets.CreationTargetExists);
                    RuntimeDiagnosticJournal.Event("execution_plan",
                        call.Name, "auto_continue", null, null,
                        "stage=plan;step=auto-1;rootCause=plan_complete_segment;continued=true");
                }
                catch (Exception ex)
                {
                    // Keep the exact reason: returning a generic
                    // PLAN REQUIRED next made the model guess and
                    // burn rounds re-submitting the same bad plan.
                    autoPlanError = ex.Message;
                    RuntimeDiagnosticJournal.ExceptionEvent(
                        "execution_plan", call.Name, "auto_plan_failed",
                        null, ex);
                }
            }
            string rejection = Execution.BeforeWrite(call);
            if (rejection != null) {
                RuntimeDiagnosticJournal.Event("execution_plan_reject",call.Name,
                    rejection.StartsWith("PLAN REQUIRED",StringComparison.Ordinal)?"plan_required":"plan_mismatch",null,null,null);
                // Pending-step mismatch on a FRESH step (same tool
                // with drifted args, or a different tool entirely):
                // the accepted plan is the contract and OMNIX
                // executes it itself, so run the pending steps
                // deterministically now instead of rejecting the
                // model's differing call with no auto-repair and
                // burning rounds (pending-step mismatch dead end).
                // The model's differing call is NOT executed; success
                // still requires the plan's verified writes. A
                // started/applied step keeps repair semantics (it
                // may already have applied; never auto-replay it).
                // An exact repeat of the pending step never reaches
                // here: BeforeWrite accepts it and the duplicate
                // breaker suppresses exact repeats after execution.
                if (!_executingPlanSteps &&
                    rejection.StartsWith("Write differs",
                        StringComparison.Ordinal) &&
                    Execution.HasPlan && !Execution.Complete &&
                    !Execution.NextPendingStartedOrApplied)
                {
                    RuntimeDiagnosticJournal.Event("execution_plan",
                        call.Name, "auto_continue", null, null,
                        "stage=plan_mismatch;step=" +
                        (Execution.NextPendingStepId ?? "none") +
                        ";rootCause=pending_step_mismatch;continued=true");
                    return await ExecutePendingPlanStepsAsync(
                        "Your " + call.Name + " call differed from " +
                        "the next pending plan step (" +
                        (Execution.NextPendingStepId ?? "?") +
                        ") and was NOT executed. OMNIX executed the " +
                        "accepted plan itself instead.",
                        adapter, ct).ConfigureAwait(true);
                }
                string detail = rejection;
                if (rejection.StartsWith("PLAN REQUIRED",
                        StringComparison.Ordinal))
                    detail += " Recovery: call submit_execution_plan " +
                        "NOW with one step per write (exact tool, exact " +
                        "args, native checks on the exact sheet/address " +
                        "or slide/paragraph). OMNIX executes the " +
                        "accepted plan itself; do not re-call the write " +
                        "directly and do not answer with text. " +
                        Execution.NextAction();
                if (!string.IsNullOrEmpty(autoPlanError))
                    detail += " Exact auto-plan rejection: " +
                        autoPlanError + " " + Execution.NextAction();
                return new ToolResult { Success = false, ContentForModel = detail, WriteNotStarted = true };
            }
            WritePreview preview;
            long previewTimer = RuntimeDiagnosticJournal.StartTimer();
            RuntimeDiagnosticJournal.Event("write_preview_start", call.Name, "start", null, null, null);
            try
            {
                preview = adapter.PrepareWrite(call.Name, call.ArgumentsJson);
                // General preview-diff floor: every write preview carries a
                // deterministic target (chips + label) even when the adapter
                // did not refine it from live COM state.
                if (preview != null && (preview.Citations == null || preview.Citations.Count == 0))
                {
                    var derived = WriteTargeting.Derive(adapter.Host.ToString(), call.Name, call.ArgumentsJson);
                    if (derived.Citations.Count > 0) preview.Citations = derived.Citations;
                    if (string.IsNullOrEmpty(preview.TargetLabel)) preview.TargetLabel = derived.Label;
                }
                if (preview != null)
                {
                    // Never downgrade an adapter-classified destructive
                    // preview, and evidence-only (irreversible) writes
                    // are destructive by definition.
                    if (AgentModePolicy.IsHighRisk(call.Name, call.ArgumentsJson) ||
                        ConfirmationPresentation.IsEvidenceOnly(preview))
                        preview.Safety = WriteSafety.DestructiveExisting;
                    // Fill each language independently: an adapter that
                    // supplied only the Persian text must not have it
                    // overwritten by the English fallback (and vice
                    // versa). The fa summary falls back to the fa
                    // title, never the English phrase title.
                    if (string.IsNullOrEmpty(preview.SummaryEn))
                        preview.SummaryEn = !string.IsNullOrEmpty(preview.TargetLabel)
                            ? preview.TargetLabel : (preview.Title ?? call.Name);
                    if (string.IsNullOrEmpty(preview.SummaryFa))
                        preview.SummaryFa = !string.IsNullOrEmpty(preview.TitleFa)
                            ? preview.TitleFa
                            : !string.IsNullOrEmpty(preview.TargetLabel)
                                ? preview.TargetLabel : call.Name;
                    if (string.IsNullOrEmpty(preview.DetailsEn))
                        preview.DetailsEn = "Before: " + (preview.Before ?? "") +
                            "\nAfter — exact changes:\n" + (preview.After ?? "");
                    if (string.IsNullOrEmpty(preview.DetailsFa))
                        preview.DetailsFa = "قبل: " + (preview.Before ?? "") +
                            "\nبعد — تغییرات دقیق:\n" + (preview.After ?? "");
                    // Evidence-only: visible irreversible warning in
                    // the summary before any confirmation is shown.
                    ConfirmationPresentation.ApplyIrreversibleWarning(preview);
                }
                RuntimeDiagnosticJournal.Event("write_preview_end", call.Name, "success",
                    RuntimeDiagnosticJournal.ElapsedMs(previewTimer), null, null);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Any preview failure (invalid args, existing sheet,
                // read-only/protected workbook, unsupported capability)
                // happens before apply: not-started, never an executed
                // failure feeding the duplicate breaker.
                var omnix = ex as OmnixException;
                RuntimeDiagnosticJournal.Event("write_preview_end", call.Name, "error",
                    RuntimeDiagnosticJournal.ElapsedMs(previewTimer),
                    omnix != null ? (ErrorCode?)omnix.Code : null,
                    "type=" + ex.GetType().Name);
                return NotStarted("PREVIEW ERROR" +
                    (omnix != null ? " [" + omnix.Code + "]" : "") +
                    ": " + ex.Message + " Nothing was applied.");
            }

            // The active Office document may have changed while PrepareWrite inspected it.
            EnsureRequestScope(ct);
            NotifyOperation(call, "preview");
            Reveal(adapter, call, OfficeExecutionStage.Preview);

            if (WriteConfirmation == null)
            {
                RuntimeDiagnosticJournal.Event("write_confirmation", call.Name, "handler_unavailable", null, null, null);
                return NotStarted("Write confirmation dialog is unavailable; change was NOT applied.");
            }

            // Preview-substituted arguments are revalidated before
            // any confirmation is trusted: same tool identity, valid
            // JSON object, and risk recomputed on the SUBSTITUTED
            // args (an adapter refinement must not smuggle a
            // high-risk write through a routine preview).
            if (preview != null &&
                !string.IsNullOrEmpty(preview.ToolName) &&
                !string.Equals(preview.ToolName, call.Name,
                    StringComparison.Ordinal))
                return NotStarted("PREVIEW ERROR: preview tool identity " +
                    "does not match the requested tool; nothing was applied.");
            string previewArguments = preview != null &&
                !string.IsNullOrWhiteSpace(preview.ArgumentsJson)
                ? preview.ArgumentsJson : call.ArgumentsJson;
            try
            {
                OMNIX.Core.AiGateway.Http.ProviderProtocol
                    .ParseObjectBounded(previewArguments ?? "{}");
            }
            catch (Exception)
            {
                return NotStarted("PREVIEW ERROR: substituted preview " +
                    "arguments are not a valid JSON object; nothing " +
                    "was applied.");
            }
            bool substitutedHighRisk = AgentModePolicy.IsHighRisk(
                call.Name, previewArguments);
            if (substitutedHighRisk && preview != null)
                preview.Safety = WriteSafety.DestructiveExisting;

            AgentMode modeBeforeConfirmation = EffectiveMode();
            bool confirmed;
            AgentMode confirmationMode = EffectiveMode();
            long confirmationTimer = RuntimeDiagnosticJournal.StartTimer();
            RuntimeDiagnosticJournal.Event("write_confirmation", call.Name, "shown", null, null, null);
            // Activity must say confirmation_wait while the user
            // decides (only the database path reported it before;
            // ordinary writes looked like provider waiting).
            ReportRequestPhase("confirmation_wait",
                "tool=" + call.Name,
                "confirmation · " + call.Name);
            try
            {
                using (AiGateway.UserWaitClock.Measure())
                    confirmed = await WriteConfirmation(preview, ct).ConfigureAwait(true);
                RuntimeDiagnosticJournal.Event("write_confirmation", call.Name,
                    confirmed ? "approved" : "cancelled",
                    RuntimeDiagnosticJournal.ElapsedMs(confirmationTimer), null, null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("write_confirmation", call.Name, "exception",
                    RuntimeDiagnosticJournal.ElapsedMs(confirmationTimer), null,
                    "type=" + ex.GetType().Name);
                Logger.Error("ui", "Write confirmation handler failed", ex);
                ExitConfirmationWait(call.Name, false);
                return NotStarted("CONFIRMATION UNAVAILABLE: the confirmation UI failed (" +
                    ex.GetType().Name + "); the user did not cancel and nothing was applied. " +
                    "Tell the user to retry; do not claim they cancelled.");
            }

            // Confirmation can be modal and long-lived. Re-check cancellation/scope immediately
            // before any mutation so a document switch cannot redirect an approved old preview.
            EnsureRequestScope(ct);
            ExitConfirmationWait(call.Name,
                confirmed &&
                !ModeTightenedAfterConfirmation(modeBeforeConfirmation));
            if (confirmed && ModeTightenedAfterConfirmation(modeBeforeConfirmation))
            {
                RuntimeDiagnosticJournal.Event("agent_mode", call.Name,
                    "mode_tightened_after_confirmation", null, null,
                    "from=" + modeBeforeConfirmation);
                return CancelledByUser("The agent mode was tightened while the confirmation was open; the change was NOT applied. Ask the user to confirm again under the current mode.");
            }

            if (!confirmed)
            {
                return CancelledByUser("The user reviewed the preview and CANCELLED the change. Do not retry the same write without asking why.");
            }

            EnsureRequestScope(ct);
            if (AgentModePolicy.IsToolBlocked(EffectiveMode(), call.Name))
                return NotStarted(AgentModePolicy.BlockedText(call.Name));
            // Mode tightened during confirmation (Full access ->
            // Plan): an auto-approval granted under the looser mode
            // is stale. Re-confirm under the tightened mode; Ask is
            // already blocked above.
            if (AgentModePolicy.MoreRestrictive(modeBeforeConfirmation,
                    EffectiveMode()) != modeBeforeConfirmation)
            {
                RuntimeDiagnosticJournal.Event("write_confirmation",
                    call.Name, "mode_tightened_reconfirm", null, null,
                    "from=" + modeBeforeConfirmation +
                    ";to=" + EffectiveMode());
                bool reconfirmed;
                ReportRequestPhase("confirmation_wait",
                    "tool=" + call.Name + ";reconfirm=mode_tightened",
                    "confirmation · " + call.Name);
                try
                {
                    reconfirmed = await WriteConfirmation(preview, ct)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception)
                {
                    return NotStarted("CONFIRMATION UNAVAILABLE: mode " +
                        "tightened during confirmation and re-confirmation " +
                        "failed; nothing was applied.");
                }
                EnsureRequestScope(ct);
                if (!reconfirmed)
                    return CancelledByUser("The user reviewed the preview and CANCELLED the change after the mode tightened. Do not retry the same write without asking why.");
                if (AgentModePolicy.IsToolBlocked(EffectiveMode(), call.Name))
                    return NotStarted(AgentModePolicy.BlockedText(call.Name));
            }
            string applyArguments = previewArguments;
            NotifyOperation(call, "apply");
            Reveal(adapter, new ToolCall { Name = call.Name, ArgumentsJson = applyArguments }, OfficeExecutionStage.Apply);
            // Yield to Office/WPF so the real selection/reveal can paint and Stop can run.
            await PaceAsync(adapter, ct).ConfigureAwait(true);
            EnsureRequestScope(ct);
            // Tightening Edit->Plan during confirmation/pace voids an
            // auto-apply approval: Plan requires a preview the user
            // never saw for this write.
            if (AgentModePolicy.IsToolBlocked(EffectiveMode(), call.Name))
                return NotStarted(AgentModePolicy.BlockedText(call.Name));
            if (!AgentModePolicy.ConfirmationStillValid(confirmationMode,
                    EffectiveMode(), call.Name, applyArguments))
            {
                RuntimeDiagnosticJournal.Event("agent_mode", call.Name,
                    "mode_tightened_during_pace", null, null,
                    "from=" + confirmationMode);
                return NotStarted("MODE TIGHTENED: the mode switched to Plan before this write applied, so it needs a preview confirmation first. Nothing was applied; ask the user to retry so the preview can be shown.");
            }
            long applyTimer = RuntimeDiagnosticJournal.StartTimer();
            RuntimeDiagnosticJournal.Event("write_apply_start", call.Name, "start", null, null, null);
            try
            {
                Execution.MarkApplying();
                adapter.ApplyWrite(call.Name, applyArguments);
                if (visualFixKey != null)
                {
                    _visualRepairsUsed++;
                    _visualFixesTried.Add(visualFixKey);
                }
                RuntimeDiagnosticJournal.Event("write_apply_end", call.Name, "success",
                    RuntimeDiagnosticJournal.ElapsedMs(applyTimer), null, null);
            }
            catch (OperationCanceledException)
            {
                // Stop/scope loss is a request boundary, never a
                // partial-apply tool error.
                throw;
            }
            catch (Exception ex)
            {
                // Partial-COM failure: the apply threw part-way, so some
                // or all of the change may already be in the document.
                // Journal it (guard-safe snapshot only — see
                // JournalSnapshot.ForPartialFailure) and surface it to
                // the pane before rethrowing, exactly like a partial
                // database build. Before this, a half-applied
                // insert_slide/paragraph.write left no journal trace
                // and the model was told only "TOOL ERROR", inviting a
                // duplicate replay.
                if (visualFixKey != null)
                {
                    _visualRepairsUsed++;
                    _visualFixesTried.Add(visualFixKey);
                }
                var omnix = ex as OmnixException;
                if (omnix != null)
                    RuntimeDiagnosticJournal.Event("write_apply_end", call.Name, "omnix_error",
                        RuntimeDiagnosticJournal.ElapsedMs(applyTimer), omnix.Code, null);
                else
                    RuntimeDiagnosticJournal.ExceptionEvent("write_apply_end", call.Name, "exception",
                        RuntimeDiagnosticJournal.ElapsedMs(applyTimer), ex);
                string partialNote = "PARTIAL APPLY: " + call.Name +
                    " failed during apply (" + ex.Message + "). Some or all of the change " +
                    "may already be in the document. " +
                    "Inspect the exact target before retrying; do not replay an additive " +
                    "write (slide/paragraph/table creation) or it will duplicate content.";
                var partialEntry = JournalApplied(adapter, call.Name, applyArguments,
                    preview, null, null, partialNote);
                // Never claim journalled when the append failed.
                partialNote += partialEntry != null && partialEntry.Persisted
                    ? " It was recorded in the undo journal."
                    : " WARNING: it was NOT journalled (journal save " +
                      "failed); Reject is unavailable after restart.";
                // Return counted applied-failure, never rethrow:
                // the dispatch catch converted the throw to a
                // zero-count Fail, so the gateway classified it
                // ExecutedFailure and the duplicate breaker allowed
                // an identical replay of an additive write that had
                // already partially landed (duplicate slide/rows).
                // ResultObserver fires once at dispatch for the
                // returned result.
                return new ToolResult
                {
                    Success = false,
                    ContentForModel = (omnix != null
                        ? "TOOL ERROR [" + omnix.Code + "]: " + omnix.Message + " "
                        : "") + partialNote,
                    Citations = preview.Citations,
                    JournalEntry = partialEntry,
                    AppliedWrites = 1,
                    VerifiedWrites = 0,
                    FailedWrites = 1,
                    AppliedButUnverified = true
                };
            }
            // Undo journal (P3), recorded before verification so Stop/scope loss cannot lose it: every applied write is journalled with its
            // before/after preview, exact target citations and the
            // before-snapshot captured at preview time, for per-change
            // accept/reject in the pane. Journal failure never fails the write.
            var entry = JournalApplied(adapter, call.Name, applyArguments, preview, null, null);
            NotifyOperation(call, "verify");
            Reveal(adapter, new ToolCall { Name = call.Name, ArgumentsJson = applyArguments }, OfficeExecutionStage.Verify);
            await PaceAsync(adapter, ct).ConfigureAwait(true);
            string hint = call.Name == ToolNames.CreateDataTable
                ? "New worksheet and data table created; headers, cell values and row count verified. To reverse this operation, delete the new worksheet; native Ctrl+Z is not guaranteed."
                : call.Name == ToolNames.ExecuteOfficeCapability
                    ? "Office capability applied through the active host's validated Object Model implementation."
                    : Localization.Strings.T("S.Tools.Applied");
            var verifier = adapter as Agent.IPlanVerificationHost;
            string verification = verifier != null ? await Execution.AfterWriteAsync(verifier, ct, () => EnsureRequestScope(ct)).ConfigureAwait(true) : "";
            string citationLine = preview.Citations != null && preview.Citations.Count > 0
                ? "\nExact target: " + string.Join(", ",
                    preview.Citations.Select(c => c.Format(false)).ToArray()) +
                  ". Quote this exact citation; do not invent an address."
                : "";
            bool postconditionsFailed = verification != null &&
                verification.IndexOf("POSTCONDITIONS FAILED", StringComparison.Ordinal) >= 0;
            // Verified ONLY when native postconditions actually ran
            // and passed. With no plan/verifier (verification=="")
            // the write is applied-but-unverified: counting it as
            // verified made the gateway skip its bounded read-back
            // repair and accept final text unverified
            // (VerificationEnforcementRegression: provider.Calls
            // stopped at 2 instead of the bounded 4).
            bool postconditionsPassed = verification != null &&
                verification.IndexOf("POSTCONDITIONS PASSED", StringComparison.Ordinal) >= 0;
            string journalWarning = entry != null && entry.Persisted
                ? ""
                : "\nWARNING: this change was NOT journalled (journal " +
                  "save failed); Accept/Reject review is unavailable " +
                  "after restart. Tell the user.";
            var applied = postconditionsFailed
                ? ToolResult.Fail("CHANGE APPLIED, POSTCONDITIONS FAILED. " + hint + citationLine + "\n" + verification + journalWarning)
                : ToolResult.Ok("CHANGE APPLIED. " + hint + citationLine + "\n" + verification +
                    (postconditionsPassed ? "" :
                        "\nNot yet verified: read back the affected Office state before claiming completion.") +
                    journalWarning, hint);
            applied.AppliedWrites = 1;
            applied.VerifiedWrites = postconditionsPassed ? 1 : 0;
            applied.FailedWrites = postconditionsFailed ? 1 : 0;
            applied.AppliedButUnverified = !postconditionsPassed;
            applied.Citations = preview.Citations;
            applied.JournalEntry = entry;
            return applied;
        }



        // Lane D: every action live with expected/actual.
        // Expected is the exact tool + arguments intent; actual
        // is the result the model/user got. Redaction/caps live
        // in the journal + BugMonitor.
        private static void RecordActionResult(ToolCall call,
            string status, string actual)
        {
            try
            {
                if (call == null) return;
                RuntimeDiagnosticJournal.ActionResult(call.Name,
                    status,
                    call.Name + " " +
                        (call.ArgumentsJson ?? "{}"),
                    actual,
                    "hostAction=true");
            }
            catch { }
        }

        private static void RecordFormulasFromArguments(
            ToolCall call)
        {
            try
            {
                if (call == null ||
                    string.IsNullOrEmpty(call.ArgumentsJson))
                    return;
                JToken args = JToken.Parse(call.ArgumentsJson);
                RecordFormulas(args, null,
                    "tool=" + call.Name);
            }
            catch { }
        }

        // Every distinct formula text in a stage/tool argument
        // tree, with sheet/address when the node carries them.
        // Row formulas differ per row and each distinct text is
        // recorded once per stage/action with its occurrence
        // count, so the monitor proves exactly what was written
        // without one event per cell.
        internal static void RecordFormulas(JToken token,
            string sheet, string detailPrefix)
        {
            try
            {
                var found = new Dictionary<string, int>(
                    StringComparer.Ordinal);
                var where = new Dictionary<string, string>(
                    StringComparer.Ordinal);
                CollectFormulas(token, sheet, found, where);
                foreach (var pair in found)
                {
                    string at;
                    where.TryGetValue(pair.Key, out at);
                    RuntimeDiagnosticJournal.FormulaWritten(
                        pair.Key,
                        (detailPrefix ?? "") +
                        (string.IsNullOrEmpty(at)
                            ? "" : ";" + at) +
                        ";occurrences=" + pair.Value);
                }
            }
            catch { }
        }

        private static void CollectFormulas(JToken token,
            string sheet, Dictionary<string, int> found,
            Dictionary<string, string> where)
        {
            if (token == null) return;
            var obj = token as JObject;
            if (obj != null)
            {
                string localSheet = sheet;
                JToken sheetToken = obj["sheet"];
                if (sheetToken != null &&
                    sheetToken.Type == JTokenType.String &&
                    !string.IsNullOrEmpty((string)sheetToken))
                    localSheet = (string)sheetToken;
                JToken formulaToken = obj["formula"];
                if (formulaToken != null &&
                    formulaToken.Type == JTokenType.String)
                {
                    string formula = (string)formulaToken;
                    if (!string.IsNullOrEmpty(formula))
                    {
                        int n;
                        found.TryGetValue(formula, out n);
                        found[formula] = n + 1;
                        if (!where.ContainsKey(formula))
                        {
                            string address = obj["address"] !=
                                    null &&
                                obj["address"].Type ==
                                    JTokenType.String
                                ? (string)obj["address"]
                                : null;
                            where[formula] =
                                (string.IsNullOrEmpty(
                                    localSheet)
                                    ? "" : "sheet=" +
                                        localSheet) +
                                (string.IsNullOrEmpty(address)
                                    ? "" : (string.IsNullOrEmpty(
                                        localSheet)
                                        ? "" : ";") +
                                        "address=" + address);
                        }
                    }
                }
                foreach (JProperty prop in obj.Properties())
                    CollectFormulas(prop.Value, localSheet,
                        found, where);
                return;
            }
            var arr = token as JArray;
            if (arr != null)
                foreach (JToken item in arr)
                    CollectFormulas(item, sheet, found, where);
        }

        /// <summary>
        /// build_database: the model supplies a template name or a compact spec;
        /// deterministic code validates, compiles and executes the whole database
        /// in visible stages. One preview/confirmation for the entire build, then
        /// each compiled stage crosses the same plan/postcondition machinery as a
        /// model-authored write. Spec errors return precise repair hints and no
        /// write is started, so the model can fix and retry.
        /// </summary>
        private async Task<ToolResult> ExecuteDatabaseAsync(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            // Lane D: no-drop monitor build session for the whole
            // build (nested inside the gateway session when the
            // intent was predicted there).
            using (BugMonitor.BeginBuildSession(
                "build_database"))
            {
                return await ExecuteDatabaseCoreAsync(call,
                    adapter, ct).ConfigureAwait(true);
            }
        }

        private async Task<ToolResult> ExecuteDatabaseCoreAsync(ToolCall call, IHostAdapter adapter, CancellationToken ct)
        {
            EnsureRequestScope(ct);
            if (adapter.Host != HostType.Excel)
                return SpecFailureCharged(call, "build_database works in Excel. In " + adapter.HostDisplayName +
                    " explain that the database must be built in Excel, or build a document/presentation instead.");
            // Code-generated deterministic builds are not model spec
            // attempts: a weak model that burned its budget must not
            // block the rescue build (Ali bug file: nothing built).
            if (_specRetryBudget.Exhausted && !call.DeterministicRescue)
                return SpecFailure(_specRetryBudget.ExhaustedText());

            JObject args;
            try { args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}"); }
            catch { return SpecFailureCharged(call, "build_database arguments must be one JSON object: {\"template\":\"school\"} or {\"spec\":{...}}."); }

            List<string> errors;
            DatabaseSpec spec;
            // {"template":{"name":"school"}} / {"template":123}
            // threw InvalidCastException from the (string) cast
            // instead of a repair hint the model can act on.
            var templateToken = args["template"];
            if (templateToken != null &&
                templateToken.Type != JTokenType.Null &&
                templateToken.Type != JTokenType.String)
                return SpecFailure("SPEC ERRORS:\n- template must be a " +
                    "JSON string such as \"fuel_station\", or omit it " +
                    "and send {\"spec\":{...}}.");
            string template = templateToken == null ||
                templateToken.Type == JTokenType.Null
                ? null : (string)templateToken;
            if (!string.IsNullOrWhiteSpace(template))
            {
                // Intent cross-check: a weak model can pick a valid but
                // wrong template (shop for تانگ تیل). The user's own words
                // are deterministic evidence — reject with a repair hint
                // before anything is previewed or built.
                string mismatch = AfghanIntent.TemplateMismatch(
                    Execution.OriginalRequest, template);
                if (mismatch != null)
                {
                    if (!call.DeterministicRescue)
                        _specRetryBudget.TryConsume();
                    return SpecFailure("SPEC ERRORS (attempt " + _specRetryBudget.Used +
                        "/" + SpecRetryBudget.MaxAttempts + "):\n- " + mismatch);
                }
                // Learning consumption: pack defaults fill only parameters
                // the model/user did not supply (validated in the advisor).
                try { LearningService.OpenDefault().ApplyTemplateDefaults(args, template); }
                catch { }
                spec = DatabaseTemplates.Load(template, args, out errors);
            }
            else if (args["spec"] is JObject)
            {
                errors = new List<string>();
                spec = DatabaseSpecParser.Parse((JObject)args["spec"], errors);
            }
            else
            {
                return SpecFailureCharged(call, "build_database needs either {\"template\":\"school|clinic|attendance_payroll|shop\"} " +
                    "or {\"spec\":{...}}. " + DatabaseTemplates.PromptSection());
            }
            if (spec == null)
            {
                if (!call.DeterministicRescue)
                    _specRetryBudget.TryConsume();
                // Deterministic fallback: the model exhausted its spec
                // attempts, but the user's words clearly name a known
                // domain. Build that template through the same preview/
                // confirmation instead of dead-ending the user.
                if (_specRetryBudget.Exhausted && !call.DeterministicRescue &&
                    Settings.FeatureFlagGate.IsEnabled(
                        Settings.SettingsManager.Instance.Settings,
                        Settings.FeatureFlag.DeterministicBuild))
                {
                    // Template, novel compose or generic: the user's
                    // database request still builds deterministically
                    // after the model exhausted its spec attempts.
                    DeterministicBuild fallbackBuild; string fallbackGuard;
                    bool persianFallback = Localization.Strings.IsPersian(
                        Settings.SettingsManager.Instance.Settings.UiLanguage);
                    if (DeterministicFallback.TryResolveBuild(
                            Execution.OriginalRequest, null,
                            persianFallback, true,
                            out fallbackBuild, out fallbackGuard))
                    {
                        List<string> fallbackErrors;
                        if (fallbackBuild.Kind == "template")
                        {
                            try { LearningService.OpenDefault().ApplyTemplateDefaults(args, fallbackBuild.Template); }
                            catch { }
                            var fallbackSpec = DatabaseTemplates.Load(
                                fallbackBuild.Template, args, out fallbackErrors);
                            if (fallbackSpec != null)
                            {
                                template = fallbackBuild.Template;
                                spec = fallbackSpec;
                            }
                        }
                        else
                        {
                            fallbackErrors = new List<string>();
                            var fallbackSpec = DatabaseSpecParser.Parse(
                                (JObject)fallbackBuild.Args["spec"],
                                fallbackErrors);
                            if (fallbackSpec != null) spec = fallbackSpec;
                        }
                        if (spec != null)
                            RuntimeDiagnosticJournal.Event(
                                "deterministic_fallback",
                                ToolNames.BuildDatabase,
                                "spec_exhausted_rescue", null, null,
                                "kind=" + fallbackBuild.Kind +
                                ";template=" + fallbackBuild.Label);
                    }
                }
                if (spec == null)
                {
                    // Learning consumption: a proven shape for the user's
                    // own domain guides the retry (structure only).
                    string learningHint = "";
                    try
                    {
                        var advice = LearningService.OpenDefault()
                            .AdviseForRequest(Execution.OriginalRequest);
                        if (advice != null) learningHint = "\n" + advice.Text;
                    }
                    catch { }
                    return SpecFailure("SPEC ERRORS (attempt " + _specRetryBudget.Used + "/" +
                        SpecRetryBudget.MaxAttempts + "; fix each one and call build_database again):\n- " +
                        string.Join("\n- ", errors) + learningHint +
                        (_specRetryBudget.Exhausted ? "\n" + _specRetryBudget.ExhaustedText() : ""));
                }
            }

            var suffixToken = args["sheetSuffix"];
            if (suffixToken != null &&
                suffixToken.Type != JTokenType.Null &&
                suffixToken.Type != JTokenType.String)
                return SpecFailure("sheetSuffix must be a JSON string.");
            string suffix = suffixToken == null ||
                suffixToken.Type == JTokenType.Null
                ? null : ((string)suffixToken).TrimEnd();
            if (!string.IsNullOrWhiteSpace(suffix))
            {
                if (suffix.Length > 8 || suffix.Any(char.IsControl))
                    return SpecFailureCharged(call, "sheetSuffix must be at most 8 characters.");
                foreach (var entity in spec.Entities) entity.Sheet = TruncateSheet(entity.Sheet, suffix);
                if (spec.Summary != null) spec.Summary.Sheet = TruncateSheet(spec.Summary.Sheet, suffix);
                // Length/control was the only gate: " [x]", "/2026",
                // " '" or a bidi override built invalid sheet names
                // discovered mid-build, and a suffix could rename a
                // sheet to Excel's reserved "History". Validate the
                // resulting names exactly as spec sheets are
                // validated, before any preview or write.
                var suffixed = spec.Entities.Select(e => e.Sheet).ToList();
                if (spec.Summary != null) suffixed.Add(spec.Summary.Sheet);
                foreach (string sheet in suffixed)
                    if (!DatabaseSpecParser.IsValidSheetName(sheet) ||
                        string.Equals(sheet, "History",
                            StringComparison.OrdinalIgnoreCase))
                        return SpecFailure("sheetSuffix \"" + suffix +
                            "\" makes the sheet name \"" + sheet +
                            "\" invalid (1-31 chars, none of : \\ / ? * [ ] |, " +
                            "no trailing apostrophe, not \"History\"). " +
                            "Use a plain suffix such as \" 2026\".");
            }

            var inspector = adapter as Agent.IPlanTargetInspectionHost;
            // Collision: previous partial attempt may leave template
            // sheets. Never overwrite, never dead-end rescue: auto
            // suffix 2..9 until all new sheet names are free.
            var originalSheets = spec.Entities.Select(e => e.Sheet).ToList();
            string originalSummary = spec.Summary != null ? spec.Summary.Sheet : null;
            CompiledDatabasePlan plan = null;
            for (int attempt = 1; attempt <= 9; attempt++)
            {
                string auto = attempt == 1 ? "" : " " + attempt;
                for (int i = 0; i < spec.Entities.Count; i++)
                    spec.Entities[i].Sheet = TruncateSheet(originalSheets[i], auto);
                if (spec.Summary != null)
                    spec.Summary.Sheet = TruncateSheet(originalSummary, auto);
                try { plan = DatabaseCompiler.Compile(spec, auto); }
                catch (ArgumentException ex) { return SpecFailureCharged(call, "SPEC ERRORS:\n- " + ex.Message); }
                try
                {
                    if (inspector == null ||
                        !plan.Sheets.Any(s => inspector.CreationTargetExists(s)))
                        break;
                    if (attempt == 9)
                        return SpecFailureCharged(call, "Creation destinations already exist for suffixes 1-9. Existing data was not overwritten.");
                    RuntimeDiagnosticJournal.Event("database_apply",
                        ToolNames.BuildDatabase, "sheet_collision_auto_suffix",
                        null, null, "nextSuffix=" + (attempt + 1));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    return NotStarted("PREVIEW ERROR: " + ex.Message + " Nothing was applied.");
                }
            }

            if (plan.Sheets.Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count() != plan.Sheets.Count)
                return SpecFailureCharged(call, "SPEC ERRORS:\n- Sheet names collide after suffixing/truncation: " +
                    string.Join(", ", plan.Sheets.ToArray()) +
                    ". Rename an entity sheet or use a different sheetSuffix.");
            var diff = BuildPreviewDiff.Build(spec, plan);
            var preview = new WritePreview
            {
                ToolName = ToolNames.BuildDatabase,
                Title = spec.Title,
                Before = spec.IsPersian
                    ? "شیت‌های موجود دست‌نخورده می‌مانند."
                    : "Existing worksheets remain unchanged.",
                After = DatabaseCompiler.PreviewText(spec, plan) + LearningPreviewNote(spec, template),
                ArgumentsJson = call.ArgumentsJson,
                Diff = diff,
                // Deterministic compiler creates NEW sheets only and never
                // touches existing data: safe inline composer confirmation.
                Safety = WriteSafety.SafeNewSheets,
                TargetLabel = string.Join(", ", plan.Sheets),
                JournalSnapshot = new JournalSnapshot
                {
                    Kind = JournalRevertKind.ExcelNewSheets,
                    Sheets = plan.Sheets.ToList(),
                    SheetMarkers = JournalSnapshot.SheetMarkersFor(
                        plan.Sheets.ToList())
                },
                SummaryFa = diff.SummaryText(true),
                SummaryEn = diff.SummaryText(false),
                DetailsFa = diff.ToText(true),
                DetailsEn = diff.ToText(false)
            };

            EnsureRequestScope(ct);
            NotifyOperation(call, "preview");
            if (WriteConfirmation == null)
                return NotStarted("Write confirmation dialog is unavailable; database was NOT built.");
            bool confirmed;
            AgentMode modeBeforeDbConfirmation = EffectiveMode();
            RuntimeDiagnosticJournal.Event("write_confirmation", ToolNames.BuildDatabase,
                "shown", null, null, "stages=" + plan.Stages.Count +
                ";inline=" + ConfirmationPresentation.UseInlineComposer(preview));
            ReportRequestPhase("confirmation_wait",
                "template=" + (template ?? "custom") +
                ";stages=" + plan.Stages.Count + ";inline=" +
                ConfirmationPresentation.UseInlineComposer(preview),
                "build_database · " + (template ?? "custom") + " · " +
                plan.Stages.Count + " stages · " +
                string.Join(", ", plan.Sheets));
            try { using (AiGateway.UserWaitClock.Measure()) confirmed = await WriteConfirmation(preview, ct).ConfigureAwait(true); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("write_confirmation", ToolNames.BuildDatabase,
                    "exception", null, null, "type=" + ex.GetType().Name);
                ExitConfirmationWait(ToolNames.BuildDatabase, false);
                Logger.Error("ui", "Database confirmation handler failed", ex);
                return NotStarted("CONFIRMATION UNAVAILABLE: the confirmation UI failed (" +
                    ex.GetType().Name + "); the user did not cancel and nothing was built. " +
                    "Tell the user to retry; do not claim they cancelled.");
            }
            RuntimeDiagnosticJournal.Event("write_confirmation", ToolNames.BuildDatabase,
                confirmed ? "approved" : "cancelled", null, null, null);
            ExitConfirmationWait(ToolNames.BuildDatabase,
                confirmed &&
                !ModeTightenedAfterConfirmation(modeBeforeDbConfirmation));
            if (confirmed &&
                ModeTightenedAfterConfirmation(modeBeforeDbConfirmation))
            {
                RuntimeDiagnosticJournal.Event("agent_mode",
                    ToolNames.BuildDatabase,
                    "mode_tightened_after_confirmation", null, null,
                    "from=" + modeBeforeDbConfirmation);
                return CancelledByUser("The agent mode was tightened while the confirmation was open; the database was NOT built. Ask the user to confirm again under the current mode.");
            }
            if (!confirmed)
                return CancelledByUser("The user reviewed the database preview and CANCELLED. Do not retry without asking why.");
            // Apply must visibly start stages at once (composer + Excel
            // reveal) or fail precisely — never silent disappearance.
            RuntimeDiagnosticJournal.Event("database_apply", ToolNames.BuildDatabase,
                "confirmed_starting_stages", null, null,
                "stages=" + plan.Stages.Count);
            EmitActivity(
                "0/" + plan.Stages.Count + " · " + spec.Title, "apply");
            EnsureRequestScope(ct);
            try
            {
                Execution.SubmitCompiled(plan.ToPlanSteps(), adapter.Host,
                    inspector == null ? (Func<string, bool>)null : inspector.CreationTargetExists);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("database_apply", ToolNames.BuildDatabase,
                    "plan_submit_failed_visible", null, null,
                    "type=" + ex.GetType().Name);
                return NotStarted("BUILD NOT STARTED: " + ex.Message +
                    " Nothing was built; fix the cause and retry.");
            }

            ReportRequestPhase("plan_compile", "stages=" + plan.Stages.Count + ";template=" + (template ?? "custom"),
                "plan · " + plan.Stages.Count + " stages · " + (template ?? "custom"));
            var verifier = adapter as Agent.IPlanVerificationHost;
            // Staged loop lives in the pure StageRunner so COM failure,
            // verification failure and Stop at every stage type are
            // simulated in tests; the seams below are the native parts.
            ToolCall currentStageCall = null;
            bool remainingStagesConfirmed = false;
            // Mode captured before confirmation: tightening mid-build
            // (Edit -> Plan) re-confirms the remaining stages below;
            // tightening to Ask stops them in Apply. The staged build
            // previously applied every stage on the one confirmation.
            AgentMode confirmedMode = modeBeforeDbConfirmation;
            bool modeTightenedLogged = false;
            var runner = new StageRunner
            {
                // Edit -> Plan mid-build: the initial confirmation
                // was Edit auto-apply, and stages bypass per-write
                // confirmation, so the remaining stages applied
                // with no Plan confirmation. Confirm the remaining
                // build once, at the first stage after tightening.
                ConfirmStage = async stage =>
                {
                    if (remainingStagesConfirmed ||
                        confirmedMode != AgentMode.Edit ||
                        EffectiveMode() != AgentMode.Plan)
                        return true;
                    if (!modeTightenedLogged)
                    {
                        modeTightenedLogged = true;
                        RuntimeDiagnosticJournal.Event("agent_mode",
                            ToolNames.BuildDatabase,
                            "mode_tightened_mid_build", null, null,
                            "from=" + confirmedMode + ";to=" +
                            EffectiveMode());
                    }
                    RuntimeDiagnosticJournal.Event("write_confirmation",
                        ToolNames.BuildDatabase,
                        "plan_tightened_remaining_shown", null, null,
                        "stage=" + stage.Id);
                    ReportRequestPhase("confirmation_wait",
                        "tool=" + ToolNames.BuildDatabase +
                        ";reconfirm=mode_tightened;stage=" + stage.Id,
                        "confirmation · " + ToolNames.BuildDatabase);
                    bool ok = await WriteConfirmation(preview, ct)
                        .ConfigureAwait(true);
                    RuntimeDiagnosticJournal.Event("write_confirmation",
                        ToolNames.BuildDatabase,
                        ok ? "plan_tightened_remaining_approved"
                           : "plan_tightened_remaining_cancelled",
                        null, null, "stage=" + stage.Id);
                    if (ok)
                    {
                        remainingStagesConfirmed = true;
                        // The remaining stages were just confirmed
                        // under the tightened mode: Apply's
                        // ConfirmationStillValid check must judge
                        // against this confirmation, not the
                        // original Edit one it replaced, or it
                        // would stop the build the user just
                        // re-approved.
                        confirmedMode = EffectiveMode();
                    }
                    return ok;
                },
                EnsureScope = () => EnsureRequestScope(ct),
                BeforeWrite = stage =>
                {
                    currentStageCall = new ToolCall
                    {
                        Name = stage.Tool,
                        ArgumentsJson = stage.Args.ToString(Newtonsoft.Json.Formatting.None)
                    };
                    string rejection = Execution.BeforeWrite(currentStageCall);
                    if (rejection != null)
                        RuntimeDiagnosticJournal.Event("database_stage",
                            stage.Tool, "rejected", null, null,
                            "stage=" + (plan.Stages.IndexOf(stage) + 1) + "/" +
                            plan.Stages.Count + ";id=" + stage.Id + ";" +
                            (Execution.LastPlanRejectionDetail ??
                             "reason=unknown"));
                    return rejection;
                },
                OnPhase = (stage, phase) =>
                {
                    int index = plan.Stages.IndexOf(stage) + 1;
                    string label = index + "/" + plan.Stages.Count + " · " +
                                   stage.Description + StageTarget(stage, currentStageCall) +
                                   " · tool=" + stage.Tool + " · ribbon=" + RibbonForTool(stage.Tool) +
                                   " · action=" + phase +
                                   " · why=build_database_stage";
                    RuntimeDiagnosticJournal.Event("database_stage", stage.Tool,
                        phase, null, null,
                        "stage=" + index + "/" + plan.Stages.Count +
                        ";id=" + stage.Id + ";ribbon=" + RibbonForTool(stage.Tool) +
                        ";targetHash=" + TargetHash(stage) +
                        StageItemsDetail(stage) +
                        RevealTargetDetail(stage.RevealSheet, stage.RevealAddress));
                    if (phase == "apply")
                    {
                        _lastBuiltStageCall = currentStageCall;
                        EmitActivity(label, "stage_execution");
                        Reveal(adapter, RevealCall(stage, currentStageCall),
                            OfficeExecutionStage.Apply);
                    }
                    else if (phase == "verify")
                    {
                        // No second reveal for verify: follow-along
                        // already activated this sheet/range at
                        // apply; re-activating per phase tripled
                        // reveal COM per stage and flickered.
                        EmitActivity(label, "stage_verify");
                    }
                    else if (phase == "repair")
                    {
                        // Repair is an apply (Reveal below), not
                        // a verify: wait attribution lied.
                        EmitActivity(label, "stage_execution");
                        Reveal(adapter, RevealCall(stage, currentStageCall),
                            OfficeExecutionStage.Apply);
                    }
                },
                Pace = () => PaceAsync(adapter, ct),
                PaceVerify = async () =>
                {
                    bool teaching = false;
                    try { teaching = Settings.SettingsManager.Instance.Settings.ExecutionTeachingMode; }
                    catch { }
                    if (teaching) await PaceAsync(adapter, ct).ConfigureAwait(true);
                    // Shared slice with PaceAsync: the apply
                    // pace just yielded, so verify must not
                    // pay a second round trip for this stage.
                    else await PaceYieldAsync(ct);
                },
                MarkApplying = () => Execution.MarkApplying(),
                OnWarningContinue = stage =>
                    Execution.WaiveStep(stage.Id),
                Apply = stage =>
                {
                    // Stages bypass ExecuteAsync: re-check mode per
                    // stage so switching to Ask mid-build stops the
                    // remaining stages instead of applying all of them.
                    if (AgentModePolicy.IsToolBlocked(EffectiveMode(),
                            ToolNames.BuildDatabase))
                        throw new OperationCanceledException(
                            "Agent mode switched to Ask during the database build; remaining stages were not applied.");
                    // Edit->Plan tightening mid-build voids the
                    // auto-apply approval for remaining stages.
                    if (!AgentModePolicy.ConfirmationStillValid(
                            confirmedMode, EffectiveMode(),
                            ToolNames.BuildDatabase, call.ArgumentsJson))
                        throw new OperationCanceledException(
                            "Agent mode switched to Plan during the database build; remaining stages need a preview confirmation and were not applied.");
                    adapter.ApplyWrite(stage.Tool, currentStageCall.ArgumentsJson);
                },
                OnStageEnd = (stage, elapsedMs, outcome) =>
                {
                    RuntimeDiagnosticJournal.Event("database_stage",
                        stage.Tool,
                        outcome == "verified" || outcome == "warning" ||
                        outcome == "deferred" ||
                        outcome == "unverified"
                            ? "stage_completed" : outcome,
                        elapsedMs, null,
                        "stage=" + (plan.Stages.IndexOf(stage) + 1) + "/" +
                        plan.Stages.Count + ";id=" + stage.Id +
                        ";outcome=" + outcome +
                        ";targetHash=" + TargetHash(stage) +
                        StageItemsDetail(stage) +
                        RevealTargetDetail(stage.RevealSheet, stage.RevealAddress));
                    // Follow-along: a just-created sheet did not
                    // exist at apply-reveal time; show it now so
                    // the user sees each new sheet appear on Excel.
                    if (stage.Tool == ToolNames.CreateDataTable &&
                        (outcome == "verified" || outcome == "warning" ||
                         outcome == "deferred" ||
                         outcome == "unverified"))
                        Reveal(adapter, RevealCall(stage, currentStageCall),
                            OfficeExecutionStage.Apply);
                    // Monitor: every stage live with
                    // expected/actual, and the exact formula
                    // texts it wrote.
                    bool applied = outcome == "verified" ||
                        outcome == "warning" ||
                        outcome == "deferred" ||
                        outcome == "unverified";
                    RuntimeDiagnosticJournal.ActionResult(
                        stage.Tool,
                        applied ? "success" : "failed",
                        stage.Id + " " + stage.Description +
                            "\n" + stage.Args.ToString(
                                Newtonsoft.Json.Formatting.None),
                        "outcome=" + outcome +
                            ";elapsedMs=" + elapsedMs,
                        "stage=" + stage.Id +
                            ";databaseStage=true");
                    if (applied)
                        RecordFormulas(stage.Args, null,
                            "stage=" + stage.Id +
                            ";tool=" + stage.Tool);
                },
                Verify = verifier == null
                    ? (Func<CompiledStage, System.Threading.Tasks.Task<string>>)null
                    : stage =>
                    {
                        // Verify once per sheet: cosmetic/format/
                        // validation checks run in the one final
                        // pass, not as a COM read-back per column.
                        if (StageRunner.CanDeferVerification(stage))
                            return System.Threading.Tasks.Task.FromResult(
                                Execution.DeferStep(stage.Id));
                        // Batch mode calculates manually: compute
                        // before reading computed values back —
                        // but only for stages whose checks read
                        // computed state. A full-workbook calc
                        // before every functional stage (35-68
                        // per build) defeated the batch; formula
                        // checks range.Calculate() themselves and
                        // structural checks need no calc at all.
                        var excel = adapter as ExcelHostAdapter;
                        if (excel != null &&
                            StageRunner.NeedsFullCalculation(stage))
                            excel.CalculateNow();
                        return Execution.AfterWriteAsync(verifier, ct,
                            () => EnsureRequestScope(ct));
                    }
            };
            // Batch mode for the whole build: ScreenUpdating /
            // EnableEvents off, Calculation manual, restored on
            // every exit (success, partial, Stop) by the finally.
            IDisposable batchScope = null;
            var excelBatch = adapter as ExcelHostAdapter;
            if (excelBatch != null)
                batchScope = excelBatch.BeginDatabaseBatch();
            try
            {
            var run = await runner.RunAsync(plan.Stages).ConfigureAwait(true);
            int completed = run.Completed;
            if (!run.Success)
                // Terminal stage particle: apply/verify starts imply
                // earlier stages landed, but the stage that stopped
                // the build had no outcome event (Ali: stage 1/160
                // apply, then incomplete 0/160, cause unrecorded).
                RuntimeDiagnosticJournal.Event("database_stage",
                    ToolNames.BuildDatabase,
                    run.Outcome == StageRunOutcome.VerificationFailed
                        ? "verification_failed"
                        : run.Outcome == StageRunOutcome.ApplyFailed
                        ? "apply_failed"
                        : run.Outcome == StageRunOutcome.Completed &&
                          run.Warnings.Count > 0
                        ? "completed_with_warnings"
                        : run.Outcome.ToString().ToLowerInvariant(),
                    null, null,
                    "stage=" + Math.Min(completed + 1, plan.Stages.Count) +
                    "/" + plan.Stages.Count +
                    ";completed=" + completed +
                    ";applied=" + run.Applied +
                    ";verified=" + run.Verified +
                    ";warnings=" + run.Warnings.Count +
                    ";failedStageId=" + (run.FailedStageId ??
                        (run.WarningStageIds.Count > 0
                            ? run.WarningStageIds[0] : "unknown")));
            if (run.Outcome == StageRunOutcome.Stopped)
            {
                // Exact partial state (verified stages, created-sheet
                // citations, journal entry) is recorded and surfaced to the
                // pane before cancellation aborts the request loop; Stop
                // must not erase what already landed in the workbook.
                var partial = PartialDatabase(adapter, spec, plan, completed, template, run.Failure, run,
                    inspector == null ? (Func<string, bool>)null
                                      : inspector.CreationTargetExists);
                try { ResultObserver?.Invoke(partial); } catch { }
                throw new OperationCanceledException(partial.ContentForModel, ct);
            }
            // Warnings (cosmetic failure / verification false-negative)
            // do not pre-empt final VerifyAll: every stage was applied,
            // and VerifyAll below is the honest gate. Treating
            // run.Success (warnings==0) as the gate reported a fully
            // built database partial and invited a duplicate rebuild.
            if (run.Outcome != StageRunOutcome.Completed)
                return PartialDatabase(adapter, spec, plan, completed, template, run.Failure, run,
                    inspector == null ? (Func<string, bool>)null
                                      : inspector.CreationTargetExists);

            // Final self-verification: re-read every native postcondition once more
            // (values, formulas, headers, table shapes) before reporting success.
            string finalCheck;
            try
            {
                if (excelBatch != null) excelBatch.CalculateNow();
                finalCheck = verifier != null
                    ? await Execution.VerifyAllAsync(verifier, ct, () => EnsureRequestScope(ct), onlyUnpassed: true).ConfigureAwait(true)
                    : "native verification unavailable";
            }
            catch (OperationCanceledException)
            {
                var partial = PartialDatabase(adapter, spec, plan, completed, template,
                    "stopped during final self-verification", run,
                    inspector == null ? (Func<string, bool>)null
                                      : inspector.CreationTargetExists);
                try { ResultObserver?.Invoke(partial); } catch { }
                throw new OperationCanceledException(partial.ContentForModel, ct);
            }
            catch (Exception ex)
            {
                // A COM failure during final re-read used to escape
                // build_database entirely: created sheets got no
                // journal entry (no Reject) and no monitor event.
                RuntimeDiagnosticJournal.Event("database_apply",
                    ToolNames.BuildDatabase, "final_verify_failed",
                    null, null, "stages=" + completed + "/" +
                    plan.Stages.Count + ";applied=" + run.Applied +
                    ";verified=" + run.Verified +
                    ";error=" + ex.GetType().Name);
                return PartialDatabase(adapter, spec, plan, completed,
                    template,
                    "final self-verification failed: " + ex.Message,
                    run,
                    inspector == null ? (Func<string, bool>)null
                                      : inspector.CreationTargetExists);
            }
            if (verifier == null || !Execution.Complete ||
                plan.Stages.Count == 0 || completed == 0)
            {
                RuntimeDiagnosticJournal.Event("database_apply",
                    ToolNames.BuildDatabase, "final_verify_failed",
                    null, null, "stages=" + completed + "/" +
                    plan.Stages.Count +
                    ";applied=" + run.Applied +
                    ";verified=" + run.Verified +
                    ";warnings=" + run.Warnings.Count);
                return PartialDatabase(adapter, spec, plan, completed, template,
                    "final self-verification did not pass: " + finalCheck, run,
                    inspector == null ? (Func<string, bool>)null
                                      : inspector.CreationTargetExists);
            }
            RecordRecipe(spec, template, true, plan.Stages.Count, _specRetryBudget.Used);
            // Deterministic citations + formula explanations from the compiled
            // plan: the model quotes these exact locations, never invents them.
            var citations = DatabaseCitations.Build(spec, plan);
            string done = "DATABASE BUILT AND VERIFIED: " + spec.Title + ". Sheets: " +
                string.Join(", ", plan.Sheets) + ". Stages verified: " + completed + "/" + plan.Stages.Count +
                ". Formulas, drop-downs, totals and summary are live; sample rows are marked examples the user can delete. " +
                Execution.Summary() + "\n" +
                DatabaseCitations.ReportText(citations, spec.IsPersian) +
                "\nQuote these exact citations in your reply so the user can find each table, total and formula.";
            var result = ToolResult.Ok(done, spec.IsPersian ? "دیتابیس ساخته و بررسی شد" : "Database built and verified");
            result.ResultSummaryFa = diff.ResultText(true, completed, plan.Stages.Count);
            result.ResultSummaryEn = diff.ResultText(false, completed, plan.Stages.Count);
            RuntimeDiagnosticJournal.Event("database_apply", ToolNames.BuildDatabase,
                "completed_verified", null, null,
                "stages=" + completed + "/" + plan.Stages.Count);
            result.AppliedWrites = completed;
            // Exact passed count: waived cosmetic stages are applied
            // but never counted verified.
            result.VerifiedWrites = Math.Min(completed,
                Execution.VerifiedStepCount);
            if (run.Warnings.Count > 0)
                result.ContentForModel += "\nCosmetic/verification warnings (database functional and verified): " +
                    string.Join("; ", run.Warnings.ToArray());
            result.Citations = citations;
            var builtSnapshot = new JournalSnapshot
            {
                Kind = JournalRevertKind.ExcelNewSheets,
                Sheets = plan.Sheets.ToList(),
                SheetMarkers = JournalSnapshot.SheetMarkersFor(
                    plan.Sheets.ToList())
            };
            // Content hashes: Reject must not delete user rows
            // entered on the built sheets after this build.
            var excelAdapter = adapter as ExcelHostAdapter;
            if (excelAdapter != null)
                excelAdapter.StampSheetContentHashes(builtSnapshot);
            else builtSnapshot.Truncated = true;
            result.JournalEntry = JournalApplied(adapter, ToolNames.BuildDatabase,
                call.ArgumentsJson, preview, citations, builtSnapshot);
            return result;
            }
            finally
            {
                if (batchScope != null) batchScope.Dispose();
            }
        }

        // Learning consumption at preview time: proven-shape confidence or
        // a repeated-failure warning, structure only, never blocking.
        private static string LearningPreviewNote(DatabaseSpec spec, string template)
        {
            try
            {
                var advice = LearningService.OpenDefault().AdviseForSpec(spec, template);
                if (advice == null) return "";
                // Preview is user-facing: Persian spec gets Persian advice,
                // never an English LEARNING line inside a fa preview.
                return "\n" + (spec.IsPersian && advice.TextFa.Length > 0
                    ? advice.TextFa : advice.Text);
            }
            catch { return ""; }
        }

        private static string TruncateSheet(string name, string suffix)
        {
            // Truncate the BASE to fit the suffix: truncating
            // name+suffix to 31 returned the original 30-31-char
            // name, so collision auto-suffixing could never succeed,
            // and distinct sheets could truncate into one name.
            suffix = suffix ?? "";
            int room = Math.Max(1, 31 - suffix.Length);
            string baseName = (name ?? "").TrimEnd();
            if (baseName.Length > room)
            {
                baseName = baseName.Substring(0, room);
                // Never split an astral character: a dangling high
                // surrogate made the suffixed name invalid text
                // Excel/COM cannot store.
                if (baseName.Length > 0 &&
                    char.IsHighSurrogate(baseName[baseName.Length - 1]))
                    baseName = baseName.Substring(0, baseName.Length - 1);
                baseName = baseName.TrimEnd();
            }
            return baseName + suffix;
        }

        private static ToolResult SpecFailure(string message)
        {
            return NotStarted(message);
        }

        // Every model spec/preview failure shape charges the retry
        // budget once (deterministic rescue exempt): only template
        // mismatch and spec-null consumed before, so varying junk
        // args (malformed JSON, missing spec, bad suffix, compile
        // error) looped to the round cap instead of stopping at 3.
        private ToolResult SpecFailureCharged(ToolCall call, string message)
        {
            if (call == null || !call.DeterministicRescue)
                _specRetryBudget.TryConsume();
            return SpecFailure(message +
                (_specRetryBudget.Exhausted &&
                 (call == null || !call.DeterministicRescue)
                    ? "\n" + _specRetryBudget.ExhaustedText() : ""));
        }

        // Nothing was applied (preview error, no confirmation handler, or
        // user cancel): WriteNotStarted so the visual loop never captures
        // a "failure" layout — or sends an image — for a cancelled write.
        private static ToolResult NotStarted(string message)
        {
            return new ToolResult { Success = false, ContentForModel = message, WriteNotStarted = true };
        }

        // User cancellation is terminal, not a recoverable not-started
        // rejection: WriteCancelledByUser stops the gateway's mutation
        // repair from pressuring the model to retry the cancelled write
        // (and re-popping the confirmation dialog).
        private static ToolResult CancelledByUser(string message)
        {
            return new ToolResult { Success = false, ContentForModel = message, WriteNotStarted = true, WriteCancelledByUser = true };
        }

        // Local learning: anonymized structure + outcome only, off the UI thread,
        // best-effort. Never document values; see docs/LEARNING.md.
        private static void RecordRecipe(DatabaseSpec spec, string template, bool verified, int stages, int corrections = 0)
        {
            try
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string version = "";
                        // Two-number user-visible version (v0.2), never 0.1.0:
                        // recipes are exported/shared by the user.
                        try { version = typeof(ToolExecutor).Assembly.GetName().Version.ToString(2); } catch { }
                        // RecordBuild re-checks the About pause opt-out
                        // inside the store lock; paused = record nothing.
                        LearningService.OpenDefault().RecordBuild(
                            spec, template ?? "", verified, corrections, stages, version);
                    }
                    catch { }
                });
            }
            catch { }
        }

        private ToolResult PartialDatabase(IHostAdapter adapter, DatabaseSpec spec, CompiledDatabasePlan plan, int completed, string template, string failure, StageRunResult run = null, Func<string, bool> sheetExists = null)
        {
            RecordRecipe(spec, template, false, plan.Stages.Count, _specRetryBudget.Used);
            // Applied, not Completed: a create stage whose write landed
            // but whose verify stopped/threw DID create the sheet.
            // Counting Completed reported it as never created, with no
            // citation and no Reject journal entry.
            int applied = run != null ? Math.Max(run.Applied, completed)
                                      : completed;
            if (string.IsNullOrEmpty(failure) && run != null &&
                run.Warnings.Count > 0)
                failure = string.Join(" ", run.Warnings);
            // Cite only sheets whose create stage applied — never claim a
            // location that does not exist yet. A stage that threw
            // mid-apply may still have created its sheet: probe the
            // workbook (plan sheets were verified absent before the
            // build, so any that exist now are this build's) and
            // cite/journal those too, or Reject cannot remove them.
            var probedSheets = new List<string>();
            if (run != null && run.FailedStageMayHaveApplied &&
                sheetExists != null)
                foreach (string sheet in plan.Sheets)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(sheet) &&
                            sheetExists(sheet) &&
                            !probedSheets.Contains(sheet))
                            probedSheets.Add(sheet);
                    }
                    catch { }
                }
            // Roll back THIS build's own sheets (v0.3): a stopped /
            // failed / incomplete build used to leave its sheets
            // behind, so the retry collided into "Sheet 2" copies
            // of a half-built system (Ali's _s2 log). Only sheets
            // whose create stage landed in this run — plus a probed
            // sheet whose name was verified absent before the
            // build — are candidates; the adapter re-verifies each
            // sheet's identity marker before deleting, and anything
            // unverified stays and is journalled below as before.
            var ownSheets = new List<string>();
            if (run != null)
                foreach (var stage in plan.Stages)
                    if (stage.Tool == ToolNames.CreateDataTable &&
                        run.AppliedStageIds.Contains(stage.Id) &&
                        !string.IsNullOrEmpty(stage.RevealSheet) &&
                        !ownSheets.Contains(stage.RevealSheet))
                        ownSheets.Add(stage.RevealSheet);
            foreach (string sheet in probedSheets)
                if (!ownSheets.Contains(sheet)) ownSheets.Add(sheet);
            var rollbackDeleted = new List<string>();
            string rollbackError = null;
            var rollbackAdapter = adapter as ExcelHostAdapter;
            if (ownSheets.Count > 0 && rollbackAdapter != null)
            {
                try
                {
                    rollbackAdapter.TryRollbackCreatedSheets(
                        ownSheets, out rollbackDeleted,
                        out rollbackError);
                }
                catch (Exception ex) { rollbackError = ex.Message; }
                RuntimeDiagnosticJournal.Event("database_apply",
                    ToolNames.BuildDatabase,
                    rollbackDeleted.Count == ownSheets.Count
                        ? "rollback_complete" : "rollback_partial",
                    null, null,
                    "ownSheets=" + ownSheets.Count +
                    ";deleted=" + rollbackDeleted.Count +
                    ";remaining=" +
                    (ownSheets.Count - rollbackDeleted.Count));
            }
            bool rolledBackAll = ownSheets.Count > 0 &&
                rollbackDeleted.Count == ownSheets.Count;
            var citations = DatabaseCitations.Build(spec, plan, applied)
                .Where(c => !rollbackDeleted.Contains(c.Sheet))
                .ToList();
            if (probedSheets.Count > 0)
                // Only the table-level citation for a probed sheet:
                // ready-range/formula/metric citations would claim
                // stages that never ran.
                foreach (var extra in DatabaseCitations.Build(
                             spec, plan, completed + 1))
                    if (probedSheets.Contains(extra.Sheet) &&
                        !rollbackDeleted.Contains(extra.Sheet) &&
                        (extra.Kind == CitationKind.Table ||
                         extra.Kind == CitationKind.ReferenceList ||
                         extra.Kind == CitationKind.Summary) &&
                        !citations.Any(c => c.Sheet == extra.Sheet &&
                                            c.Kind == extra.Kind))
                        citations.Add(extra);
            // Exact failure reason must reach the bug monitor: Ali's file
            // showed 0/160 incomplete with no cause recorded.
            // Monitor detail must not carry user sheet/title labels
            // (targetHash rule); redact them BEFORE truncating so a
            // split label cannot slip past.
            string monitorFailure = failure ?? "";
            foreach (string sheet in plan.Sheets)
                if (!string.IsNullOrEmpty(sheet))
                    monitorFailure = monitorFailure.Replace(sheet, "[sheet]");
            if (!string.IsNullOrEmpty(spec.Title))
                monitorFailure = monitorFailure.Replace(spec.Title, "[title]");
            monitorFailure = monitorFailure.Replace(";", ",");
            // Cap without splitting an astral pair into a lone
            // surrogate in the monitor detail.
            if (monitorFailure.Length > 300)
                monitorFailure = monitorFailure.Substring(0,
                    char.IsHighSurrogate(monitorFailure[299])
                        ? 299 : 300);
            RuntimeDiagnosticJournal.Event("database_apply", ToolNames.BuildDatabase,
                "incomplete_visible", null, null,
                "stages=" + completed + "/" + plan.Stages.Count +
                ";applied=" + applied +
                (run == null ? "" : ";verified=" + run.Verified +
                    ";warnings=" + run.Warnings.Count +
                    ";outcome=" + run.Outcome +
                    ";failedStageId=" + (run.FailedStageId ??
                        (run.WarningStageIds.Count > 0
                            ? run.WarningStageIds[0] : "unknown"))) +
                ";failure=" + monitorFailure);
            int verifiedStages = run != null ? run.Verified : completed;
            var result = ToolResult.Fail("DATABASE BUILD INCOMPLETE: " + verifiedStages + "/" + plan.Stages.Count +
                " stages verified (" + applied + " applied) before stopping. " + failure +
                (rolledBackAll
                    ? " The sheets this build created were rolled back (deleted), so a retry uses the original sheet names with no duplicates. "
                    : rollbackDeleted.Count > 0
                        ? " Some sheets this build created were rolled back; the rest remain in the workbook (see citations) — inspect them or use Reject, do not rebuild duplicates. "
                        : " Sheets already created remain in the workbook; inspect them and repair the existing sheets, do not rebuild duplicates. ") +
                Execution.Summary() +
                (citations.Count > 0
                    ? "\nAlready created (exact citations):\n" +
                      DatabaseCitations.ReportText(citations, spec.IsPersian)
                    : "") +
                " Tell the user only that the build stopped partway; do not quote stage ids or Plan status.");
            result.Citations = citations;
            // Gateway/monitor counts: a half-built database is not
            // zero writes.
            result.AppliedWrites = applied;
            result.VerifiedWrites = verifiedStages;
            result.FailedWrites = 1;
            result.AppliedButUnverified = applied > verifiedStages;
            bool createdAny = citations.Any(c =>
                !string.IsNullOrEmpty(c.Sheet));
            result.UserTextEn = rolledBackAll
                ? "The database build stopped partway: " + applied + " of " +
                  plan.Stages.Count + " steps done. The sheets it created were removed again, so trying again starts clean with the original names."
                : createdAny
                ? "The database build stopped partway: " + applied + " of " +
                  plan.Stages.Count + " steps done. The sheets already created are still in the file — check them or use Reject to remove them, then try again."
                : "The database build didn't finish and nothing was created. Try again.";
            result.UserTextFa = rolledBackAll
                ? "ساخت دیتابیس نیمه‌کاره ماند: " + applied + " از " +
                  plan.Stages.Count + " مرحله انجام شد. شیت‌های ساخته‌شده دوباره حذف شدند تا تلاش بعدی با نام‌های اصلی و بدون تکراری شروع شود."
                : createdAny
                ? "ساخت دیتابیس نیمه‌کاره ماند: " + applied + " از " +
                  plan.Stages.Count + " مرحله انجام شد. شیت‌های ساخته‌شده در فایل باقی مانده‌اند؛ آن‌ها را بررسی کنید یا با «رد کردن» برگردانید، بعد دوباره تلاش کنید."
                : "ساخت دیتابیس کامل نشد و چیزی ساخته نشد. دوباره تلاش کنید.";
            result.ResultSummaryEn = result.UserTextEn;
            result.ResultSummaryFa = result.UserTextFa;
            // Partial builds are journalled too: Reject deletes exactly the
            // sheets that were created, nothing else.
            var createdSheets = citations.Select(c => c.Sheet)
                .Where(sh => !string.IsNullOrEmpty(sh))
                .Concat(probedSheets)
                .Where(sh => !rollbackDeleted.Contains(sh))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // No probe available: journal the failed stage's target
            // sheet as possibly-created so Reject can remove it if
            // it landed (revert tolerates a missing sheet).
            if (run != null && run.FailedStageMayHaveApplied &&
                sheetExists == null && run.FailedStageId != null)
            {
                var failed = plan.Stages.FirstOrDefault(
                    st => st.Id == run.FailedStageId);
                if (failed != null &&
                    !string.IsNullOrEmpty(failed.RevealSheet) &&
                    plan.Sheets.Contains(failed.RevealSheet) &&
                    !createdSheets.Contains(failed.RevealSheet))
                    createdSheets.Add(failed.RevealSheet);
            }
            if (createdSheets.Count > 0)
            {
                var partialSnapshot = new JournalSnapshot
                {
                    Kind = JournalRevertKind.ExcelNewSheets,
                    Sheets = createdSheets,
                    SheetMarkers = JournalSnapshot.SheetMarkersFor(
                        createdSheets)
                };
                var partialExcel = adapter as ExcelHostAdapter;
                if (partialExcel != null)
                    partialExcel.StampSheetContentHashes(
                        partialSnapshot);
                else partialSnapshot.Truncated = true;
                result.JournalEntry = JournalApplied(adapter, ToolNames.BuildDatabase,
                    "{}", new WritePreview
                    {
                        ToolName = ToolNames.BuildDatabase,
                        Title = spec.Title,
                        Before = "Existing worksheets remain unchanged.",
                        After = "Partial build: sheets created: " + string.Join(", ", createdSheets),
                        TargetLabel = string.Join(", ", createdSheets)
                    }, citations, partialSnapshot);
            }
            return result;
        }

        /// <summary>Append one applied write to the persistent undo journal.
        /// Metadata-only diagnostics (tool/host/reversible); before-values
        /// stay in the DPAPI-protected journal file, never in logs.</summary>
        private static JournalEntry JournalApplied(IHostAdapter adapter, string toolName,
            string argumentsJson, WritePreview preview,
            List<CellCitation> citations, JournalSnapshot snapshot,
            string partialFailure = null)
        {
            try
            {
                string capabilityId = null;
                if (toolName == ToolNames.ExecuteOfficeCapability)
                {
                    try { capabilityId = ((string)OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}")["capability"] ?? "").Trim().ToLowerInvariant(); if (capabilityId.Length == 0) capabilityId = null; }
                    catch { }
                }
                string documentKey = null;
                try
                {
                    var identity = adapter as Context.IRequestScopeIdentityHost;
                    if (identity != null)
                        documentKey = JournalEntry.DocumentKeyFor(
                            identity.ReadScopeIdentity().DocumentPath);
                }
                catch { }
                var entry = new JournalEntry
                {
                    Host = adapter != null ? adapter.Host.ToString() : "",
                    DocumentKey = documentKey,
                    ToolName = toolName,
                    CapabilityId = capabilityId,
                    Title = preview != null ? preview.Title : toolName,
                    TargetLabel = preview != null ? preview.TargetLabel : null,
                    Before = preview != null ? preview.Before : null,
                    After = preview != null ? preview.After : null,
                    Citations = citations ?? (preview != null ? preview.Citations : null),
                    Snapshot = snapshot ?? (preview != null ? preview.JournalSnapshot : null),
                    State = JournalState.PendingReview,
                    PartialFailure = partialFailure
                };
                if (partialFailure != null && entry.Snapshot != null)
                    entry.Snapshot = entry.Snapshot.ForPartialFailure();
                if (string.IsNullOrEmpty(entry.TargetLabel) &&
                    entry.Citations != null && entry.Citations.Count > 0)
                    entry.TargetLabel = entry.Citations[0].Format(false);
                ChangeJournalStore.Prepare(entry);
                bool persisted = ChangeJournalStore.Default.Append(entry);
                entry.Persisted = persisted;
                RuntimeDiagnosticJournal.Event("change_journal", toolName,
                    persisted ? "journalled" : "journal_failed", null, null,
                    "host=" + entry.Host + ";reversible=" + entry.Reversible);
                return entry;
            }
            catch (Exception ex)
            {
                Logger.Error("journal", "Change journal append failed", ex);
                return null;
            }
        }

        private static string StageTarget(ToolCall stageCall)
        {
            string target = TargetDetail(stageCall);
            return target.Length > 0 ? " · " + target : "";
        }

        private static string StageTarget(CompiledStage stage, ToolCall stageCall)
        {
            if (stage != null && !string.IsNullOrEmpty(stage.RevealSheet))
            {
                string target = VisualLoop.TargetLabel(
                    stage.RevealSheet, stage.RevealAddress ?? "", "");
                if (target.Length > 0) return " · " + target;
            }
            return StageTarget(stageCall);
        }

        // Monitor exactness for batched stages: count + every
        // item's exact sheet!address. The logic lives in the
        // journal so the pure test slice proves it; see
        // RuntimeDiagnosticJournal.StageItemsDetail.
        private static string StageItemsDetail(CompiledStage stage)
        {
            return RuntimeDiagnosticJournal.StageItemsDetail(
                stage == null ? null : stage.Args);
        }

        // Reveal uses the compiled stage's exact sheet/range even when the
        // stage tool args nest them (capability args) or omit them.
        // Tiny args only (cycle9): reveal reads sheet/address
        // and, for capabilities, the capability id — merging
        // the full stage args parsed + re-serialized the whole
        // create payload (every sample row) per reveal, twice
        // for create stages (apply + stage-end), on the UI
        // thread. The stage tool name is preserved so ribbon
        // mapping stays exact (formula->Formulas,
        // validation->Data, freeze->View).
        private static ToolCall RevealCall(CompiledStage stage, ToolCall stageCall)
        {
            if (stage == null || string.IsNullOrEmpty(stage.RevealSheet))
                return stageCall;
            var args = new JObject
            {
                ["sheet"] = stage.RevealSheet,
                ["address"] = stage.RevealAddress ?? "A1"
            };
            string capability = stage.Args == null ? null
                : (string)stage.Args["capability"];
            if (!string.IsNullOrEmpty(capability))
                args["capability"] = capability;
            return new ToolCall { Name = stage.Tool,
                ArgumentsJson = args.ToString(Newtonsoft.Json.Formatting.None) };
        }

        private static List<string> ArgumentKeys(string argumentsJson)
        {
            var keys = new List<string>();
            try
            {
                var obj = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(argumentsJson ?? "{}");
                foreach (var property in obj.Properties()) keys.Add(property.Name);
            }
            catch { }
            return keys;
        }

        private static string CapabilityDetail(ToolCall call)
        {
            if (call == null || call.Name != ToolNames.ExecuteOfficeCapability) return "";
            try
            {
                string id = ToolArguments.Parse(call.ArgumentsJson).Get("capability", "");
                if (string.IsNullOrWhiteSpace(id)) return "";
                var safe = new System.Text.StringBuilder();
                foreach (char ch in id)
                {
                    if (safe.Length >= 100) break;
                    if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.')
                        safe.Append(ch);
                }
                return safe.Length == 0 ? "" : "; capability=" + safe.ToString();
            }
            catch { return ""; }
        }

        public static string RibbonForTool(string tool)
        {
            string t = (tool ?? "").ToLowerInvariant();
            if (t.Contains("chart") || t.Contains("picture") || t.Contains("shape") || t.Contains("table")) return "Insert";
            if (t.Contains("formula") || t.Contains("function")) return "Formulas";
            if (t.Contains("sort") || t.Contains("filter") || t.Contains("validation") || t.Contains("pivot")) return "Data";
            if (t.Contains("print") || t.Contains("page") || t.Contains("margin")) return "Page Layout";
            if (t.Contains("review") || t.Contains("comment") || t.Contains("track")) return "Review";
            if (t.Contains("slide") || t.Contains("transition") || t.Contains("animation")) return "Transitions/Animations";
            if (t.Contains("database") || t.Contains("sheet")) return "Home/Insert";
            return "Home";
        }
        private static string TargetHash(CompiledStage stage)
        { return Hash16((stage == null ? "" : stage.RevealSheet) + "!" + (stage == null ? "" : stage.RevealAddress)); }
        private static string TargetHash(ToolCall call)
        { return Hash16(TargetDetail(call)); }
        internal static string RevealTargetDetail(ToolCall call)
        {
            if (call == null) return "";
            try
            {
                // Lane B: nested capability args, qualified
                // Sheet!A1, destination-style keys and
                // Word/PowerPoint slide/paragraph/shape
                // targets (journal helper, pure-tested).
                var args = ToolArguments.Parse(call.ArgumentsJson);
                return RuntimeDiagnosticJournal
                    .RevealTargetDetailFromGetter(
                        key => args.Token(key));
            }
            catch { return ""; }
        }
        internal static string RevealTargetDetail(
            string sheet, string address)
        {
            return RuntimeDiagnosticJournal.RevealTargetDetail(
                sheet, address);
        }
        private static string Hash16(string value)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value ?? ""));
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < 8; i++)
                    sb.Append(h[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
        private static void Reveal(IHostAdapter adapter, ToolCall call, OfficeExecutionStage stage)
        {
            var visible = adapter as IVisibleOfficeExecutionHost;
            if (visible == null || call == null) return;
            try
            {
                visible.RevealOperation(call.Name, ToolArguments.Parse(call.ArgumentsJson), stage);
                RuntimeDiagnosticJournal.Event("office_reveal", call.Name, stage.ToString().ToLowerInvariant(), null, null,
                    "ribbon=" + RibbonForTool(call.Name) + ";targetHash=" + TargetHash(call) + RevealTargetDetail(call));
            }
            catch (Exception ex)
            {
                RuntimeDiagnosticJournal.Event("office_reveal", call.Name, "failed", null, null,
                    "stage=" + stage + "; type=" + ex.GetType().Name);
                // Moving the Office viewport is UX only. It must never turn a valid document
                // operation into a failure, and it must never be reported as a fake execution.
                Logger.Error("ui", "Visible Office execution could not reveal target for " + call.Name, ex);
            }
        }


    }
}
