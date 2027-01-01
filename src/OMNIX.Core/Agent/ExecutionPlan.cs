using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Context;
using OMNIX.Core.Tools;
using OMNIX.Core.Logging;
using OMNIX.Core.Util;

namespace OMNIX.Core.Agent
{
    public interface IPlanVerificationHost
    {
        // Null means passed. Implementations inspect native Office state on its owner thread.
        string CheckPostcondition(JObject check);
    }

    public interface IPlanTargetInspectionHost
    {
        // Read-only preflight on the owner thread; includes worksheet/chart-sheet name collisions.
        bool CreationTargetExists(string sheet);
    }

    public sealed class ExecutionPlan
    {
        private string _host;
        private JObject _plan;
        private readonly HashSet<string> _started = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _applied = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _passed = new HashSet<string>(StringComparer.Ordinal);
        // Steps waived as warnings by the compiled stage runner
        // (cosmetic COM failure, or verification still failing after
        // repair). They are done for ORDERING (next write must not be
        // compared against them) but never count as passed: final
        // VerifyAll rechecks them — a cosmetic step may stay waived,
        // a functional step keeps Complete false until it passes.
        private readonly HashSet<string> _warningContinued = new HashSet<string>(StringComparer.Ordinal);
        // Steps applied with verification deferred to the one final
        // pass (StageRunner.CanDeferVerification: cosmetic/format/
        // validation). Done for ORDERING like a waived step, but
        // Complete stays false until VerifyAll actually passes
        // them — deferral is batching, never a waiver. A deferred
        // cosmetic step that still fails at the final pass becomes
        // waived_cosmetic there, exactly as the old per-stage
        // warning path ended.
        private readonly HashSet<string> _deferred = new HashSet<string>(StringComparer.Ordinal);
        public int DeferredStepCount { get { return _deferred.Count; } }

        /// <summary>Compiled-runner seam: mark a cosmetic/format/
        /// validation stage applied, checks deferred to final
        /// VerifyAll (verify once per sheet, not per column).</summary>
        public string DeferStep(string id)
        {
            if (id == null || _plan == null ||
                !Steps.Any(st => (string)st["id"] == id))
                return "POSTCONDITIONS FAILED: cannot defer unknown step " + id;
            _applied.Add(id); _deferred.Add(id);
            _currentStepId = null;
            Ledger(Steps.First(st => (string)st["id"] == id),
                "applied_deferred", "applying", "deferred",
                "verify=final_pass");
            Checkpoint();
            return "POSTCONDITIONS DEFERRED: " + id +
                " (final verification pass). " + Summary();
        }

        private static bool IsCosmetic(JObject step)
        {
            return step != null && step["cosmetic"] != null &&
                step["cosmetic"].Type == JTokenType.Boolean &&
                (bool)step["cosmetic"];
        }

        /// <summary>Compiled-runner seam: a warned stage is waived so
        /// the next stage is not plan-rejected against it. Only steps
        /// in the current plan can be waived; model plans carry no
        /// cosmetic flag (stripped in SubmitCore), so a model can
        /// never waive its own verification this way.</summary>
        public void WaiveStep(string id)
        {
            if (id == null || _plan == null) return;
            if (!Steps.Any(st => (string)st["id"] == id)) return;
            _warningContinued.Add(id); _applied.Add(id); Checkpoint();
        }

        private JObject NextPendingStep()
        {
            return Steps.FirstOrDefault(s => !_passed.Contains((string)s["id"]) &&
                !_warningContinued.Contains((string)s["id"]) &&
                !_deferred.Contains((string)s["id"]));
        }

        private readonly Dictionary<string,int> _attempts = new Dictionary<string,int>(StringComparer.Ordinal);
        // Transition-ledger dedupe: VerifyAll re-checks every applied
        // step after each write; ledger particles emit on state
        // change (and first sight), never O(steps^2) repeats.
        private readonly Dictionary<string,string> _ledgerState =
            new Dictionary<string,string>(StringComparer.Ordinal);
        private readonly HashSet<string> _ledgerChecks =
            new HashSet<string>(StringComparer.Ordinal);
        // Last failure text per check identity: postcondition_failed
        // emits on first sight / changed expected-vs-actual, never on
        // every cumulative VerifyAll repeat (real Excel 2026-12-29:
        // 945 heading + 665 table + 994 formula records for ~30
        // distinct failing checks, drowning the bug file).
        private readonly Dictionary<string,string> _failureState =
            new Dictionary<string,string>(StringComparer.Ordinal);
        private string _currentStepId;
        private string _lastCompletedSegment;
        // Deterministically compiled plan (database build, up to
        // 240 stages) vs model plan (<=36 steps). Compiled builds
        // verify each stage's own checks as it lands and run ONE
        // full VerifyAll at the end (executor); re-verifying every
        // applied step after every stage was O(stages^2) native
        // checks (~28k COM reads at 240 stages) — the main build
        // slowness and a long batch Ctrl+C could not cut short.
        // Model plans keep per-write full re-verification: a later
        // model write regressing an earlier step is reported to
        // the model immediately, and 36 steps make it cheap.
        private bool _compiledPlan;
        private int _checkpointCalls;
        public string OriginalRequest { get; private set; }
        public bool Required { get; private set; }
        public string LastPlanRejectionDetail { get; private set; }
        public int VerifiedStepCount { get { return _passed.Count; } }
        public bool Complete { get { return _plan != null && Steps.All(s => _passed.Contains((string)s["id"]) || (_warningContinued.Contains((string)s["id"]) && IsCosmetic(s))); } }
        public string PreviousCheckpoint { get; set; }
        public Action<string> SaveCheckpoint { get; set; }
        private IEnumerable<JObject> Steps { get { return _plan == null ? Enumerable.Empty<JObject>() : ((JArray)_plan["steps"]).Cast<JObject>(); } }

        /// <summary>Complete plan transition ledger particle: step
        /// identity (id/index/count), tool, capability, check kinds
        /// and count, check provenance (model / native_synthesized /
        /// compiled_native), from/to states and attempt number.
        /// Never args or document content.</summary>
        private void Ledger(JObject step, string transition,
            string fromState, string toState, string extra)
        {
            try
            {
                if (step == null)
                {
                    RuntimeDiagnosticJournal.Transition("plan",
                        transition, null,
                        "fromState=" + fromState + ";toState=" + toState +
                        (string.IsNullOrEmpty(extra) ? "" : ";" + extra));
                    return;
                }
                var steps = Steps.ToList();
                int index = steps.IndexOf(step);
                string id = (string)step["id"] ?? "unknown";
                string tool = (string)step["tool"] ?? "unknown";
                var args = step["args"] as JObject;
                string capability = args != null &&
                    args["capability"] != null &&
                    args["capability"].Type == JTokenType.String
                    ? (string)args["capability"] : null;
                var checks = step["checks"] as JArray;
                var kinds = new List<string>();
                var provenances = new List<string>();
                if (checks != null)
                    foreach (var token in checks)
                    {
                        var c = token as JObject;
                        if (c == null) continue;
                        string kind = (string)c["kind"] ?? "unknown";
                        if (!kinds.Contains(kind)) kinds.Add(kind);
                        string prov = (string)c["provenance"] ??
                            "model";
                        if (!provenances.Contains(prov))
                            provenances.Add(prov);
                    }
                int attempt;
                _attempts.TryGetValue(id, out attempt);
                RuntimeDiagnosticJournal.Transition("plan", transition,
                    tool,
                    "stepId=" + id +
                    ";step=" + id +
                    ";stepIndex=" + (index + 1) +
                    ";stepCount=" + steps.Count +
                    ";tool=" + tool +
                    (capability == null ? ""
                        : ";capability=" + capability) +
                    ";checkKinds=" + (kinds.Count == 0 ? "none"
                        : string.Join("+", kinds.ToArray())) +
                    ";checkCount=" + (checks == null ? 0 : checks.Count) +
                    ";provenance=" + (provenances.Count == 0 ? "none"
                        : string.Join("+", provenances.ToArray())) +
                    ";fromState=" + fromState +
                    ";toState=" + toState +
                    ";attempt=" + attempt +
                    (string.IsNullOrEmpty(extra) ? "" : ";" + extra));
                _ledgerState[id] = toState;
            }
            catch { /* ledger must never break execution */ }
        }

        private bool LedgerStateChanged(JObject step, string state)
        {
            string id = step == null ? null : (string)step["id"];
            if (id == null) return true;
            string prior;
            return !_ledgerState.TryGetValue(id, out prior) ||
                   prior != state;
        }

