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
            status = (status ?? "").Trim();
            string text = ((category ?? "") + " " + (operation ?? "") + " " +
                           (status ?? "") + " " + (detail ?? "")).ToLowerInvariant();
            // Explicit failure beats success-shaped status and
            // generic rules: outcome=failure on a "success" status
            // was masked as verified_success.
            string outcomeToken =
                (RuntimeDiagnosticJournal.ExtractDetailToken(
                    detail, "outcome") ?? "").ToLowerInvariant();
            // Persian/Arabic digits in counts (failedWrites=۲)
            // matched neither zero nor nonzero ASCII regexes.
            var digitFold = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
                digitFold.Append(c >= '۰' && c <= '۹'
                    ? (char)('0' + (c - '۰'))
                    : c >= '٠' && c <= '٩'
                        ? (char)('0' + (c - '٠')) : c);
            text = digitFold.ToString();
            // Negated flags are not evidence: ambiguous=false /
            // unverified=false must not diagnose as ambiguous.
            // Negated flags for EVERY failure/ambiguity marker:
            // failed=false / error=false / mismatch=false turned
            // a verified formula success into formula_error.
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"\b(ambiguous|unverified|uncertain|partial|incomplete|failed|failure|errorcode|error|errors|mismatch|timeout)\s*=\s*(false|none|no)\b",
                "");
            text = text.Replace("outcome=ambiguous=false", "");
            // Prose negations / zero counts in words: "not
            // ambiguous", "no error", "error-free", "0 errors"
            // diagnosed ambiguous/failure on verified successes.
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"\b(not|no|never|without)\s+(ambiguous|uncertain|unverified|incomplete|partial|errors?|failures?|failed|timeouts?|mismatches?)\b",
                "");
            text = System.Text.RegularExpressions.Regex.Replace(
                text, @"\b(error|failure|timeout|mismatch|fault)[-_ ]free\b", "");
            // errorless/faultless and colon forms (failures: zero,
            // errors: none, failed: none) are clean, not failures.
            text = System.Text.RegularExpressions.Regex.Replace(
                text, @"\b(errorless|faultless|failureless)\b", "");
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"\b(ambiguous|unverified|uncertain|partial|incomplete|failed|failure|failures|errorcode|error|errors|mismatch|mismatches|timeout|timeouts|exceptions)\s*:\s*(false|none|no|zero)\b",
                "");
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"\b(0|zero|no)\s+(errors?|failures?|failed|exceptions?|mismatches?|timeouts?)\b",
                "");
            // Zero counts are not failures: errorCount=0 /
            // failedWrites=0 turned verified formula successes into
            // formula_error diagnoses.
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"\b(errorcount|error_count|failurecount|failure_count|errorcode|errors|error|failedwrites|failed|failures|failure|exceptioncount|exceptions|mismatches|mismatch|mismatchcount|timeoutcount|ambiguouscount|partialcount|errorrate|error_rate|failurerate|failure_rate|ambiguous|uncertain|partial|incomplete|unverified|timeouts|timeout)\s*[:=]\s*0+(\.0+)?%?(?![\d.])",
                "");
            // Budgets/measurements are not events: a success
            // carrying timeoutMs=30000 / first_token_ms=120 was
            // diagnosed provider_slow_or_silent.
            text = System.Text.RegularExpressions.Regex.Replace(
                text,
                @"\b(timeoutms|timeout_ms|timeout|first_token_ms|firsttokenms)\s*[:=]\s*\d+",
                "");
            // Substring traps: whitelist is not white/contrast,
            // panel is not pane chrome, subtitle is not a title.
            // impartial/Japanese/stylesheet/entitled/
            // whiteboard fired partial/pane/sheet/title/white.
            text = text.Replace("impartial", "")
                .Replace("japanese", "")
                .Replace("stylesheet", "")
                .Replace("entitled", "")
                .Replace("whiteboard", "");
            text = text.Replace("whitespace", "")
                .Replace("whitelisted", "")
                .Replace("whitelist", "")
                .Replace("panel", "")
                .Replace("subtitle", "");
            // A success status is success unless the detail carries
            // an actual failure/ambiguity marker: keyword families
            // below (formula/pane/length/sheet) otherwise turned
            // verified successes into errors.
            // Bare ambiguous/uncertain/partial/incomplete and
            // nonzero exception counts are ambiguity too: the
            // gate checked only outcome=ambiguous, so
            // "ambiguous=true" success diagnosed verified_success
            // and the ambiguous branch below was unreachable.
            bool ambiguousMarker = Contains(text,
                    "outcome=ambiguous", "ambiguous", "uncertain",
                    "partial", "incomplete", "unverified",
                    "verified=false", "no_verified_progress",
                    "final_before_readback",
                    // Prose unverified: "not verified",
                    // "verification pending", "awaiting
                    // readback" diagnosed verified_success.
                    "not verified", "never verified",
                    "not yet verified", "no verification",
                    "verification pending", "pending verification",
                    "readback pending", "pending readback",
                    "awaiting readback", "awaiting verification") ||
                System.Text.RegularExpressions.Regex.IsMatch(text,
                    @"\b(verified|outcome)\s*:\s*(false|ambiguous)\b") ||
                System.Text.RegularExpressions.Regex.IsMatch(text,
                    @"\b(exceptioncount|exceptions|failedwrites|errorcount|error_count|failurecount|failure_count|failures|failed|errors|errorrate|error_rate|failurerate|failure_rate)\s*[:=]\s*\+?(?:0*[1-9]|0+\.0*[1-9])");
            // verified=false / failedWrites>0 is ambiguous even
            // with a success status (dual monitor must agree with
            // OutcomeOf; Diagnose said verified_success).
            // mon2207d26/mon0907d27: worst duplicate wins, shared
            // write-evidence rule (signed/fractional forms).
            bool unverifiedWrites =
                RuntimeDiagnosticJournal
                    .HasUnverifiedWriteEvidence(detail);
            if (unverifiedWrites) ambiguousMarker = true;
            // mon0937: an explicit recorded rootCause was hidden
            // behind verified_success whenever the status read
            // success. A real explicit cause outranks the success
            // label; placeholders/secrets/page_setup_cosmetic do
            // not. Ambiguity still wins over the explicit cause.
            string explicitCause = RuntimeDiagnosticJournal
                .ExtractDetailToken(detail, "rootCause");
            if (!ambiguousMarker &&
                !string.IsNullOrEmpty(explicitCause) &&
                explicitCause.Length <= 100 &&
                !IsPlaceholderCause(explicitCause) &&
                !IsSecretShapedCause(explicitCause) &&
                !string.Equals(explicitCause,
                    "page_setup_cosmetic",
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(explicitCause,
                    "verified_success",
                    StringComparison.OrdinalIgnoreCase))
                return D(explicitCause.ToLowerInvariant(),
                    "explicit root cause recorded by the emitting particle; fix that stage and verify by read-back",
                    RuntimeDiagnosticJournal.IsFailureStatus(status)
                        ? "error" : "warning");
            if (RuntimeDiagnosticJournal.IsSuccessStatus(status) &&
                !ambiguousMarker &&
                !Contains(text, "outcome=failure",
                    "failed", "failure", "error", "timeout",
                    "mismatch"))
                return D("verified_success", "record anonymized structure-only recipe; reuse proven shape, never document data", "info");
            if (RuntimeDiagnosticJournal.IsSuccessStatus(status) &&
                ambiguousMarker)
                return D("ambiguous_outcome", "verify by read-back before claiming success; record verified flag, successful/failed writes and exact stage; never count ambiguous as success", "warning");
            // Exact subsystem first: composition_compile/
            // spec_error detail words (incomplete/formula/
            // sheet) stole the diagnosis from composition_spec.
            if (Contains(text, "composition_compile", "spec_error"))
                return D("composition_spec", "fix exactly named primitive/field, recompile, record operation+entities+stages", "warning");
            // Ambiguous first: "unverified"/"incomplete" contain
            // "verified"/"complete" and must never diagnose as success.
            if (unverifiedWrites ||
                RuntimeDiagnosticJournal.IsAmbiguousStatus(status) ||
                Contains(text, "outcome=ambiguous", "ambiguous",
                    "unverified", "verified=false", "uncertain",
                    "no_verified_progress", "final_before_readback",
                    "not verified", "verification pending",
                    "readback pending", "awaiting readback") ||
                System.Text.RegularExpressions.Regex.IsMatch(text, @"failedwrites\s*=\s*[1-9]"))
                return D("ambiguous_outcome", "verify by read-back before claiming success; record verified flag, successful/failed writes and exact stage; never count ambiguous as success", "warning");
            if (RuntimeDiagnosticJournal.IsAmbiguousStatus(status) ||
                outcomeToken == "ambiguous")
                // Ambiguous STATUS first: "unverified"/"incomplete"
                // contain "verified"/"complete". A mere mention in
                // detail no longer masks a specific cause.
                return D("ambiguous_outcome", "verify by read-back before claiming success; record verified flag, successful/failed writes and exact stage; never count ambiguous as success", "warning");
            if (outcomeToken == "failure" ||
                RuntimeDiagnosticJournal.IsFailureStatus(status))
            {
                // fall through to specific causes below
            }
            else if ((RuntimeDiagnosticJournal.IsSuccessStatus(status) ||
                outcomeToken == "success") && !ambiguousMarker &&
                !Contains(text, "outcome=failure",
                    "failed", "failure", "error", "timeout",
                    "mismatch"))
                // Same markers as the early gate: mismatch=2 in a
                // success status fell through to here and still
                // diagnosed verified_success.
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
            if (Contains(text, "timeout", "first_token", "provider_stream"))
                return D("provider_slow_or_silent", "show phase/elapsed, bound wait, deterministic rescue for known builds; never resend uncertain turn", "warning");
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
            if (Contains(text, "badindex", "disp_e", "sheet missing", "sheet not found"))
                return D("office_target_missing", "safe-find sheet/range, auto-suffix collision, reveal only after create", "error");
            if (Contains(text, "tool_call", "tool_call_missing",
                    "invalid_tool_call", "runtime_failure"))
                return D("model_no_native_tools", "use text tool protocol / deterministic path; every connected model must work", "error");
            if (Contains(text, "badindex", "disp_e", "sheet_missing", "sheet_not_found", "reveal_failed"))
                return D("office_target_missing", "safe-find sheet/range, auto-suffix collision, reveal only after create", "error");
            if (Contains(text, "white", "contrast", "highlight", "bidi", "rtl"))
                return D("ui_contrast_or_bidi", "contrast-gate colours, bidi-isolate mixed fa/en, Arial/Tahoma, check photo point by point", "warning");
            if (Contains(text, "pane_create_failed", "pane_show_failed", "pane_visible_still_false", "e_invalidarg"))
                return D("office_pane_chrome", "non-empty pane caption, verified show/recreate; Office owns dropdown/X", "error");
            if (Contains(text, "composition_compile", "spec_error"))
                return D("composition_spec", "fix exactly named primitive/field, recompile, record operation+entities+stages", "warning");
            // Nonzero failure counts inside a success status are
            // a partial/ambiguous outcome, never verified success
            // (failedWrites=2 fell through every family to here).
            if (System.Text.RegularExpressions.Regex.IsMatch(text,
                    @"\b(failedwrites|errorcount|error_count|failurecount|failure_count|failures|failed|errors|errorrate|error_rate|failurerate|failure_rate|exceptioncount|exceptions)\s*[:=]\s*\+?(?:0*[1-9]|0+\.0*[1-9])"))
                return D("ambiguous_outcome", "verify by read-back before claiming success; record verified flag, successful/failed writes and exact stage; never count ambiguous as success", "warning");
            // Fallthrough success must honor the same markers the
            // early gate checks: outcome=failure in detail with a
            // success status (and outcome=success with a failed
            // status) both diagnosed verified_success here.
            bool failureMarker = Contains(text, "outcome=failure",
                    "failed", "failure", "error", "timeout",
                    "mismatch") ||
                RuntimeDiagnosticJournal.IsFailureStatus(status);
            if (!failureMarker && !ambiguousMarker &&
                (RuntimeDiagnosticJournal.IsSuccessStatus(status) ||
                Contains(text, "outcome=success", "completed_verified",
                    "checkpoint_verified")))
                return D("verified_success", "record anonymized structure-only recipe; reuse proven shape, never document data", "info");
            if (failureMarker)
                return D("recorded_failure", "record exact error text, provider/model, phase, duration and last activity; compare monitor vs actual and add missing particle", "warning");
            return D("unknown", "record exact error text, provider/model, phase, duration and last activity; compare monitor vs actual and add missing particle", "warning");
        }

        private static bool IsPlaceholderCause(string cause)
        {
            string c = (cause ?? "").Trim().ToLowerInvariant();
            return c == "unknown" || c == "none" || c == "other" ||
                c == "n/a" || c == "na" || c == "null" ||
                c == "recorded" || c == "general";
        }

        private static bool IsSecretShapedCause(string cause)
        {
            string c = (cause ?? "").ToLowerInvariant();
            if (c.IndexOf("api_key", StringComparison.Ordinal) >= 0 ||
                c.IndexOf("apikey", StringComparison.Ordinal) >= 0)
                return true;
            // mon1137: fc-<hex32> and BSA<31> are shape-gated
            // (a plain fc-/bsa- token is a stage name, not a
            // secret); the rest are distinctive prefixes.
            if (c.StartsWith("fc-", StringComparison.Ordinal) &&
                c.Length >= 35)
            {
                bool hex = true;
                for (int i = 3; i < 35 && i < c.Length; i++)
                    if (!Uri.IsHexDigit(c[i])) hex = false;
                if (hex) return true;
            }
            if (c.StartsWith("bsa", StringComparison.Ordinal) &&
                c.Length >= 27)
                return true;
            foreach (string prefix in new[]
                     { "sk-", "sk_", "hf_", "hf-", "aiza", "xai-",
                       "xai_", "gsk_", "ghp_", "github_pat_",
                       "glpat-", "dop_v1_", "npm_", "akia", "xox",
                       "nvapi-", "csk-", "pplx-", "r8_", "fw_",
                       "aq.", "tvly-", "dapi", "bearer",
                       "dp.pt.", "dp.st.", "dp.ct.", "pk-lf-",
                       "pat-na1-", "pat-eu1-", "lin_api_", "ntn_",
                       "pcsk_", "jina_", "apify_api_",
                       "lsv2_pt_", "lsv2_sk_" })
                if (c.StartsWith(prefix,
                        StringComparison.Ordinal) &&
                    c.Length >= prefix.Length + 10)
                    return true;
            return false;
        }

        // mon0837: substring matching diagnosed by name
        // fragments: "unambiguous" as ambiguous,
        // "bidirectional" as bidi, "timeout_ms=30000" config
        // as a timeout, "no_timeout" as silence. A needle
        // must sit on token boundaries (underscore counts),
        // not carry a config-unit suffix, and not be negated.
        private static bool Contains(string text, params string[] needles)
        {
            foreach (string needle in needles)
            {
                int at = 0;
                while (at <= text.Length - needle.Length)
                {
                    int found = text.IndexOf(needle, at,
                        StringComparison.Ordinal);
                    if (found < 0) break;
                    int end = found + needle.Length;
                    bool beforeOk = found == 0 ||
                        !char.IsLetterOrDigit(text[found - 1]);
                    bool afterOk = end >= text.Length ||
                        !char.IsLetterOrDigit(text[end]);
                    string tail = end < text.Length
                        ? text.Substring(end,
                            Math.Min(9, text.Length - end))
                        : "";
                    bool configSuffix =
                        tail.StartsWith("_ms", StringComparison.Ordinal) ||
                        tail.StartsWith("_seconds", StringComparison.Ordinal) ||
                        tail.StartsWith("_secs", StringComparison.Ordinal) ||
                        tail.StartsWith("_minutes", StringComparison.Ordinal) ||
                        // mon0907: timeout_free / error_less
                        // are reassurance, not the failure.
                        tail.StartsWith("_free", StringComparison.Ordinal) ||
                        tail.StartsWith("_less", StringComparison.Ordinal);
                    string head = text.Substring(0, found);
                    bool negated =
                        head.EndsWith("no_", StringComparison.Ordinal) ||
                        head.EndsWith("not_", StringComparison.Ordinal) ||
                        head.EndsWith("without_", StringComparison.Ordinal) ||
                        head.EndsWith("never_", StringComparison.Ordinal) ||
                        head.EndsWith("non_", StringComparison.Ordinal) ||
                        head.EndsWith("no-", StringComparison.Ordinal) ||
                        head.EndsWith("not-", StringComparison.Ordinal) ||
                        head.EndsWith("no ", StringComparison.Ordinal) ||
                        head.EndsWith("not ", StringComparison.Ordinal);
                    if (beforeOk && afterOk && !configSuffix &&
                        !negated)
                        return true;
                    at = found + 1;
                }
            }
            return false;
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
                // Malformed rows are counted, not dropped: learned
                // totals must reconcile with the input count.
                if (e == null || e.Length < 4)
                {
                    int m; counts.TryGetValue("malformed_event", out m);
                    counts["malformed_event"] = m + 1;
                    continue;
                }
                string cause = Diagnose(e[0], e[1], e[2], e[3]).RootCause;
                int n; counts.TryGetValue(cause, out n); counts[cause] = n + 1;
            }
            return counts;
        }

        public static void RecordDiagnosis(string category, string operation,
            string status, string detail, string host, string office)
        {
            var d = Diagnose(category, operation, status, detail);
            // Trace-carrying, token-safe detail (next-action free
            // text with ';'/'=' injected detail tokens), outcome
            // other so diagnosis never double-counts as a failure.
            BugMonitor.RecordStructured("info", "monitor_intelligence",
                "diagnosis", d.RootCause,
                "monitor diagnosis " + d.RootCause,
                "diagnosisOf=" + (category ?? "unknown") +
                ";diagnosedOperation=" + (operation ?? "unknown") +
                ";diagnosedStatus=" + (status ?? "unknown") +
                ";rootCause=" + d.RootCause +
                ";outcome=other",
                0, null, host, office,
                BugMonitor.CurrentTraceId, true);
        }
    }
}
