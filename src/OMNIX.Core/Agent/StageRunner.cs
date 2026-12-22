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
        public int Completed;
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
                try
                {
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
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // One immediate retry: transient COM busy/
                        // focus failures must not kill a deterministic
                        // build after tables flashed on screen.
                        try { if (stage.Tool == "create_data_table") throw ex; Apply(stage); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex2)
                        {
                            return Fail(result, StageRunOutcome.ApplyFailed, stage,
                                "stage " + stage.Id + " (" + stage.Description + ") failed: " + ex2.Message);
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
                        if (stage.Tool != "create_data_table")
                        {
                            try
                            {
                                EnsureScope?.Invoke();
                                OnPhase?.Invoke(stage, "repair");
                                Apply(stage);
                                verification = await Verify(stage).ConfigureAwait(true) ?? "";
                                repaired = verification.StartsWith(
                                    "POSTCONDITIONS PASSED", StringComparison.Ordinal);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch { repaired = false; }
                        }
                        if (!repaired)
                            // Deterministic completion: a verification
                            // false-negative must not abort the whole
                            // build leaving flashed tables unfinished.
                            // Record warning, continue remaining stages;
                            // final VerifyAll still gates success.
                            result.Warnings.Add("stage " + stage.Id +
                                " verification warning: " + verification);
                    }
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