        public void Begin(string request, bool required)
        {
            OriginalRequest = request ?? ""; Required = required; _plan = null; _host = null;
            _compiledPlan = false; _checkpointCalls = 0;
            _applied.Clear(); _started.Clear(); _passed.Clear(); _warningContinued.Clear(); _deferred.Clear(); _attempts.Clear();
            _ledgerState.Clear(); _ledgerChecks.Clear();
            _currentStepId = null; _lastCompletedSegment = null;
            LastPlanRejectionDetail = null;
            Ledger(null, "begin", "none", "awaiting_plan",
                "required=" + required);
        }

        public string Submit(string json, HostType host) { return Submit(json,host,null); }

        public string Submit(string json, HostType host, Func<string,bool> targetExists)
        {
            return SubmitCore(json, host, targetExists,
                PlanLimits.MaxModelPlanSteps, PlanLimits.MaxModelPlanChars);
        }

        // maxSteps/maxChars differ only for checkpoint resume: a
        // checkpoint OMNIX itself wrote may hold a compiled plan
        // (up to PlanLimits.MaxCompiledPlanSteps stages), and
        // re-imposing the model-plan bounds there made every
        // interrupted build over 36 stages unresumable. All other
        // validation (ids, tools, checks, coverage, destinations)
        // is identical, so a tampered checkpoint gains nothing.
        private string SubmitCore(string json, HostType host, Func<string,bool> targetExists,
            int maxSteps, int maxChars, bool preserveProvenance = false)
        {
            if (json == null || json.Length > maxChars) throw new ArgumentException("Plan exceeds " + maxChars + " characters. Split it: submit at most 12 steps per submit_execution_plan call under the cap, then append:true segments (36 steps total), or for Word/PowerPoint let each segment verify completely and submit the next as a fresh new plan; retain every step id and check exactly.");
            var plan = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(json);
            var steps = plan["steps"] as JArray;
            bool append = Truthy(plan["append"]);
            if (append)
            {
                if (_plan == null || steps == null || steps.Count < 1 || steps.Count > 12)
                    throw new ArgumentException("Append requires an existing plan and 1–12 new steps. Split a larger extension into append segments of at most 12 steps (36 total), or for Word/PowerPoint let each segment verify completely and submit the next as a fresh new plan.");
                var merged = new JArray(Steps.Select(s => s.DeepClone()));
                foreach (var step in steps) merged.Add(step.DeepClone());
                plan = new JObject { ["steps"] = merged }; steps = merged;
            }
            // Fresh segment: a fully verified Word/PowerPoint plan may
            // be followed by a new 1–12 step plan in the same request
            // (a 40-paragraph document or 20-slide deck otherwise hit
            // the 36-step wall with no way forward but a new request).
            // Excel is excluded: its request-coverage obligations
            // (heading/formula/named sheets) are whole-request, and
            // compiled database plans never segment this way. Nothing
            // unverified can be dropped: Complete means every step
            // passed its native checks.
            bool freshSegment = !append && _plan != null && Complete &&
                (host == HostType.Word || host == HostType.PowerPoint) &&
                steps != null && steps.Count >= 1 &&
                steps.Count <= PlanLimits.MaxInitialModelSteps;
            // A replacement plan submitted before anything executed
            // is still an initial plan: allowing maxSteps there let
            // a model submit 12 steps, then immediately replace them
            // with a 36-step plan, bypassing the 1-12 initial bound
            // (append segments are the only growth path). The full
            // bound applies only once execution has started (retain
            // guard below) or on checkpoint resume, which passes a
            // larger maxSteps than the model-plan bound.
            int stepLimit = append ? maxSteps
                : freshSegment ? PlanLimits.MaxInitialModelSteps
                : (_applied.Count > 0 || _started.Count > 0 ||
                   maxSteps != PlanLimits.MaxModelPlanSteps)
                    ? maxSteps : PlanLimits.MaxInitialModelSteps;
            if (steps == null || steps.Count < 1 || steps.Count > stepLimit) throw new ArgumentException("Plan step cap: initial plan 1–12 steps, then append:true segments of at most 12, " + maxSteps + " total; past that, for Word/PowerPoint let each segment verify completely and submit the next as a fresh new plan (no append), retaining every step id and check exactly.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var priorStepIds = new HashSet<string>(
                Steps.Select(x => (string)x["id"]));
            foreach (var token in steps)
            {
                var step = token as JObject;
                if (step == null) throw new ArgumentException("Each step must be an object.");
                string id = Str(step["id"]), tool = Str(step["tool"]);
                // Cosmetic waiver is a compiled-plan privilege only:
                // a model must never mark its own step cosmetic to
                // skip verification. Steps already in the plan (an
                // append merging a compiled plan) keep their flag;
                // checkpoint resume re-enters with an empty plan and
                // loses it — cosmetic steps then verify normally,
                // never silently waived.
                if (!priorStepIds.Contains(id)) step.Remove("cosmetic");
                if (string.IsNullOrWhiteSpace(id) || id.Length > 40 || !ids.Add(id)) throw new ArgumentException("Step IDs must be unique, nonempty and at most 40 characters.");
                // build_database/update_omnix_settings dispatch around
                // BeforeWrite/AfterWrite (compiled-plan replacement /
                // settings confirmation), so as plan steps they would
                // execute unverified, never mark passed, and orphan the
                // remaining steps. They stay direct tools, never steps.
                if (!ToolNames.IsWriteTool(tool) || tool == ToolNames.BuildDatabase ||
                    tool == ToolNames.UpdateOmnixSettings || !(step["args"] is JObject))
                    throw new ArgumentException("Step requires a real Office write tool (not build_database/update_omnix_settings) and args object.");
                SanitizeChecks(step, host, preserveProvenance);
                if(host==HostType.Word && tool==ToolNames.ExecuteOfficeCapability && Str(step["args"]["capability"])=="paragraph.write")
                    WordParagraphWriter.Validate(step["args"]["args"] as JObject);
                if (tool == ToolNames.CreateDataTable && Truthy(step["args"]["uniqueName"]))
                    throw new ArgumentException("Planned creation requires an exact, unused sheet name; automatic suffixes are not allowed.");
                if (tool == ToolNames.CreateDataTable && host == HostType.Excel)
                {
                    var table=ExcelTableBuilder.ValidatePlan(step["args"].ToString(Formatting.None));
                    string destination=(string)table["sheet"];
                    if(!destinations.Add(destination)) throw new ArgumentException("Two creation steps target the same worksheet. Repair one existing sheet rather than recreate it.");
                    if(targetExists!=null && !_applied.Contains(id) && !_started.Contains(id) && targetExists(destination))
                        throw new ArgumentException("Creation destination already exists: "+destination+". No new plan was accepted. Inspect and revise to edit the existing sheet.");
                }
            }
            string coverage = RequestCoverage.Validate(OriginalRequest, steps, host);
            if (coverage != null) throw new ArgumentException(coverage);
            if (freshSegment)
            {
                // A weak model resubmitting the just-verified segment
                // verbatim would duplicate every paragraph/slide: the
                // tracking reset below erases the additive-replay
                // guard. Exact repeats (ids aside) are rejected; a
                // genuinely new segment differs in target or content.
                string segment = SegmentIdentity(steps);
                if (segment == _lastCompletedSegment ||
                    segment == SegmentIdentity(new JArray(Steps.Select(x => x.DeepClone()))))
                    throw new ArgumentException("This segment is identical to the segment just verified. Do not repeat it; submit only new steps or report completion.");
                _lastCompletedSegment = SegmentIdentity(new JArray(Steps.Select(x => x.DeepClone())));
                // Previous segment is fully verified; its checkpoint is
                // superseded by this segment's. Tracking resets so the
                // retain-old-steps guard below cannot block continuation.
                _started.Clear(); _applied.Clear(); _passed.Clear(); _warningContinued.Clear(); _attempts.Clear();
            }
            // A model cannot erase already-executed goals or weaken checks to declare success.
            if (_plan != null && (_applied.Count > 0 || _started.Count > 0))
            {
                foreach (var old in Steps)
                {
                    var next = steps.OfType<JObject>().FirstOrDefault(s => (string)s["id"] == (string)old["id"]);
                    if (next == null || !JToken.DeepEquals(old["checks"], next["checks"]))
                        throw new ArgumentException("After execution starts, retain every step ID and its original postconditions. Repair the operation, not the acceptance criteria.");
                    if (_passed.Contains((string)old["id"]) && !JToken.DeepEquals(old, next))
                        throw new ArgumentException("Do not change an already verified step.");
                }
            }
            // The per-submit cap already bounded the incoming
            // segment (json.Length above); append segments
            // each fit it while the combined plan legitimately
            // exceeds it (segmented Word/deck plans), so the
            // combined bound is the checkpoint cap — a plan
            // that cannot be checkpointed cannot resume.
            int combinedLimit = Math.Max(maxChars,
                PlanLimits.MaxCheckpointChars);
            if (plan.ToString(Formatting.None).Length > combinedLimit) throw new ArgumentException("Combined plan exceeds " + combinedLimit + " characters.");
            var priorIds = new HashSet<string>(
                Steps.Select(x => (string)x["id"]));
            _currentStepId = null;
            _plan = plan;
            _compiledPlan = false;
            _host = host.ToString();
            foreach (var step in Steps)
                if (!priorIds.Contains((string)step["id"]) ||
                    LedgerStateChanged(step, "submitted"))
                    Ledger(step, "submitted",
                        priorIds.Contains((string)step["id"])
                            ? "planned" : "none", "submitted",
                        "append=" + append +
                        ";freshSegment=" + freshSegment);
            Checkpoint();
            return "Plan accepted. OMNIX executes every pending step itself deterministically; the model must not re-call them. " + Summary();
        }

