using System;
using System.Collections.Generic;
using System.Linq;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Monitor intelligence: what to record/discover, root-cause rules and
    /// outcome learning. Pure logic over monitor event fields; the monitor
    /// records category/operation/status/detail/duration/provider/model and
    /// exact user-visible error text (secrets redacted), then this layer
    /// classifies why it happened and what to fix next. Learning uses only
    /// anonymized outcome counts — never document values or API keys.
    /// </summary>
    public static class MonitorIntelligence
    {
        public sealed class Diagnosis
        {
            public string RootCause;
            public string NextAction;
            public string Severity;
        }

        public static Diagnosis Diagnose(string category, string operation,
            string status, string detail)
        {
            string text = ((category ?? "") + " " + (operation ?? "") + " " +
                           (status ?? "") + " " + (detail ?? "")).ToLowerInvariant();
            // Ambiguous first: "unverified"/"incomplete" contain
            // "verified"/"complete" and must never diagnose as success.
            if (RuntimeDiagnosticJournal.IsAmbiguousStatus(status) ||
                Contains(text, "outcome=ambiguous", "ambiguous",
                    "unverified", "uncertain", "no_verified_progress",
                    "final_before_readback"))
                return D("ambiguous_outcome", "verify by read-back before claiming success; record verified flag, successful/failed writes and exact stage; never count ambiguous as success", "warning");
            // Verified success before the generic substring rules:
            // a successful build whose detail mentions sheet=/pane/
            // length= was diagnosed as an error root cause.
            if (RuntimeDiagnosticJournal.IsSuccessStatus(status) ||
                Contains(text, "outcome=success", "completed_verified",
                    "checkpoint_verified"))
                return D("verified_success", "record anonymized structure-only recipe; reuse proven shape, never document data", "info");
            if (Contains(text, "training_label_conflict", "label_conflict"))
                return D("training_label_conflict", "quarantine conflicting ids/prompts, keep sourced label, rerun folds; never train on conflict", "error");
            if (Contains(text, "training_retrieval_miss", "retrieval_miss", "recall_drop"))
                return D("training_retrieval_miss", "add hard negatives and fa/en paraphrases, rerank TF-IDF, measure Recall@5/MRR before/after", "warning");
            if (Contains(text, "training_regression", "accuracy_drop", "ece_rise"))
                return D("training_regression", "compare folds, roll back worse parameters, error-weight failures and rerun curriculum", "error");
            if (Contains(text, "training_overfit", "train_test_gap"))
                return D("training_overfit", "hold out more folds, augment paraphrases, reduce repeated easy examples", "warning");
            if (Contains(text, "training_data_gap", "corpus_gap", "no_training_record"))
                return D("training_data_gap", "queue collector cycle for missing kind/host, ingest deduped sourced records, retrain", "warning");
            if (Contains(text, "page_setup", "fittopagestall", "fittopageswide"))
                return D("page_setup_cosmetic", "warn with exact property/stage/sheet/range/HRESULT and continue every database stage; never abort build for print setup", "warning");
            if (Contains(text, "plan_required", "plan_mismatch", "execution_plan"))
                return D("plan_transition", "OMNIX creates/executes small plan itself and auto-continues; never return plan gate as terminal failure", "warning");
            if (Contains(text, "formula", "insert_formula"))
                return D("formula_error", "check function name, argument separator and sheet reference; record capability/tool and exact Office error; use canonical en-US formula", "error");
            if (Contains(text, "export_diagnostics", "export_recipes", "export_report") &&
                Contains(text, "failed", "invalid_path", "cancelled"))
                return D("export_outcome", "record export kind/status/duration/counts only, never destination path; retry save to a user-picked path", "warning");
            if (Contains(text, "skill_required", "skill loaded", "load_skill"))
                return D("skill_gate", "auto-load matching skill once, then deterministic build; never loop load_skill", "warning");
            if (Contains(text, "timeout", "first_token", "provider_stream"))
                return D("provider_slow_or_silent", "show phase/elapsed, bound wait, deterministic rescue for known builds; never resend uncertain turn", "warning");
            if ((status ?? "") == "length" ||
                Contains(text, "finish_length", "text_without_write"))
                return D("model_text_no_write", "text-protocol repair once, then deterministic composition; record exact model text in preview monitor", "warning");
            if (Contains(text, "tool_call", "valid tool", "runtime_failure"))
                return D("model_no_native_tools", "use text tool protocol / deterministic path; every connected model must work", "error");
            if (Contains(text, "badindex", "disp_e", "sheet_missing", "sheet_not_found", "reveal_failed"))
                return D("office_target_missing", "safe-find sheet/range, auto-suffix collision, reveal only after create", "error");
            if (Contains(text, "white", "contrast", "highlight", "bidi", "rtl"))
                return D("ui_contrast_or_bidi", "contrast-gate colours, bidi-isolate mixed fa/en, Arial/Tahoma, check photo point by point", "warning");
            if (Contains(text, "pane_create_failed", "pane_show_failed", "pane_visible_still_false", "e_invalidarg"))
                return D("office_pane_chrome", "non-empty pane caption, verified show/recreate; Office owns dropdown/X", "error");
            if (Contains(text, "composition_compile", "spec_error"))
                return D("composition_spec", "fix exactly named primitive/field, recompile, record operation+entities+stages", "warning");
            return D("unknown", "record exact error text, provider/model, phase, duration and last activity; compare monitor vs actual and add missing particle", "warning");
        }

        private static bool Contains(string text, params string[] needles)
        {
            return needles.Any(n => text.IndexOf(n, StringComparison.Ordinal) >= 0);
        }

        private static Diagnosis D(string cause, string next, string severity)
        {
            return new Diagnosis { RootCause = cause, NextAction = next, Severity = severity };
        }

        /// <summary>Outcome learning summary: success/failure counts by root
        /// cause from (category,operation,status,detail) tuples.</summary>
        public static Dictionary<string, int> LearnFromOutcomes(
            IEnumerable<string[]> events)
        {
            var counts = new Dictionary<string, int>();
            foreach (var e in events ?? Enumerable.Empty<string[]>())
            {
                if (e == null || e.Length < 4) continue;
                string cause = Diagnose(e[0], e[1], e[2], e[3]).RootCause;
                int n; counts.TryGetValue(cause, out n); counts[cause] = n + 1;
            }
            return counts;
        }

        public static void RecordDiagnosis(string category, string operation,
            string status, string detail, string host, string office)
        {
            var d = Diagnose(category, operation, status, detail);
            BugMonitor.RecordStructured(d.Severity, "monitor_intelligence",
                "diagnosis", d.RootCause,
                "monitor diagnosis " + d.RootCause,
                "from=" + category + "/" + operation + "/" + status +
                ";next=" + d.NextAction, 0, null, host, office, null, true);
        }
    }
}
