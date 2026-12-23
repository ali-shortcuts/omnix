using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace OMNIX.Core.Agent.Database
{
    /// <summary>How a staged database build ended.</summary>
    public enum StageRunOutcome
    {
        Completed,
        Rejected,           // plan machinery refused the next stage before any write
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
        public int Total;
        public string FailedStageId;
        public string Failure;
        public System.Collections.Generic.List<string> Warnings =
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
                try
                {
                    if (stage == null)
                        return Fail(result, StageRunOutcome.Rejected, null,
                            "stage list contains a null stage");
                    EnsureScope?.Invoke();
                    string rejection = BeforeWrite == null ? null : BeforeWrite(stage);
                    if (rejection != null)
                        return Fail(result, StageRunOutcome.Rejected, stage,
                            "stage " + stage.Id + " rejected: " + rejection);

                    OnPhase?.Invoke(stage, "apply");
                    if (Pace != null) await Pace().ConfigureAwait(true);
                    EnsureScope?.Invoke();
                    try
                    {
                        MarkApplying?.Invoke();
                        Apply(stage);
                        if (!applied) { applied = true; result.Applied++; }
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
                            if (!IsReplaySafe(stage)) throw ex;
                            MarkApplying?.Invoke();
                            Apply(stage);
                            if (!applied) { applied = true; result.Applied++; }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex2)
                        {
                            // Cosmetic COM failure (freeze panes with
                            // no active window, tab colour, banding,
                            // format) must never abort a database
                            // build — the PageSetup FitToPagesTall
                            // class at stage level. Warn, waive,
                            // build everything else; functional
                            // stages still fail the build honestly.
                            if (stage.Cosmetic)
                            {
                                result.Warnings.Add("stage " + stage.Id +
                                    " cosmetic warning: " + ex2.Message);
                                if (OnWarningContinue != null)
                                    OnWarningContinue(stage);
                                result.Completed++;
                                continue;
                            }
                            return Fail(result, StageRunOutcome.ApplyFailed, stage,
                                "stage " + stage.Id + " (" + stage.Description + ") failed: " + ex2.Message +
                                (object.ReferenceEquals(ex, ex2) ? ""
                                    : " (first attempt: " + ex.Message + ")"));
                        }
                    }

                    OnPhase?.Invoke(stage, "verify");
                    var paceVerify = PaceVerify ?? Pace;
                    if (paceVerify != null) await paceVerify().ConfigureAwait(true);
                    string verification = Verify == null
                        ? ""
                        : await Verify(stage).ConfigureAwait(true) ?? "";
                    if (Verify != null &&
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
                                Apply(stage);
                                if (!applied) { applied = true; result.Applied++; }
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
                            if (OnWarningContinue != null)
                                OnWarningContinue(stage);
                        }
                    }
                    if (Verify != null && verification.StartsWith(
                            "POSTCONDITIONS PASSED", StringComparison.Ordinal))
                        result.Verified++;
                    result.Completed++;
                }
                catch (OperationCanceledException)
                {
                    return Fail(result, StageRunOutcome.Stopped, stage,
                        "stopped during stage " + stage.Id + " (" + stage.Description + ")");
                }
                catch (Exception ex)
                {
                    // Seam failures (plan check, reveal, pace, verify) must
                    // preserve exact partial state, never escape as a
                    // generic failure losing completed count/journal.
                    return Fail(result, StageRunOutcome.ApplyFailed, stage,
                        "stage " + stage.Id + " (" + stage.Description +
                        ") failed: " + ex.Message);
                }
            }

            result.Outcome = StageRunOutcome.Completed;
            return result;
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
                        case "validation.list":
                        case "window.freeze_panes":
                        case "worksheet.tab_color":
                        case "page.orientation":
                        case "sheet.heading":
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