        // Deterministic self-execution (Ali photo 2026-12-22): after
        // submit_execution_plan the model often never called the next
        // execute_office_capability step, so Excel stayed unchanged.
        // OMNIX now runs the accepted plan itself; each step still
        // passes mode/confirmation/skill gates and native checks.
        public List<ToolCall> PendingStepCalls()
        {
            return Steps.Where(s => !_passed.Contains((string)s["id"]) && !_warningContinued.Contains((string)s["id"]) && !_deferred.Contains((string)s["id"]))
                .Select(s => new ToolCall { Name = (string)s["tool"],
                    ArgumentsJson = s["args"].ToString(Formatting.None) }).ToList();
        }

        public bool HasStartedOrApplied { get { return _started.Count > 0 || _applied.Count > 0; } }
        public bool HasPlan { get { return _plan != null; } }

        /// <summary>Id of the next unverified step, or null.</summary>
        public string NextPendingStepId
        {
            get
            {
                // Same pending definition as NextPendingStep /
                // PendingStepCalls: a warning-continued step is done
                // for ordering, so reporting it here made
                // NextPendingStartedOrApplied (and the executor's
                // mismatch auto-continue) act on the wrong step.
                var step = NextPendingStep();
                return step == null ? null : (string)step["id"];
            }
        }

        /// <summary>Tool of the next unverified step, or null.</summary>
        public string NextPendingTool
        {
            get
            {
                var step = NextPendingStep();
                return step == null ? null : (string)step["tool"];
            }
        }

        /// <summary>True when the next pending step may already have
        /// applied (repair semantics; never auto-replay it). A fresh
        /// pending step the model called differently can instead be
        /// executed deterministically by OMNIX itself.</summary>
        public bool NextPendingStartedOrApplied
        {
            get
            {
                string id = NextPendingStepId;
                return id != null &&
                    (_started.Contains(id) || _applied.Contains(id));
            }
        }

