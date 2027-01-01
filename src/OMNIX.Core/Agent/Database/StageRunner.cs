using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>How a staged database build ended.</summary>
    public enum StageRunOutcome
    {
        Completed,
        Rejected,           // seam refused before that phase's work (pre-write, or pre-verify after apply; Applied tells which)
        ApplyFailed,        // COM/write failure while applying a stage
        VerificationFailed, // applied, postconditions failed, bounded repair did not fix it
        Stopped             // user Stop / document-scope loss at a stage boundary
    }

    /// <summary>
    /// Exact partial state of a staged build: how many stages were verified,
    /// which stage stopped the build and why. The executor reports this
    /// verbatim; nothing here guesses about sheets that may or may not exist.
    /// </summary>
    public sealed class StageRunResult
    {
        public StageRunOutcome Outcome;
        /// <summary>Stages fully processed (verified or warning).</summary>
        public int Completed;
        /// <summary>Stages whose write landed, including one whose
        /// verification was then stopped/failed: Completed alone
        /// under-reported that stage as never applied.</summary>
        public int Applied;
        /// <summary>Stages whose postconditions actually passed. A
        /// verification-warning stage is Completed but never Verified;
        /// progress text must quote this count as "verified".</summary>
        public int Verified;
        /// <summary>Stages whose checks were deferred to the one
        /// final per-sheet verification pass (cosmetic/format/
        /// validation stages). Completed but not yet Verified:
        /// final VerifyAll must pass them before success.</summary>
        public int Deferred;
        /// <summary>Stages whose write was attempted at least once,
        /// including a failed stage that may have partially applied
        /// before throwing (sheet created, then COM died writing
        /// cells). Applied alone under-reported it as never run, so
        /// the created sheet got no citation and no Reject journal
        /// entry — an orphan the user could not undo.</summary>
        public int Attempted;
        /// <summary>The failed/stopped stage's write was attempted
        /// but never confirmed landed: its target may exist and must
        /// be probed/journalled, never assumed absent.</summary>
        public bool FailedStageMayHaveApplied;
        public int Total;
        public string FailedStageId;
        public string Failure;
        public System.Collections.Generic.List<string> Warnings =
            new System.Collections.Generic.List<string>();
        /// <summary>Stage ids whose verification warned, parallel to
        /// Warnings: the monitor needs the exact stage without parsing
        /// warning text (which may carry sheet/field labels).</summary>
        public System.Collections.Generic.List<string> WarningStageIds =
            new System.Collections.Generic.List<string>();
        /// <summary>Ids of stages whose write landed, in order.
        /// Applied is only a count, and a waived cosmetic stage
        /// breaks the "first N stages" prefix assumption, so the
        /// executor's rollback of this build's own sheets keys off
        /// these exact ids (which create stages really landed).</summary>
        public System.Collections.Generic.List<string> AppliedStageIds =
            new System.Collections.Generic.List<string>();

        public bool Success { get { return Outcome == StageRunOutcome.Completed && Warnings.Count == 0; } }
    }

    /// <summary>
    /// Pure staged-build loop, extracted from the tool executor so COM
    /// failure, verification failure and Stop at every stage type can be
    /// simulated in tests without Office. The executor supplies the seams:
    /// plan rejection, the native write, native verification, pacing/reveal
    /// and the request-scope guard. Semantics preserved from the executor:
    /// stages run strictly in order, a verified stage is never re-applied,
    /// creation stages are never replayed as "repair" (that would duplicate
    /// sheets), and an idempotent stage gets exactly one repair re-apply.
    /// Cancellation is reported as Stopped with the exact completed count
    /// instead of vanishing into a generic cancelled bubble; the executor
    /// still rethrows so the request loop aborts.
    /// </summary>
    public sealed class StageRunner
    {
        /// <summary>Null = stage may run; otherwise the rejection reason.</summary>
        public Action<CompiledStage, long, string> OnStageEnd;
        public Func<CompiledStage, string> BeforeWrite;
        /// <summary>Records apply intent (plan checkpoint) before the write.</summary>
        public Action MarkApplying;
        /// <summary>The native write for one stage. Throws on COM failure.</summary>
        public Action<CompiledStage> Apply;
        /// <summary>
        /// Native postcondition check; "POSTCONDITIONS PASSED..." = verified.
        /// Null delegate = no verifier available (stage counts as applied).
        /// </summary>
        public Func<CompiledStage, Task<string>> Verify;
        /// <summary>Visible pacing between reveal and apply.</summary>
        public Func<Task> Pace;
        /// <summary>Pacing before verify; defaults to Pace. Executor sets
        /// a yield-only pace here (teaching mode excepted) so Normal speed
        /// is charged once per stage, not twice.</summary>
        public Func<Task> PaceVerify;
        /// <summary>Stop/document-scope guard; throws OperationCanceledException.</summary>
        public Action EnsureScope;
        /// <summary>Progress/reveal hook: (stage, "apply"|"verify"|"repair").</summary>
        public Action<CompiledStage, string> OnPhase;
        /// <summary>Called when a stage was waived as a warning
        /// (cosmetic apply failure, or verification still failing
        /// after repair) but the build continues: the executor must
        /// advance plan ordering past this stage or the NEXT stage's
        /// write is rejected as a mismatch against this unpassed
        /// step, aborting the build. Final VerifyAll rechecks waived
        /// steps: cosmetic may stay waived, functional may not.</summary>
        public Action<CompiledStage> OnWarningContinue;
        /// <summary>Optional per-stage confirmation gate, awaited
        /// before the stage applies. False stops the build with the
        /// exact completed count (remaining stages not applied).
        /// The executor wires this for a mid-build Edit-&gt;Plan
        /// tightening: stages bypass the per-write confirmation, so
        /// without this gate the remaining stages applied with no
        /// Plan confirmation at all.</summary>
        public Func<CompiledStage, Task<bool>> ConfirmStage;

        public async Task<StageRunResult> RunAsync(IList<CompiledStage> stages)
        {
            var result = new StageRunResult { Total = stages == null ? 0 : stages.Count };
            if (stages == null || stages.Count == 0)
            {
                result.Outcome = StageRunOutcome.Completed;
                return result;
            }

            foreach (var stage in stages)
            {
                // True once this stage's write has landed (apply
                // returned), so cancellation/failure during verify
                // still counts it in Completed: the partial-state
                // report must not claim an applied stage never ran.
                bool applied = false;
                bool attempted = false;
                bool verifyStarted = false;
                bool completedCounted = false;
                bool warningSeam = false;
                var stageWatch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (stage == null)
                        return Fail(result, StageRunOutcome.Rejected, null,
                            "stage list contains a null stage");
                    EnsureScope?.Invoke();
                    string rejection = BeforeWrite == null ? null : BeforeWrite(stage);
                    if (rejection != null)
                    {
                        EndFailed(stage, stageWatch, "rejected");
                        return Fail(result, StageRunOutcome.Rejected, stage,
                            "stage " + stage.Id + " rejected: " + rejection);
                    }

                    if (ConfirmStage != null &&
                        !await ConfirmStage(stage).ConfigureAwait(true))
                        return Fail(result, StageRunOutcome.Stopped, stage,
                            "confirmation declined before stage " + stage.Id +
                            " (" + stage.Description +
                            "); remaining stages were not applied");
                    OnPhase?.Invoke(stage, "apply");
                    if (Pace != null) await Pace().ConfigureAwait(true);
                    EnsureScope?.Invoke();
                    // MarkApplying (plan checkpoint/journal)
                    // runs BEFORE the apply try: its throw
                    // attempted no write, so the outer seam
                    // handler classifies it rejected. Inside
                    // the try it was retried and labelled
                    // apply_failed with Attempted=0. (Retry
                    // and repair MarkApplying stay inside
                    // their tries: a write already attempted
                    // or landed there.)
                    MarkApplying?.Invoke();
                    try
                    {
                        if (!attempted) { attempted = true; result.Attempted++; }
                        Apply(stage);
                        if (!applied) { applied = true; result.Applied++; result.AppliedStageIds.Add(stage.Id); }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // One immediate retry: transient COM busy/
                        // focus failures must not kill a deterministic
                        // build after tables flashed on screen. Only
                        // replay-safe stages: an additive stage (sheet
                        // creation, conditional-format rule, chart…)
                        // may have partially applied before throwing,
                        // and replaying it duplicates content — the
                        // same rule ExecutionPlan.IsAdditive enforces
                        // for model writes.
                        try
                        {
                            if (!IsReplaySafe(stage)) throw;
                            MarkApplying?.Invoke();
                            if (!attempted) { attempted = true; result.Attempted++; }
                            Apply(stage);
                            if (!applied) { applied = true; result.Applied++; result.AppliedStageIds.Add(stage.Id); }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex2)
                        {
                            // Cosmetic COM failure (freeze panes with
                            // no active window, tab colour, banding,
                            // format) must never abort a database
                            // build. Warn, waive, build everything
                            // else; functional stages still fail the
                            // build honestly with an end particle.
                            if (stage.Cosmetic)
                            {
                                result.Warnings.Add("stage " + stage.Id +
                                    " cosmetic warning: " + ex2.Message);
                                if (OnWarningContinue != null)
                                    OnWarningContinue(stage);
                                result.Completed++;
                                EndFailed(stage, stageWatch, "warning");
                                continue;
                            }
                            if (attempted && !applied)
                                result.FailedStageMayHaveApplied = true;
                            EndFailed(stage, stageWatch, "apply_failed");
                            return Fail(result, StageRunOutcome.ApplyFailed, stage,
                                "stage " + stage.Id + " (" + stage.Description + ") failed: " + ex2.Message +
                                (object.ReferenceEquals(ex, ex2) ? ""
                                    : " (first attempt: " + ex.Message + ")"));
                        }
                    }

                    // Stop pressed DURING the apply must land now,
                    // not after a verify pass: check scope before
                    // any further COM work (Ctrl+C <2s budget).
                    EnsureScope?.Invoke();
                    OnPhase?.Invoke(stage, "verify");
                    var paceVerify = PaceVerify ?? Pace;
                    if (paceVerify != null) await paceVerify().ConfigureAwait(true);
                    verifyStarted = Verify != null;
                    string verification = Verify == null
                        ? ""
                        : await Verify(stage).ConfigureAwait(true) ?? "";
                    bool deferredNow = Verify != null &&
                        verification.StartsWith(
                            "POSTCONDITIONS DEFERRED",
                            StringComparison.Ordinal);
                    if (deferredNow) result.Deferred++;
                    if (Verify != null && !deferredNow &&
                        !verification.StartsWith("POSTCONDITIONS PASSED", StringComparison.Ordinal))
                    {
                        // Bounded self-repair: idempotent stages
                        // (format/validation/fill/freeze) are re-applied once
                        // and re-verified; creation is never replayed, so a
                        // retry can never duplicate a sheet. Stop is checked
                        // again before the repair write.
                        bool repaired = false;
                        if (IsReplaySafe(stage))
                        {
                            try
                            {
                                EnsureScope?.Invoke();
                                OnPhase?.Invoke(stage, "repair");
                                MarkApplying?.Invoke();
                                if (!attempted) { attempted = true; result.Attempted++; }
                                Apply(stage);
                                if (!applied) { applied = true; result.Applied++; result.AppliedStageIds.Add(stage.Id); }
                                EnsureScope?.Invoke();
                                verification = await Verify(stage).ConfigureAwait(true) ?? "";
                                repaired = verification.StartsWith(
                                    "POSTCONDITIONS PASSED", StringComparison.Ordinal);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception repairEx)
                            {
                                repaired = false;
                                verification += " (repair failed: " +
                                    repairEx.Message + ")";
                            }
                        }
                        if (!repaired)
                            // Deterministic completion: a verification
                            // false-negative must not abort the whole
                            // build leaving flashed tables unfinished.
                            // Record warning, continue remaining stages;
                            // final VerifyAll still gates success.
                        {
                            result.Warnings.Add("stage " + stage.Id +
                                " verification warning: " + verification);
                            result.WarningStageIds.Add(stage.Id);
                            // Count completion BEFORE the seam:
                            // a throwing OnWarningContinue
                            // (journal/plan-order advance) left
                            // the warned stage in Warnings and
                            // Applied but out of Completed, so
                            // the partial-state report the
                            // rollback journal relies on
                            // contradicted itself.
                            result.Completed++;
                            completedCounted = true;
                            // The seam (plan-order advance /
                            // journal) is what can stop the
                            // build here, not the verification:
                            // the warning is already recorded
                            // and counted, so its throw is a
                            // seam rejection (like PaceVerify),
                            // never verification_failed — that
                            // label blamed the stage's
                            // postconditions for a journal/plan
                            // failure and pointed the terminal
                            // particle at the NEXT stage.
                            warningSeam = true;
                            if (OnWarningContinue != null)
                                OnWarningContinue(stage);
                            warningSeam = false;
                        }
                    }
                    bool verifiedNow = Verify != null &&
                        verification.StartsWith(
                            "POSTCONDITIONS PASSED", StringComparison.Ordinal);
                    if (verifiedNow) result.Verified++;
                    if (!completedCounted) result.Completed++;
                    // Monitor particle must never fail the build it
                    // observes (a throwing journal turned a verified
                    // stage into verification_failed + a second end
                    // particle).
                    try
                    {
                        if (OnStageEnd != null)
                            OnStageEnd(stage, stageWatch.ElapsedMilliseconds,
                                verifiedNow ? "verified"
                                : deferredNow ? "deferred"
                                : Verify == null ? "unverified" : "warning");
                    }
                    catch { }
                }
                catch (OperationCanceledException)
                {
                    if (attempted && !applied)
                        result.FailedStageMayHaveApplied = true;
                    EndFailed(stage, stageWatch, "stopped");
                    return Fail(result, StageRunOutcome.Stopped, stage,
                        "stopped during stage " + stage.Id + " (" + stage.Description + ")");
                }
                catch (Exception ex)
                {
                    // Seam failures (plan check, reveal, pace, verify) must
                    // preserve exact partial state, never escape as a
                    // generic failure losing completed count/journal.
                    // A seam failure AFTER the write landed (verify
                    // throwing) is a verification failure, not an
                    // apply failure: Applied already counts the stage.
                    if (attempted && !applied)
                        result.FailedStageMayHaveApplied = true;
                    // A seam throw before any write attempt
                    // (plan check, reveal, pace) is a
                    // rejection, not an apply failure: the
                    // monitor/partial report claimed a write
                    // failure (and possibly-created sheet)
                    // though Attempted stayed 0.
                    // Applied but Verify never ran (verify
                    // reveal / PaceVerify seam): rejected, not
                    // verification_failed — no postcondition
                    // was ever checked. Applied=1 stays exact.
                    bool verifyFailed = applied && verifyStarted &&
                                        !warningSeam;
                    EndFailed(stage, stageWatch,
                        verifyFailed ? "verification_failed"
                        : attempted && !applied ? "apply_failed"
                        : "rejected");
                    return Fail(result,
                        verifyFailed ? StageRunOutcome.VerificationFailed
                        : attempted && !applied
                            ? StageRunOutcome.ApplyFailed
                            : StageRunOutcome.Rejected, stage,
                        "stage " + stage.Id + " (" + stage.Description +
                        ") failed: " + ex.Message);
                }
            }

            result.Outcome = StageRunOutcome.Completed;
            return result;
        }

        /// <summary>Verify-once policy (312s build): cosmetic,
        /// format and validation stages are NOT read back one by
        /// one as they land — each such read-back was a COM round
        /// trip plus a UiPump yield per column, and the final
        /// VerifyAll then re-read every one of them anyway. Their
        /// checks run exactly once, in the final pass, after the
        /// whole sheet exists. Functional stages (create, fill,
        /// totals, summary, aggregate) still verify immediately:
        /// a wrong formula must surface before later stages build
        /// on it. Validation checks are no_errors over the sample
        /// range; the validation apply itself throws on COM
        /// failure, so deferring its read-back loses no gate.</summary>
        public static bool CanDeferVerification(CompiledStage stage)
        {
            if (stage == null) return false;
            if (stage.Cosmetic) return true;
            if (stage.Tool == "format_range") return true;
            string id = stage.Id ?? "";
            return id.StartsWith("db-validate-",
                StringComparison.Ordinal);
        }

        /// <summary>Whether verifying this stage needs a
        /// full-workbook calculation first (batch mode is
        /// manual). The executor used to CalculateNow before
        /// EVERY non-deferred stage — 35-68 full recalcs of a
        /// growing SUMIFS workbook per build, defeating the
        /// batch. Only checks that read computed state need
        /// it: no_errors (error values surface on calc; a
        /// passed stage is never rechecked by the final
        /// onlyUnpassed pass, so this gate stays), cell_value
        /// on anything but this stage's own literal write, and
        /// unknown kinds (fail closed). Formula checks
        /// range.Calculate() themselves in the postcondition,
        /// and heading/table/format/text are structural.</summary>
        public static bool NeedsFullCalculation(
            CompiledStage stage)
        {
            if (stage == null || stage.Checks == null)
                return false;
            foreach (var token in stage.Checks)
            {
                var check = token as Newtonsoft.Json.Linq.JObject;
                if (check == null) return true;
                string kind = (string)check["kind"] ?? "";
                switch (kind)
                {
                    case "heading":
                    case "table":
                    case "table_count":
                    case "format":
                    case "text":
                    case "formula":
                    case "page_setup":
                        break;
                    case "cell_value":
                        // Totals-label stages write the literal
                        // they then read back: fresh without calc.
                        // Batched totals carry the label as a
                        // literal cell beside the SUM formulas.
                        if (stage.Tool == "insert_formula" &&
                            stage.Args != null &&
                            stage.Args["cells"] is
                                Newtonsoft.Json.Linq.JArray cells)
                        {
                            bool literal = false;
                            foreach (var cell in cells)
                            {
                                var cellObj = cell as
                                    Newtonsoft.Json.Linq.JObject;
                                if (cellObj != null &&
                                    (string)cellObj["address"] ==
                                        (string)check["address"] &&
                                    cellObj["value"] != null &&
                                    Newtonsoft.Json.Linq.JToken
                                        .DeepEquals(cellObj["value"],
                                            check["value"]))
                                    literal = true;
                            }
                            if (!literal) return true;
                            break;
                        }
                        if (stage.Tool != "write_to_cell")
                            return true;
                        var written = stage.Args == null
                            ? null : stage.Args["value"];
                        if (written != null &&
                            written.Type ==
                                Newtonsoft.Json.Linq.JTokenType
                                    .Object)
                            return true; // {formula} cell object
                        break;
                    default:
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A stage may be re-applied (transient-failure retry or
        /// verification repair) only when applying it twice converges
        /// to the same document state. Exact overwrites and the
        /// compiled design capabilities (fill/validation/freeze/tab/
        /// page) qualify; creation and additive capabilities
        /// (conditional-format rules add one rule per apply, charts,
        /// slides…) never do, and an unknown capability fails closed.
        /// </summary>
        public static bool IsReplaySafe(CompiledStage stage)
        {
            if (stage == null) return false;
            switch (stage.Tool)
            {
                case "write_to_cell":
                case "insert_formula":
                case "format_range":
                case "highlight_range":
                    return true;
                case "execute_office_capability":
                    var token = stage.Args == null
                        ? null : stage.Args["capability"];
                    string capability = token != null &&
                        token.Type == Newtonsoft.Json.Linq.JTokenType.String
                        ? (string)token : null;
                    switch (capability)
                    {
                        case "range.fill_down":
                        case "range.hide_columns": // set Hidden=true converges
                        case "validation.list":
                        case "validation.custom_formula":
                        case "validation.decimal":
                        case "validation.date":
                        case "validation.text_length":
                            // ReplaceValidation deletes then adds:
                            // re-applying any typed validation
                            // converges to the same rule.
                            return true;
                        case "validation.batch":
                            // Replay-safe iff every item is a
                            // typed validation (above); an unknown
                            // item kind fails closed.
                            var batchArgs = stage.Args["args"] as
                                Newtonsoft.Json.Linq.JObject;
                            var items = batchArgs == null ? null
                                : batchArgs["items"] as
                                    Newtonsoft.Json.Linq.JArray;
                            if (items == null || items.Count == 0)
                                return false;
                            foreach (var item in items)
                            {
                                var itemObj = item as
                                    Newtonsoft.Json.Linq.JObject;
                                string itemCapability = itemObj == null
                                    ? null
                                    : (string)itemObj["capability"];
                                switch (itemCapability)
                                {
                                    case "validation.list":
                                    case "validation.custom_formula":
                                    case "validation.decimal":
                                    case "validation.date":
                                    case "validation.text_length":
                                        break;
                                    default:
                                        return false;
                                }
                            }
                            return true;
                        case "window.freeze_panes":
                        case "worksheet.tab_color":
                        case "page.orientation":
                        case "page.setup": // set-properties converge
                        // sheet.heading refuses a non-empty target:
                        // re-applying a landed heading always throws,
                        // so it is NOT replay-safe.
                        case "shape.text":
                        case "shape.format":
                        case "table.cell_text":
                        case "table.cell_shading":
                        case "table.cell_alignment":
                        case "paragraph.write":
                        case "conditional.clear":
                            return true;
                        default:
                            return false;
                    }
                default:
                    return false;
            }
        }

        // Failure end particle: without it the stage that stopped
        // the build had no duration/outcome event at all (only the
        // executor's terminal summary), so the monitor could not
        // tell how long the failing stage ran.
        private void EndFailed(CompiledStage stage,
            System.Diagnostics.Stopwatch watch, string outcome)
        {
            if (stage == null || OnStageEnd == null) return;
            try { OnStageEnd(stage, watch.ElapsedMilliseconds, outcome); }
            catch { }
        }

        private static StageRunResult Fail(StageRunResult result,
            StageRunOutcome outcome, CompiledStage stage, string failure)
        {
            result.Outcome = outcome;
            result.FailedStageId = stage == null ? null : stage.Id;
            result.Failure = failure;
            return result;
        }
    }
}