        /// <summary>
        /// Registers a deterministically compiled plan (database engine). Same tool,
        /// postcondition, destination and collision validation as a model-submitted
        /// plan; only the step bound differs because code, not the model, authored
        /// every step. RequestCoverage is not re-applied: the compiler is the coverage.
        /// </summary>
        public string SubmitCompiled(JArray steps, HostType host, Func<string,bool> targetExists)
        {
            // Retry after a compiled build that applied nothing (stage 1
            // failed, builder removed its sheet) must not dead-end with
            // "previous plan already started" (Ali bug file 21:04
            // plan_submit_failed ArgumentException). Destination-exists
            // validation below still protects existing data. Any applied
            // step still blocks replacement.
            if (_applied.Count > 0)
                throw new ArgumentException("A previous plan already started executing; finish or verify it before a compiled build.");
            // Validate first, clear after: clearing started/attempts
            // before validation meant a rejected compiled plan
            // (duplicate destination, existing sheet) silently erased
            // the previous plan's additive-replay guard.
            // Bound mirrors DatabaseCompiler.MaxCompiledStages. It was 80,
            // which silently rejected 5 of the 10 shipped Afghan templates
            // (83-113 base stages) before any write started.
            if (steps == null || steps.Count < 1 || steps.Count > PlanLimits.MaxCompiledPlanSteps)
                throw new ArgumentException("Compiled plan requires 1-" + PlanLimits.MaxCompiledPlanSteps + " steps.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in steps)
            {
                var step = token as JObject;
                if (step == null) throw new ArgumentException("Each compiled step must be an object.");
                string id = Str(step["id"]), tool = Str(step["tool"]);
                if (string.IsNullOrWhiteSpace(id) || id.Length > 40 || !ids.Add(id))
                    throw new ArgumentException("Compiled step IDs must be unique and at most 40 characters.");
                if (!ToolNames.IsWriteTool(tool) || tool == ToolNames.BuildDatabase || !(step["args"] is JObject))
                    throw new ArgumentException("Compiled step requires a real write tool and args object.");
                var checks = step["checks"] as JArray;
                if (checks == null || checks.Count < 1 || checks.Count > 12)
                    throw new ArgumentException("Each compiled step requires 1-12 native postconditions.");
                foreach (var c in checks)
                {
                    var checkObj = c as JObject;
                    if (checkObj != null)
                        checkObj["provenance"] = "compiled_native";
                    ValidateCheck(checkObj, host);
                }
                if (tool == ToolNames.CreateDataTable && host == HostType.Excel)
                {
                    var table = ExcelTableBuilder.ValidatePlan(step["args"].ToString(Formatting.None));
                    string destination = (string)table["sheet"];
                    if (!destinations.Add(destination))
                        throw new ArgumentException("Two creation steps target the same worksheet: " + destination);
                    if (targetExists != null && targetExists(destination))
                        throw new ArgumentException("Creation destination already exists: " + destination +
                            ". Existing data was not overwritten. Call build_database again with a different title or sheetSuffix.");
                }
            }
            // Store the JSON round-trip, not the authored JTokens:
            // execution serializes stage.Args and parses it back, so
            // pending identity must be the parsed form (18.0 -> 18,
            // authored nulls, property order). PlanStepIdentity also
            // canonicalizes, belt and braces against db-lists rejecting
            // itself at 0/109 stages.
            _plan = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(
                new JObject { ["steps"] = steps.DeepClone() }
                    .ToString(Formatting.None));
            _host = host.ToString();
            _compiledPlan = true; _checkpointCalls = 0;
            _started.Clear(); _applied.Clear(); _passed.Clear(); _warningContinued.Clear(); _attempts.Clear();
            _currentStepId = null;
            _ledgerState.Clear(); _ledgerChecks.Clear();
            foreach (var step in Steps)
                Ledger(step, "submitted", "none", "submitted",
                    "provenance=compiled_native");
            Checkpoint();
            return "Compiled plan accepted (" + steps.Count + " stages). " + Summary();
        }


        // Weak models emit malformed postconditions (string instead of
        // object, invented kinds) and each rejection burned a slow
        // provider round (Ali bug file 2026-12-21: 3 plan rejections).
        // Repair deterministically: alias known kinds, drop invalid
        // checks, synthesize one native check if none survive. The
        // write itself is still verified by read-back.
        private static void SanitizeChecks(JObject step, HostType host,
            bool preserveProvenance = false)
        {
            var kept = new JArray();
            var checks = step["checks"] as JArray;
            if (checks != null)
                foreach (var token in checks)
                {
                    var c = token as JObject;
                    if (c == null) continue;
                    string kind = (c["kind"] != null && c["kind"].Type == JTokenType.String ? (string)c["kind"] : "").Trim().ToLowerInvariant();
                    if (kind == "cell" || kind == "value") kind = "cell_value";
                    if (kind == "errors" || kind == "error") kind = "no_errors";
                    if (kind == "header") kind = "heading";
                    c["kind"] = kind;
                    // Check provenance is OMNIX-stamped, never
                    // model-claimed (checkpoint resume preserves the
                    // stamp OMNIX itself wrote).
                    if (!preserveProvenance ||
                        !new[]{"model","native_synthesized",
                            "compiled_native"}.Contains(
                                (string)c["provenance"]))
                        c["provenance"] = "model";
                    try { ValidateCheck(c, host); }
                    catch (Exception ex) when (ex is ArgumentException ||
                        ex is InvalidCastException || ex is OverflowException ||
                        ex is FormatException) { continue; }
                    kept.Add(c);
                    if (kept.Count >= 12) break;
                }
            // insert_slide with an exact index: synthesize the exact
            // title/body text checks request coverage requires, so a
            // one-step auto-plan (model or known-intent route) is not
            // rejected PLAN REQUIRED for checks OMNIX can derive
            // deterministically from the step's own arguments.
            if (host == HostType.PowerPoint &&
                (string)step["tool"] == ToolNames.InsertSlide)
            {
                var slideArgs = step["args"] as JObject;
                int slideIndex = slideArgs != null &&
                    slideArgs["index"] != null &&
                    slideArgs["index"].Type == JTokenType.Integer
                    ? (int)slideArgs["index"] : 0;
                if (slideIndex >= 1)
                {
                    foreach (string field in new[] { "title", "body" })
                    {
                        string expected = slideArgs[field] != null &&
                            slideArgs[field].Type == JTokenType.String
                            ? (string)slideArgs[field] : null;
                        if (string.IsNullOrEmpty(expected)) continue;
                        bool present = kept.OfType<JObject>().Any(c =>
                            (string)c["kind"] == "text" &&
                            (string)c["placeholder"] == field &&
                            c["slide"] != null &&
                            c["slide"].Type == JTokenType.Integer &&
                            (int)c["slide"] == slideIndex &&
                            (bool?)c["exact"] == true &&
                            (string)c["text"] == expected);
                        if (!present && kept.Count < 12)
                            kept.Add(new JObject
                            {
                                ["kind"] = "text",
                                ["slide"] = slideIndex,
                                ["placeholder"] = field,
                                ["text"] = expected,
                                ["exact"] = true,
                                ["provenance"] = "native_synthesized"
                            });
                    }
                }
            }
            if (kept.Count == 0)
            {
                var args = step["args"] as JObject;
                if (host == HostType.Excel)
                {
                    // Derive the check from the step's own exact
                    // target (nested capability args included).
                    // Never invent Sheet1!A1: verifying the wrong
                    // sheet passes/fails spuriously. When no target
                    // is derivable, reject with the exact repair so
                    // the model resubmits real checks instead of
                    // OMNIX guessing (verified-write gate). The
                    // derived check is OMNIX-synthesized, so stamp
                    // its provenance for the plan ledger.
                    var derived = PlanCheckSynthesis.DeriveExcelCheck(
                        (string)step["tool"], args);
                    if (derived == null)
                        throw new ArgumentException(
                            "Step " + (string)step["id"] +
                            " has no valid checks and OMNIX cannot derive its exact sheet/address from its args. Resubmit submit_execution_plan with checks:[{kind:\"no_errors\",sheet:\"<exact sheet>\",address:\"<exact address>\"}] for this step; do not guess Sheet1.");
                    derived["provenance"] = "native_synthesized";
                    kept.Add(derived);
                }
                else if (host == HostType.Word)
                    kept.Add(new JObject { ["kind"] = "table_count", ["count"] = 0, ["provenance"] = "native_synthesized" });
                else
                {
                    int slideIndex = args != null &&
                        args["index"] != null &&
                        args["index"].Type == JTokenType.Integer
                        ? (int)args["index"] : 0;
                    kept.Add(new JObject
                    {
                        ["kind"] = "slide_count",
                        ["count"] = slideIndex >= 1 ? slideIndex : 1,
                        ["provenance"] = "native_synthesized"
                    });
                }
            }
            step["checks"] = kept;
        }

        public static void ValidateCheck(JObject c, HostType host)
        {
            if (c == null) throw new ArgumentException("Postcondition must be an object.");
            string kind = Str(c["kind"]);
            string[] allowed = host == HostType.Excel ? new[]{"cell_value","formula","heading","table","no_errors","format","page_setup"} :
                host == HostType.Word ? new[]{"text","paragraph_style","table_count","table_content","paragraph_format"} : new[]{"text","slide_count","shape_bounds","table_content","text_alignment"};
            if (!allowed.Contains(kind)) throw new ArgumentException("Unsupported postcondition for " + host + ": " + kind);
            if (c["provenance"] != null &&
                !new[]{"model","native_synthesized","compiled_native"}
                    .Contains(Str(c["provenance"])))
                throw new ArgumentException("Unknown check provenance.");
            if (host == HostType.Excel && kind == "page_setup")
            {
                // Typed PageSetup postcondition: exact sheet, property,
                // value kind and typed expected value.
                if (string.IsNullOrWhiteSpace(Str(c["sheet"])))
                    throw new ArgumentException("PageSetup checks require exact sheet.");
                string property = Str(c["property"]);
                if (!PageSetupCheck.IsProperty(property))
                    throw new ArgumentException("Unsupported PageSetup property: " + property);
                string valueKind = Str(c["valueKind"]);
                if (!new[]{"bool","int","double","enum","range","text","string"}
                        .Contains(valueKind))
                    throw new ArgumentException("PageSetup check requires a typed valueKind.");
                if (c["value"] == null)
                    throw new ArgumentException("PageSetup check requires the exact expected value.");
                JToken v = c["value"];
                string valueType = v.Type == JTokenType.Boolean
                    ? "boolean" : v.Type == JTokenType.Integer
                    ? "integer" : v.Type == JTokenType.Float
                    ? "float" : v.Type == JTokenType.String
                    ? "string" : "other";
                bool typed = PageSetupCheck.IsTypedValue(valueKind,
                    valueType,
                    v.Type == JTokenType.String
                        ? ((string)v).Length : 0);
                if (!typed)
                    throw new ArgumentException("PageSetup check value does not match its valueKind.");
            }
            else if (host == HostType.Excel && (string.IsNullOrWhiteSpace(Str(c["sheet"])) || string.IsNullOrWhiteSpace(Str(c["address"]))))
                throw new ArgumentException("Excel checks require exact sheet and address.");
            if ((kind == "cell_value" || kind == "formula") && c["value"] == null)
                throw new ArgumentException("Cell/formula checks require the expected computed value.");
            if ((kind == "heading" || kind == "text") && string.IsNullOrWhiteSpace(Str(c["text"])))
                throw new ArgumentException("Text checks require expected nonempty text.");
            if (kind == "heading" && c["aboveTable"] != null &&
                (c["aboveTable"].Type != JTokenType.String || string.IsNullOrWhiteSpace((string)c["aboveTable"])))
                throw new ArgumentException("aboveTable must identify the exact table range on the same sheet.");
            if (c["allowExpansion"] != null &&
                (c["allowExpansion"].Type != JTokenType.Boolean ||
                 (kind != "heading" && kind != "table")))
                throw new ArgumentException("allowExpansion must be a boolean on heading/table checks.");
            if (kind == "table")
            {
                if (c["rows"] != null && (c["rows"].Type != JTokenType.Integer || (int)c["rows"] < 0 || (int)c["rows"] > 511))
                    throw new ArgumentException("Table rows must be an integer between 0 and 511.");
                if (c["headers"] != null)
                {
                    var headers = c["headers"] as JArray;
                    if (headers == null || headers.Count < 1 || headers.Count > 24 ||
                        headers.Any(h => h.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)h) || ((string)h).Length > 100) ||
                        headers.Select(h => (string)h).Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Count)
                        throw new ArgumentException("Table headers require 1–24 unique nonempty names.");
                }
                if (c["keyColumn"] != null || c["keys"] != null)
                {
                    var keys=c["keys"] as JArray;
                    if(c["keyColumn"]==null || c["keyColumn"].Type!=JTokenType.Integer || (int)c["keyColumn"]<1 || (int)c["keyColumn"]>24 ||
                        keys==null || keys.Count>511 || c["rows"]==null || keys.Count!=(int)c["rows"] ||
                        keys.Any(k=>k.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)k) || ((string)k).Length>500) ||
                        keys.Select(k=>(string)k).Distinct(StringComparer.Ordinal).Count()!=keys.Count)
                        throw new ArgumentException("Table keys require a valid keyColumn, exact rows and unique nonempty text IDs in row order.");
                }
            }
            if (kind == "format")
            {
                if (!new[]{"bold","italic","wrapText","fontSize","numberFormat","horizontalAlignment","verticalAlignment"}.Any(k => c[k] != null))
                    throw new ArgumentException("Format checks require at least one explicit formatting property.");
                // Typed values only: a mistyped alignment previously fell
                // through to "general" in the native check and could pass
                // against the wrong formatting.
                foreach (string flag in new[]{"bold","italic","wrapText"})
                    if (c[flag] != null && c[flag].Type != JTokenType.Boolean)
                        throw new ArgumentException(flag + " format check must be boolean.");
                if (c["fontSize"] != null && (c["fontSize"].Type != JTokenType.Integer && c["fontSize"].Type != JTokenType.Float))
                    throw new ArgumentException("fontSize format check must be a number.");
                if (c["numberFormat"] != null && (c["numberFormat"].Type != JTokenType.String || ((string)c["numberFormat"]).Length > 80))
                    throw new ArgumentException("numberFormat format check must be short text.");
                if (c["horizontalAlignment"] != null &&
                    !new[]{"general","left","center","right"}.Contains(Str(c["horizontalAlignment"])))
                    throw new ArgumentException("horizontalAlignment must be general, left, center or right.");
                if (c["verticalAlignment"] != null &&
                    !new[]{"top","center","bottom"}.Contains(Str(c["verticalAlignment"])))
                    throw new ArgumentException("verticalAlignment must be top, center or bottom.");
            }
            // PowerPoint text/shape_bounds checks may name the title/body
            // placeholder instead of a shape index (compiled decks do:
            // placeholder order/count is the master's, not shape 1/2).
            if (host == HostType.PowerPoint && c["placeholder"] != null &&
                (c["placeholder"].Type != JTokenType.String ||
                 ((string)c["placeholder"] != "title" && (string)c["placeholder"] != "body") ||
                 c["slide"] == null || c["slide"].Type != JTokenType.Integer || (int)c["slide"] < 1))
                throw new ArgumentException("Placeholder checks require placeholder title|body and an exact positive slide index.");
            if (kind == "shape_bounds" && c["placeholder"] == null &&
                (c["slide"] == null || c["slide"].Type != JTokenType.Integer || (int)c["slide"] < 1 ||
                 c["shape"] == null || c["shape"].Type != JTokenType.Integer || (int)c["shape"] < 1))
                throw new ArgumentException("Shape bounds require exact positive slide and shape indices.");
            if(kind=="paragraph_style")
            {
                if(c["styleId"]!=null)
                {
                    if(c["styleId"].Type!=JTokenType.Integer || !new[]{-63,-2,-67,-1}.Contains((int)c["styleId"]))
                        throw new ArgumentException("styleId supports Title, Heading1, BodyText or Normal.");
                }
                else if(string.IsNullOrWhiteSpace(Str(c["style"]))) throw new ArgumentException("Style check requires style or styleId.");
            }
            if(kind=="paragraph_format")
            {
                if(c["paragraph"]==null || c["paragraph"].Type!=JTokenType.Integer || (int)c["paragraph"]<1 ||
                    c["fontSize"]==null || c["fontSize"].Type!=JTokenType.Integer || (int)c["fontSize"]<6 || (int)c["fontSize"]>96 ||
                    c["bold"]==null || c["bold"].Type!=JTokenType.Boolean || c["rtl"]==null || c["rtl"].Type!=JTokenType.Boolean ||
                    !new[]{"left","right","center"}.Contains(Str(c["alignment"])))
                    throw new ArgumentException("Paragraph formatting requires paragraph, bounded fontSize, bold, rtl and alignment.");
            }
            if (kind == "formula" && string.IsNullOrWhiteSpace(Str(c["formula"])))
                throw new ArgumentException("Formula checks require the exact formula and expected result.");
            if (kind == "text")
            {
                if (c["text"] == null || c["text"].Type != JTokenType.String || ((string)c["text"]).Length > 10000)
                    throw new ArgumentException("Text checks require at most 10000 characters.");
                // No silent slide 1 / shape 1 / paragraph 1 fallback: a
                // check without its exact target would verify (and pass)
                // against unrelated content.
                if (host == HostType.PowerPoint &&
                    (c["slide"] == null || c["slide"].Type != JTokenType.Integer || (int)c["slide"] < 1 ||
                     (c["placeholder"] == null &&
                      (c["shape"] == null || c["shape"].Type != JTokenType.Integer || (int)c["shape"] < 1))))
                    throw new ArgumentException("PowerPoint text checks require an exact slide and shape index or title/body placeholder.");
                if (host == HostType.Word &&
                    (c["paragraph"] == null || c["paragraph"].Type != JTokenType.Integer || (int)c["paragraph"] < 1))
                    throw new ArgumentException("Word text checks require an exact positive paragraph index.");
                if (c["exact"] != null && c["exact"].Type != JTokenType.Boolean)
                    throw new ArgumentException("exact must be a boolean.");
            }
            if (kind == "table_content")
            {
                var cells = c["cells"] as JArray;
                var first = cells == null || cells.Count == 0 ? null : cells[0] as JArray;
                if (first == null || first.Count < 1 || cells.Count > 64 || first.Count > 24 || cells.Count * first.Count > 64 ||
                    cells.Any(row => !(row is JArray) || ((JArray)row).Count != first.Count ||
                        ((JArray)row).Any(cell => cell.Type != JTokenType.String || ((string)cell).Length > 500)))
                    throw new ArgumentException("Table content requires an exact rectangular matrix of 1–64 text cells, at most 24 columns and 500 characters per cell.");
                foreach (string field in host == HostType.Word ? new[]{"table"} : new[]{"slide","shape"})
                    if (c[field] == null || c[field].Type != JTokenType.Integer || (int)c[field] < 1)
                        throw new ArgumentException("Table content requires an exact positive " + field + " index.");
            }
            if(kind=="text_alignment" && (c["slide"]==null || c["slide"].Type!=JTokenType.Integer || (int)c["slide"]<1 ||
                c["shape"]==null || c["shape"].Type!=JTokenType.Integer || (int)c["shape"]<1 ||
                !new[]{"left","right","center","justify"}.Contains(Str(c["alignment"]))))
                throw new ArgumentException("Text alignment requires exact slide/shape indices and alignment.");
            if (kind == "table_count" || kind == "slide_count")
                if (c["count"] == null || c["count"].Type != JTokenType.Integer || (int)c["count"] < 0)
                    throw new ArgumentException("Count checks require an explicit nonnegative integer.");
        }

        private static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String
                ? (string)token : null;
        }

        private static bool Truthy(JToken token)
        {
            return token != null &&
                ((token.Type == JTokenType.Boolean && (bool)token) ||
                 (token.Type == JTokenType.String &&
                  string.Equals(((string)token).Trim(), "true",
                      StringComparison.OrdinalIgnoreCase)));
        }

        private static string SegmentIdentity(JArray steps)
        {
            var stripped = new JArray(steps.OfType<JObject>().Select(x =>
                new JObject
                {
                    ["tool"] = x["tool"] == null ? null : x["tool"].DeepClone(),
                    ["args"] = x["args"] == null ? null : x["args"].DeepClone(),
                    ["checks"] = x["checks"] == null ? null : x["checks"].DeepClone()
                }));
            return PlanStepIdentity.Canonical(stripped);
        }

        private JObject CurrentStep()
        {
            if (_currentStepId != null)
            {
                var current = Steps.FirstOrDefault(s =>
                    (string)s["id"] == _currentStepId &&
                    !_passed.Contains(_currentStepId));
                if (current != null) return current;
            }
            return NextPendingStep();
        }

        // Truthful verdict: this step passing does not erase an
        // earlier applied step that this write regressed (VerifyAll
        // un-passed it). Reporting PASSED there counted a verified
        // write and let StageRunner/gateway treat the build as
        // progressing cleanly while the plan was actually broken.
        private string AfterWriteVerdict(string id, List<string> failures, HashSet<string> previouslyPassed)
        {
            if (failures.Count > 0)
                return "CHANGE APPLIED, POSTCONDITIONS FAILED: " + id +
                    ". Repair existing content. " +
                    string.Join("; ", failures);
            var regressed = Steps
                .Where(s => (string)s["id"] != id &&
                            previouslyPassed.Contains((string)s["id"]) &&
                            !_passed.Contains((string)s["id"]))
                .Select(s => (string)s["id"]).ToList();
            if (regressed.Count > 0)
                return "CHANGE APPLIED, POSTCONDITIONS FAILED: " + id +
                    " passed but earlier applied step(s) regressed: " +
                    string.Join(", ", regressed.ToArray()) + ". " + Summary();
            return "POSTCONDITIONS PASSED: " + id + ". " + Summary();
        }

        public string BeforeWrite(ToolCall call)
        {
            if (!Required) return null;
            if (_plan == null)
            {
                Ledger(null, "before_write_rejected", "awaiting_plan",
                    "awaiting_plan", "reason=plan_required;tool=" +
                    (call == null ? "unknown" : call.Name));
                return "PLAN REQUIRED: submit_execution_plan before any write. Include exact tool arguments and native postconditions.";
            }
            var step = NextPendingStep();
            if (step == null)
            {
                // No pending step is not the same as complete: a
                // waived functional step keeps Complete false.
                // Claiming completion here contradicted
                // NextAction/Summary and invited a false final answer.
                if (!Complete)
                    return "Plan is NOT complete: a waived functional step has not passed its native checks. Do not repeat writes or claim completion. Inspect the target, verify_execution_plan, then submit a revised repair segment retaining the original checks.";
                Ledger(null, "before_write_rejected", "verified",
                    "verified", "reason=plan_completed;tool=" +
                    (call == null ? "unknown" : call.Name));
                return "Plan already completed. Do not repeat writes. In Word/PowerPoint a further segment may be submitted as a new 1-12 step plan.";
            }
            if (call == null) return "Invalid write arguments.";
            JObject args;
            try { args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}"); } catch { return "Invalid write arguments."; }
            if (!PlanStepIdentity.Matches((string)step["tool"], step["args"],
                    call.Name, args))
            {
                // Compiled-build progression: a stage whose write
                // applied but whose postconditions warned (possible
                // false negative) must not dead-end every later stage
                // with a mismatch rejection — StageRunner continues
                // and final VerifyAll gates success. A later step may
                // run only when every earlier pending step already
                // applied; skipping an unapplied step stays rejected.
                var later = Steps.SkipWhile(x => x != step).Skip(1)
                    .FirstOrDefault(x => !_passed.Contains((string)x["id"]) &&
                        PlanStepIdentity.Matches((string)x["tool"], x["args"],
                            call.Name, args));
                bool earlierApplied = Steps.TakeWhile(x => x != later)
                    .Where(x => !_passed.Contains((string)x["id"]))
                    .All(x => _applied.Contains((string)x["id"]));
                if (later == null || !earlierApplied)
                {
                _currentStepId = null;
                LastPlanRejectionDetail = "stage=" + (string)step["id"] + ";" +
                    PlanStepIdentity.DifferenceDetail((string)step["tool"],
                        step["args"], call.Name, args);
                Ledger(step, "before_write_rejected", "submitted",
                    "submitted", "reason=plan_mismatch;tool=" +
                    call.Name);
                return "Write differs from the next pending plan step (" +
                    (string)step["id"] + "). Inspect the current state, then revise the pending operation if needed.";
                }
                step = later;
            }
            LastPlanRejectionDetail = null;
            string id = (string)step["id"];
            int attempts; _attempts.TryGetValue(id,out attempts);
            if (attempts >= 3)
            {
                // A rejected write must not leave a stale current
                // step for a later MarkApplying/AfterWrite to
                // attribute an unrelated write to.
                _currentStepId = null;
                Ledger(step, "before_write_rejected", "submitted",
                    "exhausted", "reason=attempts_exhausted");
                return "Step exhausted its three execution attempts. Stop and report incomplete; do not create a duplicate deliverable.";
            }
            // Replaying an additive write after successful apply but failed verification duplicates content.
            if ((_applied.Contains(id) || _started.Contains(id)) && IsAdditive(call))
            {
                _currentStepId = null;
                Ledger(step, "before_write_rejected", "applied",
                    "needs_repair", "reason=additive_replay_blocked");
                return "This additive operation may already have applied. Inspect the existing target; revise the pending step to an idempotent repair while retaining its checks. Do not replay creation.";
            }
            _currentStepId = id;
            if (LedgerStateChanged(step, "before_write_accepted"))
                Ledger(step, "before_write_accepted", "submitted",
                    "before_write_accepted", null);
            // Attempts are counted in MarkApplying, not here: BeforeWrite
            // also runs before preview/confirmation, so counting here let
            // three user cancels (nothing applied) exhaust the step.
            return null;
        }

        // Self-execution (v0.2): OMNIX runs accepted plan steps itself,
        // so a model that then re-calls the exact same step (the old
        // habit from before self-execution) must not mutate twice.
        // True only for an exact tool+args match with a step that has
        // already applied (verified or not); a distinct repair write
        // with different arguments is never suppressed here.
        public bool IsExactAppliedStep(ToolCall call, out bool verified)
        {
            verified = false;
            if (!Required || _plan == null || call == null) return false;
            JObject args;
            try { args = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}"); }
            catch { return false; }
            // Two identical steps are a legitimate plan (same write
            // twice, e.g. two identical paragraphs): while an
            // identical step is still pending, the call may be that
            // step, not a duplicate of the applied one.
            foreach (var step in Steps)
            {
                string pid = (string)step["id"];
                if (!_passed.Contains(pid) &&
                    !_warningContinued.Contains(pid) &&
                    !_applied.Contains(pid) &&
                    !_started.Contains(pid) &&
                    PlanStepIdentity.Matches((string)step["tool"],
                        step["args"], call.Name, args))
                    return false;
            }
            foreach (var step in Steps)
            {
                string id = (string)step["id"];
                if (!_applied.Contains(id) && !_passed.Contains(id)) continue;
                if (!PlanStepIdentity.Matches((string)step["tool"], step["args"],
                        call.Name, args)) continue;
                verified = _passed.Contains(id);
                return true;
            }
            return false;
        }

        private static bool IsAdditive(ToolCall call)
        {
            // Only these exact overwrites are intrinsically safe to replay. Other operations
            // must be inspected and revised after a persisted apply intent.
            if (call.Name == ToolNames.ExecuteOfficeCapability)
            {
                try
                {
                    string id = Str(OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(call.ArgumentsJson ?? "{}")["capability"]);
                    // Same replayable set as StageRunner.IsReplaySafe:
                    // replace-style capabilities may be re-executed on
                    // resume/repair; additive ones (conditional rules,
                    // creation) may not.
                    // sheet.heading excluded: it refuses a non-empty
                    // target, so replaying a landed heading throws.
                    if (new[]{"shape.text","shape.format","table.cell_text","table.cell_shading","table.cell_alignment","paragraph.write","range.fill_down","validation.list","validation.custom_formula","validation.decimal","validation.date","validation.text_length","validation.batch","window.freeze_panes","worksheet.tab_color","page.orientation","page.setup","conditional.clear"}.Contains(id)) return false;
                }
                catch { }
            }
            return call.Name != ToolNames.WriteToCell && call.Name != ToolNames.InsertFormula &&
                call.Name != ToolNames.FormatRange && call.Name != ToolNames.HighlightRange;
        }

        public void MarkApplying()
        {
            if (!Required || _plan == null) return;
            var step = CurrentStep();
            if (step != null)
            {
                string id = (string)step["id"];
                int attempts; _attempts.TryGetValue(id, out attempts);
                _attempts[id] = attempts + 1;
                _started.Add(id);
                Ledger(step, "applying", "before_write_accepted",
                    "applying", null);
                Checkpoint();
            }
        }

        public bool TryResume(string request, HostType host, IPlanVerificationHost verifier, bool revalidate = true)
        {
            string command = (request ?? "").Trim().TrimEnd('.', '!', '؟', '?');
            if (!(command == "ادامه" || command == "ادامه بده" || command.Equals("continue", StringComparison.OrdinalIgnoreCase))) return false;
            if (string.IsNullOrWhiteSpace(PreviousCheckpoint) || PreviousCheckpoint.Length > PlanLimits.MaxCheckpointChars || verifier == null) return false;
            var checkpointWriter = SaveCheckpoint;
            try
            {
                SaveCheckpoint = null;
                var saved = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseObjectBounded(PreviousCheckpoint);
                if ((int?)saved["version"] != 2 || (string)saved["host"] != host.ToString()) return false;
                string original = (string)saved["request"];
                var candidate = saved["plan"] as JObject;
                if (string.IsNullOrWhiteSpace(original) || candidate == null) return false;
                OriginalRequest = original;
                // A checkpoint may hold a compiled plan (database
                // stages up to the compiled bound); the model-plan
                // 36-step bound must not be re-imposed here or Stop
                // during a large build can never resume. Full
                // validation below still applies to every step.
                var all = candidate["steps"] as JArray;
                if (all == null || !PlanLimits.IsResumableStepCount(all.Count)) throw new ArgumentException("Invalid checkpoint steps.");
                // Full request coverage is checked against the complete restored plan.
                foreach (var step in all.OfType<JObject>())
                    foreach (var check in (JArray)step["checks"]) ValidateCheck((JObject)check, host);
                string coverage = RequestCoverage.Validate(original, all, host);
                if (coverage != null) throw new ArgumentException(coverage);
                // Submit's normal validation also guards duplicate IDs/tools/arguments.
                _plan = new JObject { ["steps"] = new JArray() };
                SubmitCore(candidate.ToString(Formatting.None), host, null,
                    PlanLimits.MaxCheckpointSteps, PlanLimits.MaxCheckpointChars,
                    preserveProvenance: true);
                var ids = new HashSet<string>(Steps.Select(s => (string)s["id"]));
                foreach (string id in (saved["applied"] as JArray ?? new JArray()).Values<string>())
                    if (ids.Contains(id)) _applied.Add(id);
                foreach (string id in (saved["started"] as JArray ?? new JArray()).Values<string>())
                    if (ids.Contains(id)) _started.Add(id);
                // Warning-continued steps were applied but never
                // passed. Without restoring them, resume treated
                // them as fresh pending steps and PendingStepCalls
                // replayed an already-applied (possibly additive)
                // stage. They re-enter read-back via _applied and
                // still block Complete until they actually pass.
                foreach (string id in (saved["warning"] as JArray ?? new JArray()).Values<string>())
                    if (ids.Contains(id))
                    { _warningContinued.Add(id); _applied.Add(id); }
                foreach (string id in (saved["deferred"] as JArray ?? new JArray()).Values<string>())
                    if (ids.Contains(id))
                    { _deferred.Add(id); _applied.Add(id); }
                var attempts = saved["attempts"] as JObject;
                if (attempts != null) foreach (var a in attempts.Properties())
                    if (ids.Contains(a.Name)) _attempts[a.Name] = Math.Max(0, Math.Min(3, (int)a.Value));
                // Include uncertain writes in read-back, never assume their old passed status.
                foreach (var id in _started) _applied.Add(id);
                SaveCheckpoint = checkpointWriter;
                Ledger(null, "resumed", "checkpoint", "submitted",
                    "applied=" + _applied.Count +
                    ";started=" + _started.Count);
                if (revalidate) VerifyAll(verifier);
                return true;
            }
            catch
            {
                Begin(request, Required);
                return false;
            }
            finally { SaveCheckpoint = checkpointWriter; }
        }

        public string AfterWrite(IPlanVerificationHost host)
        {
            if (!Required || _plan == null) return "";
            var step = CurrentStep();
            if (step == null) return Summary();
            string id = (string)step["id"]; _applied.Add(id);
            var failures = Check(host, step);
            if (failures.Count == 0) _passed.Add(id);
            Ledger(step, failures.Count == 0
                    ? "applied_verified" : "applied_needs_repair",
                "applying",
                failures.Count == 0 ? "verified" : "needs_repair",
                "checkFailures=" + failures.Count);
            var previouslyPassed = new HashSet<string>(_passed);
            // Compiled build: own-stage checks above + one final
            // VerifyAll by the executor; per-stage full re-verify
            // is the O(stages^2) batch removed in v0.3.
            if (!_compiledPlan)
                VerifyAll(host); // A later write can invalidate an earlier accepted result.
            _currentStepId = null;
            return AfterWriteVerdict(id, failures, previouslyPassed);
        }

        public async Task<string> AfterWriteAsync(IPlanVerificationHost host, CancellationToken ct, Action validateScope)
        {
            if (!Required || _plan == null) return "";
            var step = CurrentStep();
            if (step == null) return Summary();
            string id = (string)step["id"]; _applied.Add(id);
            try
            {
                var failures = await CheckAsync(host, step, ct, validateScope).ConfigureAwait(true);
                if (failures.Count == 0) _passed.Add(id);
                Ledger(step, failures.Count == 0
                        ? "applied_verified" : "applied_needs_repair",
                    "applying",
                    failures.Count == 0 ? "verified" : "needs_repair",
                    "checkFailures=" + failures.Count);
                var previouslyPassed = new HashSet<string>(_passed);
                if (!_compiledPlan)
                    await VerifyAllAsync(host, ct, validateScope).ConfigureAwait(true);
                return AfterWriteVerdict(id, failures, previouslyPassed);
            }
            finally
            {
                // Stop during verification: the step stays applied
                // (never assumed passed), but the stale current-step
                // pointer must not attribute the next write to it,
                // and the applied state must reach the checkpoint.
                _currentStepId = null;
                Checkpoint();
            }
        }

        public async Task<string> VerifyAllAsync(IPlanVerificationHost host, CancellationToken ct, Action validateScope, bool onlyUnpassed = false)
        {
            if (_plan == null) return "No execution plan exists.";
            var details = new List<string>();
            try
            {
            foreach (var step in Steps)
            {
                ct.ThrowIfCancellationRequested();
                string id = (string)step["id"];
                if (!_applied.Contains(id)) continue;
                // Verify once: a step already passed as it landed
                // is not re-read in the final pass. Only deferred,
                // waived and never-passed steps are checked here.
                if (onlyUnpassed && _passed.Contains(id)) continue;
                var failures = await CheckAsync(host, step, ct, validateScope).ConfigureAwait(true);
                if (failures.Count == 0) { _passed.Add(id); _warningContinued.Remove(id); _deferred.Remove(id); }
                else { _passed.Remove(id); if (_deferred.Contains(id) && IsCosmetic(step)) { _deferred.Remove(id); _warningContinued.Add(id); } else if (!(_warningContinued.Contains(id) && IsCosmetic(step))) details.Add(id + ": " + string.Join("; ", failures)); }
                string state = failures.Count == 0
                    ? "verified" : "needs_repair";
                if (LedgerStateChanged(step, state))
                    Ledger(step, failures.Count == 0
                            ? "verified_step" : "needs_repair",
                        "applied", state,
                        "checkFailures=" + failures.Count);
            }
            }
            finally
            {
                // Cancellation mid-verify still checkpoints the
                // pass/fail state established so far.
                Checkpoint(true);
            }
            return Summary() + (details.Count == 0 ? "" : "\n" + string.Join("\n", details));
        }

        // Time-sliced verify yield, shared across steps so the
        // final VerifyAll pass slices across stage boundaries too
        // (a fresh gate per step would yield once per step again).
        private readonly UiYieldGate _verifyYieldGate =
            new UiYieldGate();

        private async Task<List<string>> CheckAsync(IPlanVerificationHost host, JObject step, CancellationToken ct, Action validateScope)
        {
            var failures = new List<string>();
            foreach (var token in (JArray)step["checks"])
            {
                // Yield between native operations so UI can paint/Stop; never move
                // Office COM to worker threads. UiPump, not Task.Yield: Yield
                // resumes at Normal priority, ahead of Input, so clicks starved
                // for the whole verify pass (Ali v0.3: pane hung while working).
                // Time-sliced (UiYieldGate): yielding before every
                // one of the final pass's hundreds of checks paid a
                // dispatcher round trip per check; input latency is
                // still bounded by the gate interval + one check,
                // and Stop/scope below stay per-check.
                if (_verifyYieldGate.ShouldYield(
                        UiYieldGate.NowMs()))
                {
                    // Cancellable: Stop behind a flooded
                    // Background queue must land during the
                    // final verify pass too (the pace yield
                    // was made escapable in cycle7; this one
                    // still waited for a queue slot that a
                    // shutdown could abort away entirely).
#if OMNIX_PURE_TEST
                    await UiPump.YieldAsync(ct);
#else
                    if (host is IVisibleOfficeExecutionHost) await UiPump.YieldAsync(ct);
#endif
                }
                ct.ThrowIfCancellationRequested();
                validateScope?.Invoke();
                ct.ThrowIfCancellationRequested();
                failures.AddRange(Check(host, new JObject { ["id"]=step["id"], ["checks"]=new JArray(token.DeepClone()) }));
            }
            return failures;
        }

        public string VerifyAll(IPlanVerificationHost host, bool onlyUnpassed = false)
        {
            if (_plan == null) return "No execution plan exists.";
            var details = new List<string>();
            foreach (var step in Steps)
            {
                string id = (string)step["id"];
                if (!_applied.Contains(id)) continue;
                if (onlyUnpassed && _passed.Contains(id)) continue;
                var failures = Check(host,step);
                if (failures.Count == 0) { _passed.Add(id); _warningContinued.Remove(id); _deferred.Remove(id); }
                else { _passed.Remove(id); if (_deferred.Contains(id) && IsCosmetic(step)) { _deferred.Remove(id); _warningContinued.Add(id); } else if (!(_warningContinued.Contains(id) && IsCosmetic(step))) details.Add(id + ": " + string.Join("; ", failures)); }
                string state = failures.Count == 0
                    ? "verified" : "needs_repair";
                if (LedgerStateChanged(step, state))
                    Ledger(step, failures.Count == 0
                            ? "verified_step" : "needs_repair",
                        "applied", state,
                        "checkFailures=" + failures.Count);
            }
            Checkpoint(true); return Summary() + (details.Count == 0 ? "" : "\n" + string.Join("\n", details));
        }
        private List<string> Check(IPlanVerificationHost host,JObject step)
        {
            var failures=new List<string>();
            foreach(var token in (JArray)step["checks"])
            {
                var check = (JObject)token;
                string kind = (string)check["kind"] ?? "unknown";
                string provenance = (string)check["provenance"] ??
                    "model";
                string address = check["address"] == null ? ""
                    : (string)check["address"];
                string detail = "stepId=" + (string)step["id"] +
                    ";step=" + (string)step["id"] +
                    ";checkKind=" + kind +
                    ";provenance=" + provenance +
                    (check["property"] == null ? ""
                        : ";property=" + (string)check["property"]) +
                    (check["sheet"] == null ? ""
                        : ";sheet=" + (string)check["sheet"]) +
                    (address.Length == 0 ? "" : ";address=" + address);
                // Per-check identity includes the address: one step
                // carries several formula/format checks, and deduping
                // by kind alone hid every check after the first.
                string identity = (string)step["id"] + "|" + kind +
                    "|" + provenance + "|" + address;
                try {
                    string failure=host.CheckPostcondition(check);
                    string result = failure == null
                        ? "check_passed" : "check_failed";
                    // Bounded expected-vs-actual from the checker,
                    // detail-safe (';' is the field separator).
                    string failureDetail = failure == null ? "" :
                        ";failure=" + OfficePostconditions.Describe(
                            failure, 420);
                    string key = identity + "|" + result;
                    if (_ledgerChecks.Add(key))
                        RuntimeDiagnosticJournal.Transition("plan",
                            result, kind, detail + failureDetail +
                            ";fromState=applied;toState=" +
                            (failure == null ? "verified"
                                             : "needs_repair"));
                    // Lane D: every verification check live with
                    // expected vs actual. VerifyAll re-runs every
                    // check after every stage, so emit on first
                    // sight and whenever expected/actual/result
                    // changes — identical repeats are the flood
                    // that dropped 5,531 events, changed actuals
                    // are evidence and always emit.
                    string expectedText =
                        check.ToString(Formatting.None);
                    string actualText = failure ??
                        "readback matched expected";
                    string verifyKey = "verify|" +
                        (string)step["id"] + "|" + kind + "|" +
                        expectedText + "|" + actualText;
                    if (_ledgerChecks.Add(verifyKey))
                        RuntimeDiagnosticJournal
                            .VerificationCheck(
                                failure == null,
                                expectedText, actualText,
                                detail);
                    if(failure!=null) {
                        string prior;
                        if (!_failureState.TryGetValue(identity, out prior) ||
                            prior != failure)
                        {
                            _failureState[identity] = failure;
                            RuntimeDiagnosticJournal.Event(
                                "postcondition_failed", kind, "failed",
                                null, null, detail + failureDetail);
                        }
                        failures.Add(failure);
                    }
                    else _failureState.Remove(identity);
                }
                catch(Exception ex) {
                    string key = identity + "|check_error";
                    if (_ledgerChecks.Add(key))
                        RuntimeDiagnosticJournal.Transition("plan",
                            "check_error", kind, detail +
                            ";fromState=applied;toState=needs_repair" +
                            ";exceptionType=" + ex.GetType().Name +
                            ";hresultHex=0x" +
                            ex.HResult.ToString("X8"));
                    RuntimeDiagnosticJournal.ExceptionEvent(
                        "postcondition_error", kind, "failed",
                        null, ex);
                    string errorExpected =
                        check.ToString(Formatting.None);
                    string errorActual = "check error: " +
                        ex.GetType().Name + " " + ex.Message;
                    if (_ledgerChecks.Add("verify|" +
                            (string)step["id"] + "|" + kind +
                            "|" + errorExpected + "|" +
                            errorActual))
                        RuntimeDiagnosticJournal
                            .VerificationCheck(false,
                                errorExpected, errorActual,
                                detail);
                    failures.Add("Native check could not complete for " + kind + "; inspect the target.");
                }
            }
            return failures;
        }
        public string Summary()
        {
            return _plan == null ? "Plan: required before writing." : "Plan status: " + (Complete ? "verified" : _applied.Count>0 ? "partial" : "planned") + "; " +
                string.Join(", ",Steps.Select(s=>(string)s["id"]+":"+(_passed.Contains((string)s["id"])?"verified":_warningContinued.Contains((string)s["id"])?(IsCosmetic(s)?"waived_cosmetic":"waived_unverified"):_deferred.Contains((string)s["id"])?"deferred":_applied.Contains((string)s["id"])?"needs_repair":"pending")));
        }
        public string Snapshot()
        {
            return new JObject { ["version"]=2, ["host"]=_host, ["request"]=OriginalRequest, ["plan"]=_plan, ["applied"]=new JArray(_applied), ["started"]=new JArray(_started), ["warning"]=new JArray(_warningContinued), ["deferred"]=new JArray(_deferred), ["attempts"]=JObject.FromObject(_attempts), ["status"]=Summary() }.ToString(Formatting.None);
        }
        private void Checkpoint(bool force = false)
        {
            // Compiled build: Snapshot() serializes the whole
            // (up to 240-stage) plan and the history store writes
            // it to disk; doing that at MarkApplying + AfterWrite
            // for every stage was hundreds of full-plan writes per
            // build. Persist every 8th call (~every 4 stages);
            // VerifyAll forces. Resume revalidates native state,
            // so a few stages of checkpoint lag cannot replay a
            // landed create (destination-exists guard).
            if (_compiledPlan && !force &&
                (++_checkpointCalls % 8) != 0)
                return;
            // Persistence failure must not turn an applied Office operation into a retryable write failure.
            try { if(SaveCheckpoint!=null) SaveCheckpoint(Snapshot()); }
            catch(Exception) { /* Native verification remains authoritative. */ }
        }
        public string Envelope()
        {
            return "EXECUTION CONTRACT: " + Summary() + "\nOriginal user request: " + OriginalRequest +
                (_plan==null ? "" : "\nActive immutable acceptance plan: " + _plan.ToString(Formatting.None)) +
                // Context only (resume reads PreviousCheckpoint directly):
                // cap it so a large checkpoint cannot blow the prompt.
                (string.IsNullOrEmpty(PreviousCheckpoint)?"":"\nPrevious task checkpoint (context only; re-inspect before resuming): " +
                    (PreviousCheckpoint.Length <= 12000 ? PreviousCheckpoint
                        : PreviousCheckpoint.Substring(0,
                            char.IsHighSurrogate(PreviousCheckpoint[11999])
                                ? 11999 : 12000) +
                          "…[checkpoint truncated in prompt]")) +
                "\n" + NextAction();
        }
        public string NextAction()
        {
            if (!Required) return "NEXT ACTION: invoke one documented Office tool, then read back any changed state.";
            if (_plan == null)
                return "NEXT ACTION: call submit_execution_plan BEFORE any write. Its args is a JSON object with a steps array. Each step requires id (unique text), tool (exact write tool), args (documented JSON object) and checks (nonempty array of host-specific native postcondition objects). You may inspect the target or get_office_template first; retrieving a template does NOT submit its plan. Do not send the write until submission is accepted.";
            var step = NextPendingStep();
            // Self-execution (v0.2): OMNIX runs accepted steps itself,
            // so after submit_execution_plan the recovery state is
            // normally complete here — report-without-repeating, NOT
            // "execute exactly this next accepted step" (that phrase
            // is only for a pending, not-yet-started step below).
            if (step == null)
            {
                // A waived functional step is neither pending nor
                // passed: never claim it passed.
                if (!Complete)
                    return "NEXT ACTION: plan is NOT complete — a waived functional step has not passed its native checks. Inspect the target and verify_execution_plan, then submit a revised repair segment retaining the original checks. Do not repeat writes or claim completion.";
                return "NEXT ACTION: OMNIX executed the accepted plan itself and all planned steps passed native checks. Report the verified result without repeating writes" + (_host == "Word" || _host == "PowerPoint" ? ", or submit a new 1-12 step plan for the next segment of a longer document/deck." : ".");
            }
            string id = (string)step["id"];
            if (_started.Contains(id) || _applied.Contains(id))
                return "NEXT ACTION: inspect the target and verify_execution_plan before repairing step " + id + ". It may already have applied. Retain the original checks; do not replay additive creation.";
            return "NEXT ACTION: execute exactly this next accepted step: " + step.ToString(Formatting.None) +
                ". Call its \"tool\" with only its \"args\" (native parameters = args; text envelope = {\"tool\":<tool>,\"args\":<args>}); never send id/checks as args. Do not skip it or claim completion early.";
        }
    }
}
