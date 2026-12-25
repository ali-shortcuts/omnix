using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Security;
using OMNIX.Core.Settings;
using OMNIX.Core.Localization;

namespace OMNIX.Core.Logging
{
    /// <summary>
    /// Proactive self-audit ("doctor") for the bug monitor. It does not wait
    /// for a crash: it hunts the smallest wrong details — a colour pair with
    /// weak contrast, a Persian label likely to truncate, a LoadBehavior
    /// that silently disables the add-in, a skill pack missing examples, a
    /// capability with no description, a slow provider, a formula using a
    /// forbidden function — and records every finding, with evidence and a
    /// fa/en fix hint, into omnix-bugs.json.
    ///
    /// Patterns borrowed from Sentry (fingerprint dedupe, breadcrumbs,
    /// before-write scrubbing), VS Code (doctor-style pass/warn/fail/skip)
    /// and ASP.NET health checks (startup/liveness/readiness), adapted
    /// offline: no network probe, no automatic upload, allowlist evidence
    /// only (ids, enums, numbers, hex colours — never prompts, document
    /// content, cell values, file names or API keys).
    ///
    /// Every check is isolated: a check that throws becomes a
    /// "monitor_error" finding, never an Office crash. Public surface is
    /// host-safe (bool/void only; JObject stays internal, see BugMonitor).
    /// </summary>
    public static class BugMonitorAudit
    {
        // Performance budgets (ms). Office treats ~1s add-in load as slow;
        // 5s unresponsiveness is the freeze ceiling, not a target.
        public const long StartupWarnMs = 500;
        public const long StartupFailMs = 1000;
        public const long UiBlockWarnMs = 100;
        public const long UiBlockFailMs = 1000;
        public const long ProviderWarnMs = 30000;
        public const long ProviderFailMs = 60000;
        public const long MemoryWarnBytes = 800L * 1024 * 1024;
        public const long MemoryFailBytes = 1536L * 1024 * 1024;
        public const long DiskWarnBytes = 200L * 1024 * 1024;
        public const long DiskFailBytes = 50L * 1024 * 1024;

        // Capability surface baselines (registry totals, v0.2):
        // a drop below these means a surface silently vanished.
        public const int ExcelCapabilityBaseline = 161;
        public const int WordCapabilityBaseline = 83;
        public const int PowerPointCapabilityBaseline = 79;
        // Skill slice budget (SkillSelector.DefaultMaxChars): packs
        // whose instructions exceed it are slice-truncated at load.
        public const int SkillSliceBudgetChars =
            SkillSelector.DefaultMaxChars;
        public const int SkillTitleCapChars = 120;

        private static readonly object Gate = new object();
        // Serializes whole audit runs: two concurrent audits used
        // to interleave findings/records and race _lastReport, so
        // the export could carry the older run's report over the
        // newer run's findings (or vice versa).
        private static readonly object AuditGate = new object();
        private static JObject _lastReport;
        private static readonly Dictionary<string, List<long>> Timings =
            new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long>
            TimingTotals = new Dictionary<string, long>(
                StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ProviderStats> Providers =
            new Dictionary<string, ProviderStats>(StringComparer.OrdinalIgnoreCase);

        private sealed class ProviderStats
        {
            public int Count; public int Errors; public long MaxMs; public long LastMs;
            public int LastStatus;
        }

        internal static JObject LastReport
        {
            get { lock (Gate) return _lastReport == null ? null : (JObject)_lastReport.DeepClone(); }
        }

        // ------------------------------------------------------------------
        // Host-safe entry points (no JObject in the public signature).
        // ------------------------------------------------------------------

        /// <summary>Run the full proactive audit once per session. Safe to
        /// call from ThisAddIn startup: bounded, offline, never throws.</summary>
        public static bool RunProactiveAudit(EnvironmentInfo env)
        {
            // AuditGate first: a concurrent caller must not return
            // false ("audit failed") while the first run is still
            // legitimately in progress.
            lock (AuditGate)
            {
                try
                {
                    // Real inputs (nulls skipped areas yet could pass)
                    // and no one-shot latch: re-running is safe
                    // (findings dedupe), AuditGate only serializes.
                    JObject report = Audit(env,
                        Strings.AllValues("fa"), Strings.AllValues("en"),
                        CapabilityRows(),
                        SettingsManager.Instance.Settings, null);
                    return report != null &&
                        (bool?)report["findingsRecorded"] != false;
                }
                catch { return false; }
            }
        }


        private static List<string[]> CapabilityRows()
        {
            try
            {
                Type registry = Type.GetType(
                    "OMNIX.Core.Context.OfficeCapabilityRegistry, " +
                    typeof(BugMonitorAudit).Assembly.FullName);
                Type hostType = Type.GetType(
                    "OMNIX.Core.Context.HostType, " +
                    typeof(BugMonitorAudit).Assembly.FullName);
                if (registry == null || hostType == null) return null;
                var rows = new List<string[]>();
                foreach (string host in new[]
                    { "Excel", "Word", "PowerPoint" })
                {
                    object hostValue = Enum.Parse(hostType, host);
                    var caps = registry.GetMethod("ForHost")
                        .Invoke(null, new[] { hostValue })
                        as System.Collections.IEnumerable;
                    if (caps == null) continue;
                    foreach (object cap in caps)
                    {
                        Type t = cap.GetType();
                        rows.Add(new[]
                        {
                            host,
                            Convert.ToString(t.GetProperty("Id")
                                .GetValue(cap, null)),
                            Convert.ToString(t.GetProperty("Category")
                                .GetValue(cap, null)),
                            Convert.ToString(t.GetProperty(
                                "Description").GetValue(cap, null)),
                            Convert.ToString(t.GetProperty("Arguments")
                                .GetValue(cap, null))
                        });
                    }
                }
                return rows.Count > 0 ? rows : null;
            }
            catch { return null; }
        }

        /// <summary>Record one operation timing; over-budget operations are
        /// recorded as findings immediately (slow = a bug, even if it works).</summary>
        public static void RecordTiming(string operation, long elapsedMs, string host)
        {
            try
            {
                string op = SafeToken(operation, 64);
                if (elapsedMs < 0) elapsedMs = 0;
                lock (Gate)
                {
                    // Bound distinct operation names: an unbounded token
                    // source must not grow this dictionary for the session.
                    if (!Timings.ContainsKey(op) && Timings.Count >= 64) op = "other";
                    List<long> list;
                    if (!Timings.TryGetValue(op, out list)) { list = new List<long>(); Timings[op] = list; }
                    list.Add(elapsedMs);
                    long total;
                    TimingTotals.TryGetValue(op, out total);
                    TimingTotals[op] = total + 1;
                    if (list.Count > 200) list.RemoveAt(0);
                }
                // Every timing is a timestamped monitor event too, not
                // only an aggregate: summary slowest/wait phases need it.
                BugMonitor.RecordStructured("info", "performance", op,
                    "timed", "performance/" + op + " timed durationMs=" + elapsedMs,
                    "host=" + (host ?? ""), elapsedMs, null, host,
                    Logger.OfficeVersion, BugMonitor.CurrentTraceId, true);
                long warn = op.IndexOf("startup", StringComparison.OrdinalIgnoreCase) >= 0
                    ? StartupWarnMs : UiBlockWarnMs;
                long fail = op.IndexOf("startup", StringComparison.OrdinalIgnoreCase) >= 0
                    ? StartupFailMs : UiBlockFailMs;
                if (elapsedMs > warn)
                {
                    var findings = new List<JObject>();
                    Add(findings, elapsedMs > fail ? "error" : "warning", "performance",
                        "perf.slow_operation",
                        "عملیات کند است و ممکن است Office را هنگ کند.",
                        "Operation is slow and may make Office feel hung.",
                        Evidence("operation", op, "elapsedMs", elapsedMs,
                                 "warnMs", warn, "failMs", fail),
                        "کار سنگین را از نخ رابط کاربری بیرون ببرید یا دسته‌ای کنید.",
                        "Move heavy work off the UI thread or batch it.");
                    RecordFindings(findings, host, null);
                }
            }
            catch { }
        }

        /// <summary>Record one provider call sample (latency/status only —
        /// never prompt, body, endpoint or key).</summary>
        public static void RecordProviderSample(string providerId, long elapsedMs,
            bool ok, int httpStatus, string host)
        {
            try
            {
                string id = SafeToken(providerId, 48);
                if (elapsedMs < 0) elapsedMs = 0;
                ProviderStats stats;
                lock (Gate)
                {
                    if (!Providers.ContainsKey(id) && Providers.Count >= 64) id = "other";
                    if (!Providers.TryGetValue(id, out stats))
                    { stats = new ProviderStats(); Providers[id] = stats; }
                    stats.Count++;
                    if (!ok) stats.Errors++;
                    stats.LastMs = elapsedMs;
                    stats.LastStatus = httpStatus;
                    if (elapsedMs > stats.MaxMs) stats.MaxMs = elapsedMs;
                }
                BugMonitor.RecordStructured("info", "performance",
                    "provider_sample", ok ? "ok" : "failed",
                    "performance/provider_sample " + (ok ? "ok" : "failed") +
                    " durationMs=" + elapsedMs,
                    "provider=" + id + "; http=" + httpStatus +
                    "; host=" + (host ?? ""),
                    elapsedMs, null, host, Logger.OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
                var findings = new List<JObject>();
                if (elapsedMs > ProviderWarnMs)
                    Add(findings, elapsedMs > ProviderFailMs ? "error" : "warning", "provider",
                        "provider.slow_response",
                        "پاسخ ارائه‌دهنده بسیار کند است.",
                        "Provider response is very slow.",
                        Evidence("provider", id, "elapsedMs", elapsedMs,
                                 "warnMs", ProviderWarnMs, "httpStatus", httpStatus),
                        "اتصال اینترنت و وضعیت ارائه‌دهندهٔ انتخاب‌شده را بررسی کنید.",
                        "Check the connection and the selected provider status.");
                if (stats.Count >= 4 && stats.Errors * 2 > stats.Count)
                    Add(findings, "warning", "provider", "provider.high_error_rate",
                        "بیش از نیمی از درخواست‌های این ارائه‌دهنده خطا داده‌اند.",
                        "More than half of this provider's requests failed.",
                        Evidence("provider", id, "count", stats.Count,
                                 "errors", stats.Errors, "lastStatus", httpStatus),
                        "کلید، مدل و وضعیت ارائه‌دهندهٔ انتخاب‌شده را بررسی کنید.",
                        "Check key/model/selected provider status.");
                if (findings.Count > 0) RecordFindings(findings, host, null);
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Full audit. Optional inputs let Core callers supply data this file
        // must not reference directly (WPF strings, interop registry).
        // ------------------------------------------------------------------

        internal static JObject Audit(EnvironmentInfo env,
            IDictionary<string, string> stringsFa,
            IDictionary<string, string> stringsEn,
            IList<string[]> capabilities,   // host,id,category,description,args
            OmnixSettings settings,
            IList<SkillPack> skillPacks)
        {
            lock (AuditGate)
                return AuditLocked(env, stringsFa, stringsEn,
                    capabilities, settings, skillPacks);
        }

        private static JObject AuditLocked(EnvironmentInfo env,
            IDictionary<string, string> stringsFa,
            IDictionary<string, string> stringsEn,
            IList<string[]> capabilities,
            OmnixSettings settings,
            IList<SkillPack> skillPacks)
        {
            var findings = new List<JObject>();
            int checksRun = 0;
            int checksFailed = 0;
            var checksSkipped = new List<string>();
            var checksNoData = new List<string>();
            // Local helper (C# 7.3): a check that throws still
            // counts as run, but must also count as FAILED --
            // before, checksRun rose and overall could read
            // "pass" over a broken check.
            Func<string, Action, int> runCounted =
                delegate(string area, Action check)
                {
                    bool failed;
                    int ran = Run(findings, area, check, out failed);
                    if (failed) checksFailed++;
                    return ran;
                };
            checksRun += runCounted("design", () => AuditDesign(findings));
            checksRun += runCounted("environment", () => AuditEnvironment(env, findings));
            checksRun += runCounted("disk", () => AuditDisk(findings));
            checksRun += runCounted("version", () => AuditVersion(findings));
            checksRun += runCounted("performance", () => AuditMemory(findings));
            // Skipped areas are named, never silently absent:
            // the proactive path passes null for all three, so
            // "pass" used to cover checks that never ran.
            if (stringsFa != null || stringsEn != null)
            {
                checksRun += runCounted("localization",
                    () => AuditLocalization(stringsFa, stringsEn, findings));
                // Empty dictionaries examined nothing: counted
                // run with zero findings read as a clean pass.
                if ((stringsFa == null || stringsFa.Count == 0) &&
                    (stringsEn == null || stringsEn.Count == 0))
                    checksNoData.Add("localization");
            }
            else checksSkipped.Add("localization");
            if (capabilities != null)
                checksRun += runCounted("capability",
                    () => AuditCapabilities(capabilities, findings));
            else checksSkipped.Add("capability");
            if (settings != null)
                checksRun += runCounted("settings",
                    () => AuditSettings(settings, findings));
            else checksSkipped.Add("settings");
            int bundledSkillTexts = -1, unparsedSkillTexts = 0;
            IList<SkillPack> packs = skillPacks;
            if (packs == null)
                packs = LoadBundledPacks(out bundledSkillTexts,
                    out unparsedSkillTexts);
            IList<SkillPack> packsForAudit = packs;
            checksRun += runCounted("skill", () =>
                AuditSkills(packsForAudit, findings));
            bool providerHasData = false, timingHasData = false;
            checksRun += runCounted("provider",
                () => providerHasData = AuditProviderStats(findings));
            checksRun += runCounted("performance",
                () => timingHasData = AuditTimingStats(findings));
            // No samples yet (the normal startup moment) is
            // no-data, not evidence of health.
            if (!providerHasData) checksNoData.Add("provider");
            if (!timingHasData) checksNoData.Add("performance_timing");
            if (unparsedSkillTexts > 0)
                Add(findings, "warning", "skill",
                    "skill.bundled_unparsed",
                    "برخی اسکل‌های داخلی خوانا نبودند و بار نشدند.",
                    "Some bundled skill packs failed to parse and did not load.",
                    Evidence("unparsed", unparsedSkillTexts,
                             "bundledTexts", bundledSkillTexts,
                             "loaded", packs.Count),
                    "نصاب را دوباره اجرا کنید یا فایل باگ را بفرستید.",
                    "Re-run the installer or send the bug file.");

            string host = env == null ? Logger.HostName : env.CurrentHost;
            string office = env == null ? Logger.OfficeVersion : env.OfficeVersionRaw;
            int findingsDropped;
            bool findingsRecorded = RecordFindings(findings, host,
                office, out findingsDropped);
            // Recorded may mean queued/deferred, not yet written:
            // say how much is still pending instead of claiming
            // persisted outright.
            bool findingsPersisted = findingsRecorded &&
                findingsDropped == 0;

            int errors = 0, warnings = 0, infos = 0;
            foreach (JObject f in findings)
            {
                string sev = (string)f["severity"];
                if (sev == "error" || sev == "fatal") errors++;
                else if (sev == "warning") warnings++;
                else infos++;
            }
            var report = new JObject
            {
                ["kind"] = "omnix-proactive-audit",
                ["appVersion"] = "v0.2",
                // "pass" only when everything ran and persisted:
                // skipped/failed checks or unpersisted findings
                // downgrade to pass_with_skips / warn, never a
                // clean pass over unexamined areas.
                ["overall"] = errors > 0 ? "fail"
                    : warnings > 0 || checksFailed > 0 ||
                      !findingsPersisted ? "warn"
                    : checksSkipped.Count > 0 ||
                      checksNoData.Count > 0
                        ? "pass_with_skips" : "pass",
                ["checksRun"] = checksRun,
                ["checksFailed"] = checksFailed,
                ["checksSkipped"] =
                    new JArray(checksSkipped.ToArray()),
                ["checksNoData"] =
                    new JArray(checksNoData.ToArray()),
                ["findingsPersisted"] = findingsPersisted,
                ["findingsDropped"] = findingsDropped,
                ["pendingBatchesAfter"] =
                    BugMonitor.PendingBatchCount,
                ["findingCount"] = findings.Count,
                ["errors"] = errors,
                ["warnings"] = warnings,
                ["infos"] = infos,
                ["findings"] = new JArray(findings.ToArray()),
                ["performance"] = PerformanceSnapshot(),
                ["capabilityBaselines"] = new JObject
                {
                    ["Excel"] = ExcelCapabilityBaseline,
                    ["Word"] = WordCapabilityBaseline,
                    ["PowerPoint"] = PowerPointCapabilityBaseline
                },
                ["capabilityCounts"] = capabilities == null
                    ? new JObject { ["audit"] = "not_run" }
                    : CapabilityCounts(capabilities),
                ["skillInventory"] = SkillInventory(packs,
                    bundledSkillTexts, unparsedSkillTexts)
            };
            bool summaryRecorded = BugMonitor.RecordEvent(
                errors > 0 ? "warning" : "info", "self_check",
                "proactive_audit",
                "Proactive audit: checks=" + checksRun +
                " skipped=" + checksSkipped.Count +
                " noData=" + checksNoData.Count +
                " failed=" + checksFailed +
                " findings=" + findings.Count +
                " errors=" + errors + " warnings=" + warnings +
                " persisted=" + findingsPersisted,
                null, host, office, null, true);
            report["summaryEventRecorded"] = summaryRecorded;
            if (!summaryRecorded &&
                ((string)report["overall"] == "pass" ||
                 (string)report["overall"] == "pass_with_skips"))
                report["overall"] = "warn";
            lock (Gate) _lastReport = (JObject)report.DeepClone();
            return report;
        }

        private static int Run(List<JObject> findings, string area,
            Action check)
        {
            bool ignored;
            return Run(findings, area, check, out ignored);
        }

        private static int Run(List<JObject> findings, string area,
            Action check, out bool failed)
        {
            failed = false;
            try { check(); }
            catch (Exception ex)
            {
                failed = true;
                // A broken check is a monitor bug, recorded as such — it must
                // never look like an application failure or crash Office.
                Add(findings, "warning", "monitor", "monitor.check_error",
                    "یکی از بررسی‌های خودمانیتور خطا داد.",
                    "One self-audit check itself failed.",
                    Evidence("area", area, "errorType", ex.GetType().Name),
                    "این مورد را به پشتیبانی گزارش کنید؛ برنامهٔ اصلی سالم است.",
                    "Report this to support; the main app is unaffected.");
            }
            return 1;
        }

        // ------------------------------------------------------------------
        // Design / UI detail checks (colour, contrast, type, alignment).
        // ------------------------------------------------------------------

        internal static void AuditDesign(List<JObject> findings)
        {
            // WCAG AA: normal text >= 4.5:1, large/UI >= 3:1, no rounding up.
            Contrast(findings, "accentInkOnAccent", DesignSystem.AccentInk, DesignSystem.Accent, 4.5);
            Contrast(findings, "inkOnPaper", DesignSystem.Ink, DesignSystem.Paper, 4.5);
            Contrast(findings, "inkOnBand", DesignSystem.Ink, DesignSystem.BandFill, 4.5);
            Contrast(findings, "inkOnDerived", DesignSystem.Ink, DesignSystem.DerivedFill, 4.5);
            Contrast(findings, "inkOnAccentTint", DesignSystem.Ink, DesignSystem.AccentTint, 4.5);
            Contrast(findings, "mutedOnPaper", DesignSystem.Muted, DesignSystem.Paper, 4.5);
            Contrast(findings, "success", DesignSystem.SuccessText, DesignSystem.SuccessFill, 4.5);
            Contrast(findings, "warning", DesignSystem.WarningText, DesignSystem.WarningFill, 4.5);
            Contrast(findings, "danger", DesignSystem.DangerText, DesignSystem.DangerFill, 4.5);
            Contrast(findings, "tabSummaryOnPaper", DesignSystem.TabSummary, DesignSystem.Paper, 4.5);
            Contrast(findings, "tabReferenceOnPaper", DesignSystem.TabReference, DesignSystem.Paper, 4.5);
            // Decorative border is redundant with banding: info only below 3:1.
            double border = ContrastRatio(DesignSystem.Border, DesignSystem.Paper);
            if (border < 3.0)
                Add(findings, "info", "design", "design.border_contrast_low",
                    "کنتراست خطوط جدول کم است (تزئینی است، ولی در چاپ ممکن است گم شود).",
                    "Table border contrast is low (decorative, but may vanish in print).",
                    Evidence("pair", "borderOnPaper", "ratio", Round2(border), "threshold", 3.0),
                    "رنگ خط را کمی تیره‌تر کنید.", "Darken the border colour slightly.");

            int bodyPt = DesignSystem.BodyFontSize, smallPt = DesignSystem.SmallFontSize;
            if (bodyPt < 10 || smallPt < 9)
                Add(findings, "warning", "design", "design.font_too_small",
                    "اندازهٔ قلم متن کوچک‌تر از حد خوانایی است.",
                    "Body font size is below the readable minimum.",
                    Evidence("bodyPt", DesignSystem.BodyFontSize, "smallPt", DesignSystem.SmallFontSize),
                    "قلم متن را حداقل ۱۰ نگه دارید.", "Keep body text at least 10pt.");
            int headerPt = DesignSystem.HeaderFontSize;
            if (headerPt < bodyPt)
                Add(findings, "warning", "design", "design.header_font_smaller_than_body",
                    "قلم سرستون از متن کوچک‌تر است؛ سرستون باید برجسته باشد.",
                    "Header font is smaller than body text; headers must stand out.",
                    Evidence("headerPt", DesignSystem.HeaderFontSize, "bodyPt", DesignSystem.BodyFontSize),
                    "قلم سرستون را بزرگ‌تر یا درشت کنید.", "Make header text larger or bold.");
            double headerRowH = DesignSystem.HeaderRowHeight, dataRowH = DesignSystem.DataRowHeight;
            if (headerRowH < 24 || dataRowH < 15)
                Add(findings, "warning", "design", "design.row_height_truncation_risk",
                    "ارتفاع ردیف کم است و متن فارسی ممکن است بریده شود.",
                    "Row height is low; Persian text may be clipped.",
                    Evidence("headerRowHeight", DesignSystem.HeaderRowHeight,
                             "dataRowHeight", DesignSystem.DataRowHeight),
                    "ارتفاع ردیف سرستون/داده را بیشتر کنید.",
                    "Increase header/data row height.");
            if (DesignSystem.StartAlignment(true) != "right" ||
                DesignSystem.StartAlignment(false) != "left")
                Add(findings, "error", "design", "design.alignment_direction_wrong",
                    "جهت تراز متن فارسی/انگلیسی نادرست است.",
                    "Persian/English text alignment direction is wrong.",
                    Evidence("fa", DesignSystem.StartAlignment(true),
                             "en", DesignSystem.StartAlignment(false)),
                    "فارسی راست‌چین و انگلیسی چپ‌چین باشد.",
                    "Persian must be right-aligned, English left-aligned.");
            if (string.IsNullOrEmpty(DesignSystem.FontFa) || string.IsNullOrEmpty(DesignSystem.FontEn))
                Add(findings, "warning", "design", "design.font_missing",
                    "قلم فارسی یا انگلیسی تعیین نشده است.",
                    "Persian or English font is not set.",
                    Evidence("fontFa", DesignSystem.FontFa ?? "", "fontEn", DesignSystem.FontEn ?? ""),
                    "برای هر زبان قلم مشخص تعیین کنید.", "Set an explicit font per language.");
        }

        private static void Contrast(List<JObject> findings, string pair,
            string fg, string bg, double threshold)
        {
            double ratio = ContrastRatio(fg, bg);
            if (ratio >= threshold) return;
            Add(findings, ratio < 3.0 ? "error" : "warning", "design",
                "design.contrast_below_wcag_aa",
                "کنتراست رنگ متن و پس‌زمینه کم است و خوانایی ضعیف می‌شود.",
                "Text/background colour contrast is below WCAG AA; readability suffers.",
                Evidence("pair", pair, "foreground", fg ?? "", "background", bg ?? "",
                         "ratio", Round2(ratio), "threshold", threshold),
                "رنگ متن را تیره‌تر یا پس‌زمینه را روشن‌تر کنید تا نسبت حداقل ۴٫۵ شود.",
                "Darken the text or lighten the background to reach at least 4.5:1.");
        }

        internal static double ContrastRatio(string fgHex, string bgHex)
        {
            int r, g, b;
            // Invalid colour is not black: it passed 21:1 against
            // white and the broken token was never reported.
            if (!TryParseHex(fgHex, out r, out g, out b) ||
                !TryParseHex(bgHex, out r, out g, out b))
                return 0;
            double l1 = Luminance(fgHex), l2 = Luminance(bgHex);
            if (l1 < l2) { double t = l1; l1 = l2; l2 = t; }
            return (l1 + 0.05) / (l2 + 0.05);
        }

        private static double Luminance(string hex)
        {
            int r, g, b;
            if (!TryParseHex(hex, out r, out g, out b)) return 0;
            return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        }

        private static double Linear(int channel)
        {
            double c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static bool TryParseHex(string hex, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(hex)) return false;
            string h = hex.Trim().TrimStart('#');
            if (h.Length == 3)
                h = "" + h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
            if (h.Length != 6) return false;
            return int.TryParse(h.Substring(0, 2), NumberStyles.HexNumber,
                       CultureInfo.InvariantCulture, out r)
                && int.TryParse(h.Substring(2, 2), NumberStyles.HexNumber,
                       CultureInfo.InvariantCulture, out g)
                && int.TryParse(h.Substring(4, 2), NumberStyles.HexNumber,
                       CultureInfo.InvariantCulture, out b);
        }

        // ------------------------------------------------------------------
        // Environment / registry / LoadBehavior.
        // ------------------------------------------------------------------

        internal static void AuditEnvironment(EnvironmentInfo env, List<JObject> findings)
        {
            if (env == null)
            {
                Add(findings, "warning", "environment", "env.snapshot_missing",
                    "شناسایی محیط Office انجام نشده است.",
                    "Office environment detection did not run.",
                    Evidence("host", Logger.HostName ?? ""),
                    "برنامه را دوباره باز کنید؛ اگر تکرار شد فایل باگ را بفرستید.",
                    "Restart the app; if it repeats, send the bug file.");
                return;
            }
            foreach (string host in new[] { "Excel", "Word", "PowerPoint" })
            {
                // A host that is not installed correctly has no registration;
                // warning about it on every Excel-only machine is noise that
                // hides the real missing-tab finding.
                bool thisHostInstalled =
                    (host == "Excel" && env.ExcelInstalled) ||
                    (host == "Word" && env.WordInstalled) ||
                    (host == "PowerPoint" && env.PowerPointInstalled) ||
                    string.Equals(host, env.CurrentHost, StringComparison.OrdinalIgnoreCase);
                if (!thisHostInstalled) continue;
                int behavior;
                if (!env.AddinLoadBehavior.TryGetValue(host, out behavior))
                    Add(findings, "warning", "registry", "registry.loadbehavior_missing",
                        "ثبت افزونه برای این برنامهٔ Office پیدا نشد؛ تب ممکن است نیاید.",
                        "Add-in registration missing for this Office host; the tab may not appear.",
                        Evidence("host", host),
                        "نصاب OMNIX را دوباره اجرا کنید.", "Re-run the OMNIX installer.");
                else if (behavior == -1)
                    Add(findings, "info", "registry", "registry.loadbehavior_unreadable",
                        "وضعیت فعال‌بودن افزونه خوانده نشد.",
                        "Add-in load state could not be read.",
                        Evidence("host", host, "loadBehavior", behavior),
                        "اگر تب نیامد، از Add-ins فعالش کنید.",
                        "If the tab is missing, enable it under Add-ins.");
                else if (behavior != 3)
                    Add(findings, "error", "registry", "registry.addin_disabled",
                        "Office افزونه را غیرفعال کرده است؛ تب OMNIX نمی‌آید.",
                        "Office disabled the add-in; the OMNIX tab will not appear.",
                        Evidence("host", host, "loadBehavior", behavior),
                        "File → Options → Add-ins → COM Add-ins → OMNIX را فعال کنید.",
                        "File → Options → Add-ins → COM Add-ins → enable OMNIX.");
            }
            if (env.OfficeMajor == 0)
                Add(findings, "warning", "environment", "env.office_version_unknown",
                    "نسخهٔ Office شناسایی نشد.",
                    "Office version could not be detected.",
                    Evidence("officeVersionRaw", env.OfficeVersionRaw ?? ""),
                    "نسخهٔ Office را در گزارش باگ بنویسید.",
                    "Note your Office version in the bug report.");
            else if (env.OfficeMajor < OfficeCompatibility.MinimumSupportedMajor)
                Add(findings, "error", "environment", "env.office_too_old",
                    "این نسخهٔ Office قدیمی است و پشتیبانی نمی‌شود.",
                    "This Office version is too old and unsupported.",
                    Evidence("officeMajor", env.OfficeMajor,
                             "minimumMajor", OfficeCompatibility.MinimumSupportedMajor),
                    "Office 2013 یا جدیدتر نصب کنید.", "Install Office 2013 or newer.");
            if (env.WindowsBuild > 0 && env.WindowsBuild < 10240)
                Add(findings, "error", "environment", "env.windows_too_old",
                    "این Windows قدیمی است.", "This Windows is too old.",
                    Evidence("windowsBuild", env.WindowsBuild),
                    "Windows 10 یا 11 لازم است.", "Windows 10 or 11 is required.");
            string processBits = IntPtr.Size == 8 ? "64-bit" : "32-bit";
            if (!string.IsNullOrEmpty(env.Bitness) && env.Bitness != processBits)
                Add(findings, "warning", "environment", "env.bitness_mismatch",
                    "بیت Office با بیت پروسهٔ افزونه یکی نیست.",
                    "Office bitness differs from the add-in process bitness.",
                    Evidence("officeBitness", env.Bitness, "processBitness", processBits),
                    "نصاب هم‌بیت با Office را اجرا کنید.",
                    "Run the installer matching your Office bitness.");
            if (!env.DotNet48OrLater)
                Add(findings, "error", "environment", "env.dotnet48_missing",
                    ".NET Framework 4.8 نصب نیست.", ".NET Framework 4.8 is missing.",
                    Evidence("dotNet48OrLater", false),
                    "نصاب OMNIX را دوباره اجرا کنید.", "Re-run the OMNIX installer.");
            if (!env.VstoRuntimePresent)
                Add(findings, "error", "environment", "env.vsto_runtime_missing",
                    "VSTO Runtime نصب نیست؛ افزونه بار نمی‌شود.",
                    "VSTO Runtime is missing; the add-in cannot load.",
                    Evidence("vstoRuntimePresent", false),
                    "نصاب Offline را اجرا کنید.", "Run the Offline installer.");
            bool hostInstalled =
                (env.CurrentHost == "Excel" && env.ExcelInstalled) ||
                (env.CurrentHost == "Word" && env.WordInstalled) ||
                (env.CurrentHost == "PowerPoint" && env.PowerPointInstalled);
            if (!string.IsNullOrEmpty(env.CurrentHost) && !hostInstalled)
                Add(findings, "warning", "environment", "env.host_detection_mismatch",
                    "برنامهٔ جاری Office در شناسایی نصب دیده نشد؛ شناسایی ناقص است.",
                    "Current Office host was not detected as installed; detection is incomplete.",
                    Evidence("host", env.CurrentHost),
                    "این مورد را با فایل باگ گزارش کنید.",
                    "Report this with the bug file.");
        }

        // ------------------------------------------------------------------
        // Disk / files / permissions.
        // ------------------------------------------------------------------

        internal static void AuditDisk(List<JObject> findings)
        {
            string dir = BugMonitor.LogsDir;
            bool writable = false;
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".audit-probe-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                writable = true;
            }
            catch { }
            if (!writable)
                Add(findings, "error", "disk", "disk.logs_not_writable",
                    "پوشهٔ گزارش باگ قابل نوشتن نیست؛ خطاها ذخیره نمی‌شوند.",
                    "Bug-log folder is not writable; errors cannot be recorded.",
                    Evidence("folder", "%LOCALAPPDATA%\\OMNIX\\logs"),
                    "دسترسی پوشه را بررسی کنید یا نصاب را دوباره اجرا کنید.",
                    "Check folder permissions or re-run the installer.");

            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(dir));
                if (!string.IsNullOrEmpty(root))
                {
                    long free = new DriveInfo(root).AvailableFreeSpace;
                    if (free < DiskWarnBytes)
                        Add(findings, free < DiskFailBytes ? "error" : "warning", "disk",
                            "disk.low_free_space",
                            "فضای خالی دیسک کم است؛ نصب و ذخیره ممکن است شکست بخورد.",
                            "Free disk space is low; install/save may fail.",
                            Evidence("freeMb", free / (1024 * 1024),
                                     "warnMb", DiskWarnBytes / (1024 * 1024)),
                            "فضای دیسک را آزاد کنید.", "Free up disk space.");
                }
            }
            catch { }

            try
            {
                string bugFile = BugMonitor.BugFilePath;
                if (File.Exists(bugFile) && new FileInfo(bugFile).Length > 1536 * 1024)
                    Add(findings, "warning", "disk", "disk.bug_file_large",
                        "فایل باگ بزرگ شده است؛ خطای تکراری زیادی ثبت شده.",
                        "Bug file is large; many repeated errors were recorded.",
                        Evidence("sizeKb", new FileInfo(bugFile).Length / 1024),
                        "فایل را برای پشتیبانی بفرستید.", "Send the file to support.");
                int corrupt = 0;
                int futureBackups = 0;
                if (Directory.Exists(dir))
                {
                    foreach (string f in Directory.GetFiles(dir, BugMonitor.FileName + ".corrupt-*"))
                        corrupt++;
                    // Future-schema backups were invisible to the
                    // audit: a downgrade-preserved history looked
                    // like nothing had happened.
                    foreach (string f in Directory.GetFiles(dir, BugMonitor.FileName + ".future-schema-*"))
                        futureBackups++;
                }
                if (futureBackups > 0)
                    Add(findings, "warning", "disk", "disk.future_schema_backup_present",
                        "فایل باگ نسخهٔ جدیدتر کنار گذاشته شده است؛ تاریخچه‌اش در گزارش نیست.",
                        "A newer-version bug file was set aside; its history is not in this report.",
                        Evidence("futureSchemaBackups", futureBackups),
                        "نسخهٔ برنامه را به‌روز کنید یا فایل پشتیبان را برای پشتیبانی بفرستید.",
                        "Update the app or send the backup file to support.");
                if (corrupt > 0)
                    Add(findings, "warning", "disk", "disk.corrupt_bug_file_recovered",
                        "فایل باگ قبلی خراب بوده و کنار گذاشته شده است.",
                        "A previous bug file was corrupt and was set aside.",
                        Evidence("corruptBackups", corrupt),
                        "اگر تکرار شد، دیسک و آنتی‌ویروس را بررسی کنید.",
                        "If it repeats, check disk and antivirus.");
                // Log files over the rotation cap: rotation
                // failure was invisible to the audit (only the
                // bug file size was checked).
                if (Directory.Exists(dir))
                {
                    int overCap = 0;
                    long largest = 0;
                    foreach (string pattern in
                        new[] { "*.log", "*.jsonl" })
                        foreach (string f in
                            Directory.GetFiles(dir, pattern))
                        {
                            long len = new FileInfo(f).Length;
                            if (len > LogRedactor.MaxLogBytes)
                            {
                                overCap++;
                                if (len > largest) largest = len;
                            }
                        }
                    if (overCap > 0)
                        Add(findings, "warning", "disk",
                            "disk.log_over_cap",
                            "برخی فایل‌های لاگ از سقف چرخش بزرگ‌ترند؛ چرخش شکست خورده است.",
                            "Some log files exceed the rotation cap; rotation is failing.",
                            Evidence("filesOverCap", overCap,
                                "largestMb", largest / (1024 * 1024),
                                "capMb", LogRedactor.MaxLogBytes / (1024 * 1024),
                                "rotationFailures",
                                LogFileWriter.RotationFailureCount),
                            "دیسک و آنتی‌ویروس را بررسی کنید.",
                            "Check disk and antivirus.");
                }
                if (!File.Exists(BugMonitor.InstallEventsPath))
                    Add(findings, "info", "disk", "disk.install_events_missing",
                        "رویدادهای نصب پیدا نشد؛ نصب با نسخهٔ قدیمی انجام شده شاید.",
                        "Install events not found; maybe installed by an older build.",
                        Evidence("file", BugMonitor.InstallEventsFileName),
                        "برای گزارش کامل، نصاب تازه را اجرا کنید.",
                        "Run the current installer for a complete report.");
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Version mismatch.
        // ------------------------------------------------------------------

        internal static void AuditVersion(List<JObject> findings)
        {
            try
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null && (v.Major != 0 || v.Minor != 2))
                    Add(findings, "warning", "version", "version.assembly_mismatch",
                        "نسخهٔ داخلی برنامه با v0.2 یکی نیست؛ نصب ناقص یا مخلوط است.",
                        "Internal assembly version does not match v0.2; install may be mixed.",
                        Evidence("assemblyVersion", v.ToString(2), "expected", "0.2"),
                        "نصاب v0.2 را دوباره اجرا کنید.", "Re-run the v0.2 installer.");
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Localization detail (pure input dictionaries).
        // ------------------------------------------------------------------

        internal static void AuditLocalization(IDictionary<string, string> fa,
            IDictionary<string, string> en, List<JObject> findings)
        {
            fa = fa ?? new Dictionary<string, string>();
            en = en ?? new Dictionary<string, string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string k in fa.Keys) keys.Add(k);
            foreach (string k in en.Keys) keys.Add(k);
            int reported = 0;
            int missingOmitted = 0;
            int missingTotal = 0;
            foreach (string key in keys)
            {
                string faVal, enVal;
                bool hasFa = fa.TryGetValue(key, out faVal) && !string.IsNullOrWhiteSpace(faVal);
                bool hasEn = en.TryGetValue(key, out enVal) && !string.IsNullOrWhiteSpace(enVal);
                if (!hasFa || !hasEn) missingTotal++;
                if ((!hasFa || !hasEn) && reported < 20)
                {
                    reported++;
                    Add(findings, "warning", "localization", "i18n.missing_translation",
                        "یک متن رابط در یک زبان نیست؛ کاربر متن زبان دیگر یا کلید خام می‌بیند.",
                        "A UI string is missing in one language; users see the other language or a raw key.",
                        Evidence("key", key, "hasFa", hasFa, "hasEn", hasEn),
                        "ترجمهٔ هر دو زبان را کامل کنید.", "Complete both translations.");
                    continue;
                }
                if (!hasFa || !hasEn)
                {
                    // Cap was silent: findings beyond 20 vanished
                    // uncounted, understating findingCount.
                    missingOmitted++;
                    continue;
                }
                if (Placeholders(faVal) != Placeholders(enVal))
                    Add(findings, "error", "localization", "i18n.placeholder_mismatch",
                        "جای‌نگهدارهای متن فارسی و انگلیسی یکی نیست؛ ممکن است برنامه خطا دهد.",
                        "Persian/English placeholders differ; formatting may throw.",
                        Evidence("key", key, "faPlaceholders", Placeholders(faVal),
                                 "enPlaceholders", Placeholders(enVal)),
                        "جای‌نگهدارها را در هر دو زبان یکسان کنید.",
                        "Make placeholders identical in both languages.");
                if (faVal.Length > 60 && faVal.Length > enVal.Length * 2.2)
                    Add(findings, "info", "localization", "i18n.truncation_risk",
                        "متن فارسی بسیار بلندتر از انگلیسی است و ممکن است در دکمه بریده شود.",
                        "Persian text is much longer than English and may truncate in buttons.",
                        Evidence("key", key, "faLength", faVal.Length, "enLength", enVal.Length),
                        "متن فارسی را کوتاه‌تر کنید یا عرض کنترل را بیشتر کنید.",
                        "Shorten the Persian text or widen the control.");
                if (faVal == enVal && faVal.Length > 12 &&
                    Regex.IsMatch(faVal, "[A-Za-z]{4,}"))
                    Add(findings, "info", "localization", "i18n.possibly_untranslated",
                        "متن فارسی دقیقاً همان انگلیسی است؛ شاید ترجمه نشده.",
                        "Persian text is identical to English; possibly untranslated.",
                        Evidence("key", key, "length", faVal.Length),
                        "اگر نام خاص نیست، ترجمه کنید.",
                        "Translate it unless it is a proper name.");
                if (faVal.IndexOfAny(new[] { '\u202A', '\u202B', '\u202C', '\u202D', '\u202E' }) >= 0 ||
                    enVal.IndexOfAny(new[] { '\u202A', '\u202B', '\u202C', '\u202D', '\u202E' }) >= 0)
                    Add(findings, "warning", "localization", "i18n.bidi_override_char",
                        "نویسهٔ جهت‌دهی پنهان در متن رابط هست و نمایش را به‌هم می‌زند.",
                        "Hidden bidi-override character in UI text breaks display.",
                        Evidence("key", key),
                        "نویسهٔ جهت‌دهی را حذف کنید.", "Remove the bidi override character.");
            }
            if (missingTotal > reported)
                Add(findings, "warning", "localization",
                    "i18n.missing_translation_capped",
                    "missing translations omitted by cap",
                    "Some missing translations were omitted by the report cap.",
                    Evidence("missingTotal", missingTotal,
                        "reported", reported,
                        "omitted", missingTotal - reported),
                    "Complete both translations.",
                    "Complete both translations.");
        }

        private static string Placeholders(string text)
        {
            var set = new SortedSet<string>();
            foreach (Match m in Regex.Matches(text ?? "", @"\{(\d+)[^}]*\}"))
                set.Add(m.Groups[1].Value);
            return string.Join(",", set);
        }

        // ------------------------------------------------------------------
        // Capability completeness (pure input rows).
        // ------------------------------------------------------------------

        private static void AddMissingOmitted(
            List<JObject> findings, int omitted)
        {
            if (omitted <= 0) return;
            Add(findings, "warning", "localization",
                "i18n.missing_translation_capped",
                "ترجمه‌های گمشدهٔ بیشتری هست که در فهرست نیامده‌اند.",
                "More missing translations exist than were listed.",
                Evidence("omitted", omitted, "reportedCap", 20),
                "همهٔ کلیدهای بدون ترجمه را کامل کنید.",
                "Complete every untranslated key.");
        }

        internal static void AuditCapabilities(IList<string[]> rows, List<JObject> findings)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int malformedRows = 0;
            foreach (string[] row in rows ?? new List<string[]>())
            {
                if (row == null || row.Length < 5)
                {
                    malformedRows++;
                    continue;
                }
                string host = row[0] ?? "", id = row[1] ?? "";
                // Only first-seen ids count toward the baseline:
                // 161 copies of one row inflated Excel to the
                // baseline and hid the shrunken surface.
                bool firstSeen = seen.Add(host + "|" + id);
                if (firstSeen)
                    counts[host] = (counts.ContainsKey(host) ? counts[host] : 0) + 1;
                if (!firstSeen)
                    Add(findings, "error", "capability", "capability.duplicate_id",
                        "یک قابلیت دوبار ثبت شده است؛ رفتار نامشخص می‌شود.",
                        "A capability is registered twice; behaviour becomes ambiguous.",
                        Evidence("host", host, "id", id),
                        "ثبت تکراری را حذف کنید.", "Remove the duplicate registration.");
                if (string.IsNullOrWhiteSpace(row[2]) || string.IsNullOrWhiteSpace(row[3]) ||
                    string.IsNullOrWhiteSpace(row[4]))
                    Add(findings, "warning", "capability", "capability.incomplete_descriptor",
                        "توضیح یا آرگومان یک قابلیت ناقص است؛ مدل درست استفاده‌اش نمی‌کند.",
                        "A capability description/arguments are incomplete; the model will misuse it.",
                        Evidence("host", host, "id", id),
                        "دسته، توضیح و آرگومان را کامل کنید.",
                        "Complete category, description and arguments.");
                if (!Regex.IsMatch(id, @"^[a-z0-9_]+\.[a-z0-9_]+$"))
                    Add(findings, "info", "capability", "capability.id_format",
                        "نام قابلیت از قالب استاندارد پیروی نمی‌کند.",
                        "Capability id does not follow the standard format.",
                        Evidence("host", host, "id", id),
                        "قالب category.action را نگه دارید.", "Keep the category.action format.");
            }
            if (malformedRows > 0)
                Add(findings, "warning", "capability",
                    "capability.malformed_rows",
                    "برخی ردیف‌های قابلیت ناقص‌اند و بررسی نشدند.",
                    "Some capability rows are malformed and were not audited.",
                    Evidence("malformedRows", malformedRows),
                    "ردیف‌های ناقص را کامل کنید.",
                    "Complete the malformed rows.");
            // Baseline completeness: a drop means a surface silently vanished.
            CheckCount(findings, counts, "Excel", ExcelCapabilityBaseline);
            CheckCount(findings, counts, "Word", WordCapabilityBaseline);
            CheckCount(findings, counts, "PowerPoint",
                PowerPointCapabilityBaseline);
        }

        private static void CheckCount(List<JObject> findings,
            Dictionary<string, int> counts, string host, int baseline)
        {
            int count;
            if (!counts.TryGetValue(host, out count)) count = 0;
            if (count >= baseline) return;
            Add(findings, "warning", "capability", "capability.surface_shrunk",
                "تعداد قابلیت‌های این برنامه کمتر از حد کامل است؛ بخشی ناقص شده.",
                "Capability count for this host is below the complete baseline; a surface is incomplete.",
                Evidence("host", host, "count", count, "baseline", baseline),
                "قابلیت‌های حذف‌شده را برگردانید یا دلیل را مستند کنید.",
                "Restore removed capabilities or document why.");
        }

        internal static JObject CapabilityCounts(IList<string[]> rows)
        {
            var counts = new JObject();
            var seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            int malformed = 0, duplicates = 0;
            foreach (string[] row in rows ?? new List<string[]>())
            {
                // Same malformed definition as AuditCapabilities
                // (<5): counts said Excel=161/malformed=0 while
                // findings said surface_shrunk at 160.
                if (row == null || row.Length < 5)
                { malformed++; continue; }
                // Case-split host buckets (Excel/excel)
                // never reconciled with capabilityBaselines.
                string host = SafeToken(row[0], 32);
                if (string.Equals(host, "excel",
                        StringComparison.OrdinalIgnoreCase))
                    host = "Excel";
                else if (string.Equals(host, "word",
                        StringComparison.OrdinalIgnoreCase))
                    host = "Word";
                else if (string.Equals(host, "powerpoint",
                        StringComparison.OrdinalIgnoreCase))
                    host = "PowerPoint";
                if (!seen.Add(host + "|" + (row[1] ?? "")))
                { duplicates++; continue; }
                // Host named total/malformedRows was counted
                // then overwritten by reconciliation fields.
                string hostKey = host == "total" ||
                    host == "malformedRows" ||
                    host == "duplicateRows"
                    ? "host:" + host : host;
                counts[hostKey] =
                    ((int?)counts[hostKey] ?? 0) + 1;
            }
            // total reconciles: unique host counts + malformed +
            // duplicates = every input row, nothing silent.
            int unique = 0;
            foreach (JProperty prop in counts.Properties())
                unique += (int)prop.Value;
            counts["malformedRows"] = malformed;
            counts["duplicateRows"] = duplicates;
            counts["total"] = unique + malformed + duplicates;
            return counts;
        }

        // ------------------------------------------------------------------
        // Settings validation (collect every bad key, never the value).
        // ------------------------------------------------------------------

        internal static void AuditSettings(OmnixSettings s, List<JObject> findings)
        {
            if (s == null) return;
            if (!string.IsNullOrEmpty(s.UiLanguage) &&
                s.UiLanguage != "fa" && s.UiLanguage != "en")
                Add(findings, "warning", "settings", "settings.invalid_language",
                    "زبان رابط در تنظیمات نامعتبر است.", "UI language setting is invalid.",
                    Evidence("key", "UiLanguage"),
                    "زبان را فارسی یا انگلیسی انتخاب کنید.",
                    "Choose Persian or English.");
            if (!Enum.IsDefined(typeof(Tools.AgentMode), s.AgentMode))
                Add(findings, "error", "settings", "settings.invalid_agent_mode",
                    "حالت ایجنت در تنظیمات خراب است؛ ممکن است نوشتن خودکار شود.",
                    "Agent mode setting is corrupt; writes could auto-apply.",
                    Evidence("key", "AgentMode", "value", (int)s.AgentMode),
                    "حالت را در تنظیمات دوباره انتخاب کنید.",
                    "Re-select the mode in settings.");
            if (s.ExecutionStepDelayMs < 0 || s.ExecutionStepDelayMs > 5000)
                Add(findings, "warning", "settings", "settings.step_delay_out_of_range",
                    "تأخیر مراحل اجرا بیرون از حد مجاز است.",
                    "Execution step delay is out of range.",
                    Evidence("key", "ExecutionStepDelayMs", "value", s.ExecutionStepDelayMs),
                    "سرعت اجرا را دوباره تنظیم کنید.", "Re-set the execution speed.");
            if (string.IsNullOrWhiteSpace(s.SelectedProviderId))
                Add(findings, "info", "settings", "settings.no_provider_selected",
                    "هنوز ارائه‌دهنده‌ای انتخاب نشده است.",
                    "No provider is selected yet.",
                    Evidence("key", "SelectedProviderId"),
                    "یک ارائه‌دهندهٔ رایگان انتخاب کنید.", "Pick a free provider.");
            AuditEndpoint(findings, "CustomProvider", s.CustomProvider);
            AuditEndpoint(findings, "AgentRouter", s.AgentRouter);
        }

        private static void AuditEndpoint(List<JObject> findings, string key,
            CustomProviderConfig cfg)
        {
            if (cfg == null || string.IsNullOrWhiteSpace(cfg.BaseUrl)) return;
            Uri uri;
            if (!Uri.TryCreate(cfg.BaseUrl.Trim(), UriKind.Absolute, out uri))
            {
                Add(findings, "warning", "settings", "settings.endpoint_url_invalid",
                    "نشانی ارائه‌دهندهٔ سفارشی معتبر نیست.",
                    "Custom provider URL is invalid.",
                    Evidence("key", key + ".BaseUrl"),
                    "نشانی کامل را وارد کنید.", "Enter a complete URL.");
                return;
            }
            // Loopback/private-LAN HTTP is an explicitly supported shape
            // (local Ollama/LM Studio on another machine); only a public
            // HTTP endpoint leaks the key in transit.
            bool local = uri.IsLoopback || IsPrivateHost(uri.Host);
            if (uri.Scheme != "https" && !local)
                Add(findings, "error", "settings", "settings.endpoint_not_https",
                    "نشانی ارائه‌دهنده HTTPS نیست؛ کلید در مسیر لو می‌رود.",
                    "Provider endpoint is not HTTPS; the key can leak in transit.",
                    Evidence("key", key + ".BaseUrl", "scheme", uri.Scheme),
                    "از نشانی HTTPS استفاده کنید.", "Use an HTTPS endpoint.");
            if (!string.IsNullOrEmpty(uri.UserInfo))
                Add(findings, "error", "settings", "settings.endpoint_embedded_credentials",
                    "در نشانی ارائه‌دهنده نام کاربری/رمز جاسازی شده است.",
                    "Credentials are embedded in the provider URL.",
                    Evidence("key", key + ".BaseUrl"),
                    "اعتبارنامه را از نشانی حذف کنید.",
                    "Remove credentials from the URL.");
        }

        internal static bool IsPrivateHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            host = host.Trim().Trim('[', ']').ToLowerInvariant();
            if (host == "localhost" || host.EndsWith(".local")) return true;
            System.Net.IPAddress ip;
            if (!System.Net.IPAddress.TryParse(host, out ip)) return false;
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
                return b[0] == 10 || b[0] == 127 ||
                    (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && b[1] == 168) ||
                    (b[0] == 169 && b[1] == 254);
            // IPv6 loopback / unique-local fc00::/7 / link-local fe80::/10.
            return ip.Equals(System.Net.IPAddress.IPv6Loopback) ||
                (b[0] & 0xFE) == 0xFC ||
                (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);
        }

        // ------------------------------------------------------------------
        // Skill packs + routing probes.
        // ------------------------------------------------------------------

        private static List<SkillPack> LoadBundledPacks()
        {
            int texts, unparsed;
            return LoadBundledPacks(out texts, out unparsed);
        }

        private static List<SkillPack> LoadBundledPacks(
            out int bundledTexts, out int unparsedTexts)
        {
            bundledTexts = 0;
            unparsedTexts = 0;
            var packs = new List<SkillPack>();
            try
            {
                foreach (string text in SkillLoader.BundledTexts(typeof(BugMonitorAudit).Assembly))
                {
                    bundledTexts++;
                    string error;
                    SkillPack pack = SkillPackParser.Parse(text, "bundled", out error);
                    // A bundled pack that fails to parse is a missing
                    // skill, counted in the inventory, never silent.
                    if (pack != null) packs.Add(pack);
                    else unparsedTexts++;
                }
            }
            catch { }
            return packs;
        }

        /// <summary>Skill inventory for the sendable report: count,
        /// per-host counts, bounded id list (explicit truncation flag
        /// + omitted count), instruction-size totals and slice/title
        /// truncation risk. Ids and counts only, never instructions.</summary>
        internal static JObject SkillInventory(IList<SkillPack> packs,
            int bundledTexts, int unparsedTexts)
        {
            packs = packs ?? new List<SkillPack>();
            var byHost = new JObject();
            var ids = new JArray();
            long totalChars = 0;
            int maxChars = 0, overSlice = 0, titleAtCap = 0;
            const int MaxIds = 128;
            foreach (SkillPack pack in packs)
            {
                if (pack == null) continue;
                string host = pack.Host.ToString();
                byHost[host] = ((int?)byHost[host] ?? 0) + 1;
                if (ids.Count < MaxIds) ids.Add(SafeToken(pack.Id, 80));
                int chars = (pack.Instructions ?? "").Length;
                totalChars += chars;
                if (chars > maxChars) maxChars = chars;
                if (chars > SkillSliceBudgetChars) overSlice++;
                if ((pack.TitleEn ?? "").Length >= SkillTitleCapChars ||
                    (pack.TitleFa ?? "").Length >= SkillTitleCapChars)
                    titleAtCap++;
            }
            int nonNullPacks = 0;
            foreach (SkillPack pack in packs)
                if (pack != null) nonNullPacks++;
            var inventory = new JObject
            {
                ["count"] = nonNullPacks,
                ["byHost"] = byHost,
                ["ids"] = ids,
                ["idsTruncated"] = nonNullPacks > ids.Count,
                ["idsOmitted"] = Math.Max(0, nonNullPacks - ids.Count),
                ["totalInstructionChars"] = totalChars,
                ["maxInstructionChars"] = maxChars,
                ["sliceBudgetChars"] = SkillSliceBudgetChars,
                ["packsOverSliceBudget"] = overSlice,
                ["titlesAtCap"] = titleAtCap
            };
            if (bundledTexts >= 0)
            {
                inventory["bundledTexts"] = bundledTexts;
                inventory["unparsedBundledTexts"] = unparsedTexts;
            }
            return inventory;
        }

        internal static void AuditSkills(IList<SkillPack> packs, List<JObject> findings)
        {
            packs = packs ?? new List<SkillPack>();
            int nonNullPacks = 0;
            foreach (SkillPack pack in packs)
                if (pack != null) nonNullPacks++;
            if (nonNullPacks == 0)
            {
                Add(findings, "error", "skill", "skill.no_packs_loaded",
                    "هیچ اسکلی بار نشده است؛ مدل بدون راهنما کار می‌کند.",
                    "No skill packs loaded; the model works without guidance.",
                    Evidence("count", packs.Count),
                    "نصاب را دوباره اجرا کنید.", "Re-run the installer.");
                return;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SkillPack pack in packs)
            {
                if (pack == null) continue;
                string id = pack.Id ?? "";
                if (!seen.Add(id))
                    Add(findings, "error", "skill", "skill.duplicate_id",
                        "دو اسکل با یک نام ثبت شده‌اند.",
                        "Two skill packs share one id.",
                        Evidence("id", id),
                        "نام اسکل‌ها را یکتا کنید.", "Make skill ids unique.");
                if (string.IsNullOrWhiteSpace(pack.TitleFa) ||
                    string.IsNullOrWhiteSpace(pack.TitleEn))
                    Add(findings, "warning", "skill", "skill.missing_title",
                        "عنوان فارسی یا انگلیسی اسکل نیست.",
                        "Skill title missing in Persian or English.",
                        Evidence("id", id),
                        "هر دو عنوان را کامل کنید.", "Complete both titles.");
                if (pack.Triggers == null || pack.Triggers.Length == 0)
                    Add(findings, "error", "skill", "skill.no_triggers",
                        "اسکل هیچ کلیدواژهٔ فعال‌سازی ندارد و هرگز انتخاب نمی‌شود.",
                        "Skill has no triggers and will never be selected.",
                        Evidence("id", id),
                        "کلیدواژهٔ فارسی و انگلیسی اضافه کنید.",
                        "Add Persian and English triggers.");
                if (pack.Checks == null || pack.Checks.Length == 0)
                    Add(findings, "warning", "skill", "skill.no_checks",
                        "اسکل چک‌لیست پذیرش ندارد؛ کیفیت خروجی سنجیده نمی‌شود.",
                        "Skill has no acceptance checks; output quality is unverified.",
                        Evidence("id", id),
                        "چک‌لیست پذیرش اضافه کنید.", "Add acceptance checks.");
                if (pack.Examples == null || pack.Examples.Length == 0)
                    Add(findings, "warning", "skill", "skill.no_examples",
                        "اسکل مثال ندارد؛ مدل ضعیف از مثال بهتر یاد می‌گیرد.",
                        "Skill has no examples; weak models learn best from examples.",
                        Evidence("id", id),
                        "مثال فارسی واقعی اضافه کنید.", "Add real Persian examples.");
                if ((pack.Instructions ?? "").Length < 200)
                    Add(findings, "warning", "skill", "skill.instructions_too_short",
                        "دستورهای اسکل بسیار کوتاه و ناقص است.",
                        "Skill instructions are very short and incomplete.",
                        Evidence("id", id, "chars", (pack.Instructions ?? "").Length),
                        "دستورها را کامل و دقیق کنید.",
                        "Complete the instructions precisely.");
                int major, minor;
                // Self-compare was always 0: this finding could
                // never fire.
                if (!TryParseTwoNumber(pack.Version, out major, out minor))
                    Add(findings, "info", "skill", "skill.version_unparseable",
                        "نسخهٔ اسکل خوانا نیست.", "Skill version is unparseable.",
                        Evidence("id", id, "version", pack.Version ?? ""),
                        "نسخه را اصلاح کنید.", "Fix the version.");
            }
            // Slice truncation, aggregated: instructions over the slice
            // budget are truncated at load; titles at the parser cap
            // may already have been truncated. One finding, not per pack.
            int overSlice = 0, titleAtCap = 0, maxChars = 0;
            foreach (SkillPack pack in packs)
            {
                if (pack == null) continue;
                int chars = (pack.Instructions ?? "").Length;
                if (chars > maxChars) maxChars = chars;
                if (chars > SkillSliceBudgetChars) overSlice++;
                if ((pack.TitleEn ?? "").Length >= SkillTitleCapChars ||
                    (pack.TitleFa ?? "").Length >= SkillTitleCapChars)
                    titleAtCap++;
            }
            if (overSlice > 0 || titleAtCap > 0)
                Add(findings, "info", "skill", "skill.slice_truncation_risk",
                    "دستورهای برخی اسکل‌ها از بودجهٔ برش بزرگ‌تر است و هنگام بار شدن بریده می‌شود.",
                    "Some skill instructions exceed the slice budget and are truncated at load.",
                    Evidence("packsOverSliceBudget", overSlice,
                             "sliceBudgetChars", SkillSliceBudgetChars,
                             "maxInstructionChars", maxChars,
                             "titlesAtCap", titleAtCap,
                             "packCount", packs.Count),
                    "بخش‌های کلیدی را اول دستورها بیاورید تا در برش بماند.",
                    "Put key guidance first so it survives the slice.");
            // Routing probes: fixed fa/en requests must select the right pack.
            Probe(findings, packs, SkillHost.Excel, "یک دیتابیس تانگ تیل بساز", "afghan-business");
            Probe(findings, packs, SkillHost.Excel, "build a shop database", "excel-database");
            Probe(findings, packs, SkillHost.Word, "یک مکتوب رسمی بنویس", "word-document");
            Probe(findings, packs, SkillHost.PowerPoint, "یک ارایه آموزشی بساز", "powerpoint-deck");
        }

        private static void Probe(List<JObject> findings, IList<SkillPack> packs,
            SkillHost host, string request, string expectedId)
        {
            bool exists = false;
            foreach (SkillPack p in packs)
                if (p != null && string.Equals(p.Id, expectedId, StringComparison.OrdinalIgnoreCase))
                    exists = true;
            if (!exists)
            {
                // No count check reports this: removing one probed
                // pack while others remained passed silently.
                Add(findings, "warning", "skill",
                    "skill.missing_expected_pack",
                    "یک اسکل مورد انتظار نیست؛ مسیریابی آن درخواست ناقص است.",
                    "An expected skill pack is missing; its requests cannot route correctly.",
                    Evidence("host", host.ToString(),
                             "expected", expectedId),
                    "اسکل حذف‌شده را برگردانید.",
                    "Restore the missing skill pack.");
                return;
            }
            List<SkillPack> selected = SkillSelector.Select(packs, host, request);
            foreach (SkillPack p in selected)
                if (string.Equals(p.Id, expectedId, StringComparison.OrdinalIgnoreCase)) return;
            Add(findings, "warning", "skill", "skill.routing_probe_failed",
                "درخواست نمونه به اسکل درست نرفت؛ مسیریابی ناقص است.",
                "A sample request did not route to the correct skill; routing is incomplete.",
                Evidence("host", host.ToString(), "expected", expectedId,
                         "selected", selected.Count > 0 ? selected[0].Id : "none"),
                "کلیدواژه‌های اسکل را کامل کنید.", "Complete the skill triggers.");
        }

        private static bool TryParseTwoNumber(string version, out int major, out int minor)
        {
            major = minor = 0;
            if (string.IsNullOrEmpty(version)) return false;
            string[] parts = version.Trim().TrimStart('v').Split('.');
            // Exactly two non-negative numbers (Ali rule):
            // 1.2.3 and -1.-2 passed the old >=2 check.
            return parts.Length == 2 &&
                   int.TryParse(parts[0], out major) && major >= 0 &&
                   int.TryParse(parts[1], out minor) && minor >= 0;
        }

        // ------------------------------------------------------------------
        // Formula / table / design-rule audit (pure input, no document data
        // beyond headers/formulas the caller already validated).
        // ------------------------------------------------------------------

        internal static void AuditTable(IList<string> headers,
            IList<string> formulas, List<JObject> findings)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string header in headers ?? new List<string>())
            {
                string h = (header ?? "").Trim();
                if (h.Length == 0)
                {
                    Add(findings, "warning", "table", "table.empty_header",
                        "سرستون خالی هست؛ جدول ناقص است.",
                        "An empty column header exists; the table is incomplete.",
                        Evidence("header", ""),
                        "برای هر ستون سرستون بنویسید.", "Give every column a header.");
                    continue;
                }
                if (!seen.Add(h))
                    Add(findings, "warning", "table", "table.duplicate_header",
                        "سرستون تکراری هست و گزارش‌گیری را خراب می‌کند.",
                        "Duplicate header breaks reporting.",
                        Evidence("headerChars", h.Length,
                            "headerHash", HeadHash(h)),
                        "سرستون‌ها را یکتا کنید.", "Make headers unique.");
                foreach (string forbidden in new[]
                    { "بنزین فروشی", "پمپ بنزین", "داروخانه", "رستوران", "بیمارستان",
                      "دانشگاه", "خودرو", "تلفن همراه", "مغازه" })
                    if (h.IndexOf(forbidden, StringComparison.Ordinal) >= 0)
                        Add(findings, "warning", "table", "table.forbidden_dari_term",
                            "واژهٔ غیرافغانی در سرستون به‌کار رفته است.",
                            "A non-Afghan term is used in a header.",
                            Evidence("headerChars", h.Length,
                                "headerHash", HeadHash(h),
                                "term", forbidden),
                            "واژهٔ دری افغان را به‌کار ببرید (مثل تانگ تیل، دواخانه).",
                            "Use the Afghan Dari term (e.g. تانگ تیل, دواخانه).");
            }
            bool hasTotal = false;
            foreach (string formula in formulas ?? new List<string>())
            {
                string f = (formula ?? "").Trim();
                if (f.Length == 0) continue;
                if (!f.StartsWith("=", StringComparison.Ordinal))
                    Add(findings, "info", "formula", "formula.missing_equals",
                        "فرمول بدون علامت مساوی نوشته شده و حساب نمی‌شود.",
                        "Formula written without '=' will not calculate.",
                        Evidence("formulaChars", f.Length, "formulaHash", HeadHash(f)),
                        "فرمول را با = شروع کنید.", "Start the formula with =.");
                // Scan outside string literals: "=\"SUM(x)\"" is
                // text, not a totals formula; substring FPs flagged
                // risky functions named inside literals/labels.
                string upper = StripStringLiterals(f)
                    .ToUpperInvariant();
                if (Regex.IsMatch(upper, @"(?<![A-Z0-9_.])SUM\s*\("))
                    hasTotal = true;
                foreach (string bad in new[]
                    { "WEBSERVICE", "INDIRECT", "OFFSET", "RAND(", "NOW()", "TODAY()",
                      "CUBE", "DDE", "[", "!" })
                {
                    // '!' alone is a normal sheet reference; only flag it
                    // with an external-workbook bracket, handled by "[".
                    if (bad == "!") continue;
                    bool hit = bad == "["
                        ? upper.Contains("[")
                        : Regex.IsMatch(upper,
                            @"(?<![A-Z0-9_.])" +
                            Regex.Escape(bad.TrimEnd('(')) +
                            @"\s*\(");
                    if (hit)
                        Add(findings, bad == "WEBSERVICE" || bad == "[" ? "error" : "warning",
                            "formula", "formula.risky_function",
                            "فرمول از تابع پرخطر یا بیرونی استفاده می‌کند.",
                            "Formula uses a risky or external function.",
                            Evidence("function", bad, "formulaHead", Head(f)),
                            "فرمول امن داخلی به‌کار ببرید (INDEX/MATCH، SUMIF).",
                            "Use a safe internal formula (INDEX/MATCH, SUMIF).");
                }
                bool rejected = false;
                if (f.StartsWith("=", StringComparison.Ordinal))
                {
                    try { OfficeWriteSafety.ValidateExcelFormula(f); }
                    catch { rejected = true; }
                }
                if (rejected)
                    Add(findings, "error", "formula", "formula.rejected_by_safety",
                        "فرمول از بررسی امنیت رد شد.",
                        "Formula was rejected by the safety check.",
                        Evidence("formulaChars", f.Length, "formulaHash", HeadHash(f)),
                        "فرمول را اصلاح کنید.", "Fix the formula.");
            }
            if (formulas != null && formulas.Count > 0 && !hasTotal)
                Add(findings, "info", "table", "table.no_total_formula",
                    "هیچ فرمول مجموعی نیست؛ جدول شاید ردیف مجموع ندارد.",
                    "No SUM formula exists; the table may lack a totals row.",
                    Evidence("formulaCount", formulas.Count),
                    "ردیف مجموع زنده اضافه کنید.", "Add a live totals row.");
        }

        private static string StripStringLiterals(string formula)
        {
            var sb = new System.Text.StringBuilder();
            bool inLiteral = false;
            for (int i = 0; i < (formula ?? "").Length; i++)
            {
                char c = formula[i];
                if (c == '"')
                {
                    if (inLiteral && i + 1 < formula.Length &&
                        formula[i + 1] == '"') { i++; continue; }
                    inLiteral = !inLiteral;
                    continue;
                }
                if (!inLiteral) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string HeadHash(string text)
        {
            using (var sha = System.Security.Cryptography.SHA256
                .Create())
            {
                byte[] hash = sha.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes(text ?? ""));
                return BitConverter.ToString(hash, 0, 6)
                    .Replace("-", "").ToLowerInvariant();
            }
        }

        private static string Head(string text)
        {
            text = text ?? "";
            return text.Length <= 40 ? text : text.Substring(0, 40);
        }

        // ------------------------------------------------------------------
        // Memory / timing / provider aggregates.
        // ------------------------------------------------------------------

        internal static void AuditMemory(List<JObject> findings)
        {
            try
            {
                long workingSet;
                using (Process p = Process.GetCurrentProcess())
                    workingSet = p.WorkingSet64;
                long managed = GC.GetTotalMemory(false);
                if (workingSet > MemoryWarnBytes)
                    Add(findings, workingSet > MemoryFailBytes ? "error" : "warning",
                        "performance", "perf.memory_high",
                        "مصرف حافظه بالاست و Office ممکن است کند یا هنگ شود.",
                        "Memory use is high; Office may slow down or hang.",
                        Evidence("workingSetMb", workingSet / (1024 * 1024),
                                 "managedMb", managed / (1024 * 1024),
                                 "warnMb", MemoryWarnBytes / (1024 * 1024)),
                        "پنجره‌های اضافی را ببندید؛ اگر تکرار شد گزارش کنید.",
                        "Close extra windows; report if it repeats.");
            }
            catch { }
        }

        internal static bool AuditTimingStats(List<JObject> findings)
        {
            bool hasData = false;
            lock (Gate)
            {
                foreach (KeyValuePair<string, List<long>> pair in Timings)
                {
                    if (pair.Value.Count < 3) continue;
                    hasData = true;
                    var sorted = new List<long>(pair.Value);
                    sorted.Sort();
                    long p95 = sorted[Math.Min(sorted.Count - 1,
                        (int)Math.Ceiling(sorted.Count * 0.95) - 1)];
                    long warn = pair.Key.IndexOf("startup",
                        StringComparison.OrdinalIgnoreCase) >= 0 ? StartupWarnMs : UiBlockWarnMs;
                    if (p95 > warn)
                        Add(findings, "warning", "performance", "perf.p95_over_budget",
                            "این عملیات معمولاً کند است (نه فقط یک بار).",
                            "This operation is usually slow (not just once).",
                            Evidence("operation", pair.Key, "p95Ms", p95,
                                     "count", pair.Value.Count, "warnMs", warn),
                            "این مسیر را بهینه کنید.", "Optimise this path.");
                }
            }
            return hasData;
        }

        internal static bool AuditProviderStats(List<JObject> findings)
        {
            bool hasData = false;
            lock (Gate)
            {
                foreach (KeyValuePair<string, ProviderStats> pair in Providers)
                {
                    hasData = true;
                    ProviderStats s = pair.Value;
                    if (s.Count >= 3 && s.MaxMs > ProviderWarnMs)
                        Add(findings, "info", "provider", "provider.latency_history",
                            "سابقهٔ پاسخ بسیار کند از این ارائه‌دهنده ثبت شده است.",
                            "Very slow responses from this provider are on record.",
                            Evidence("provider", pair.Key, "count", s.Count,
                                     "maxMs", s.MaxMs, "errors", s.Errors),
                            "اگر ادامه یافت وضعیت ارائه‌دهندهٔ انتخاب‌شده را در تنظیمات بررسی کنید.",
                            "Check the selected provider in Settings if it continues.");
                }
            }
            return hasData;
        }

        // ------------------------------------------------------------------
        // Finding plumbing: severity, evidence, fa/en hints, dedupe record.
        // ------------------------------------------------------------------

        internal const int MaxFindings = 512;
        internal static void Add(List<JObject> findings, string severity,
            string category, string checkId, string titleFa, string titleEn,
            JObject evidence, string fixFa, string fixEn)
        {
            // Bounded findings: unbounded lists bloated the report
            // and the bug document. Overflow folds into one counted
            // truncation finding.
            if (findings.Count >= MaxFindings)
            {
                foreach (JObject existing in findings)
                    if ((string)existing["checkId"] ==
                        "audit.findings_truncated")
                    {
                        var ev = existing["evidence"] as JObject;
                        if (ev != null)
                            ev["omitted"] =
                                ((int?)ev["omitted"] ?? 0) + 1;
                        return;
                    }
                findings.Add(new JObject
                {
                    ["checkId"] = "audit.findings_truncated",
                    ["severity"] = "warning",
                    ["category"] = "monitor",
                    ["titleFa"] = "یافته‌های ممیزی بیش از حد بود و بخشی حذف شد.",
                    ["titleEn"] = "Audit findings exceeded the cap; some were omitted.",
                    ["evidence"] = Evidence("omitted", 1,
                        "cap", MaxFindings),
                    ["fixHintFa"] = "گزارش کامل را بفرستید.",
                    ["fixHintEn"] = "Send the complete report."
                });
                return;
            }
            findings.Add(new JObject
            {
                ["checkId"] = checkId,
                ["severity"] = severity,
                ["category"] = category,
                ["titleFa"] = titleFa,
                ["titleEn"] = titleEn,
                ["evidence"] = evidence ?? new JObject(),
                ["fixHintFa"] = fixFa,
                ["fixHintEn"] = fixEn
            });
        }

        internal static JObject Evidence(params object[] keyValues)
        {
            var obj = new JObject();
            for (int i = 0; i + 1 < keyValues.Length; i += 2)
            {
                string key = Convert.ToString(keyValues[i], CultureInfo.InvariantCulture);
                object value = keyValues[i + 1];
                // Allowlist: only scalars, strings capped — evidence can
                // never smuggle document content or secrets into the file.
                if (value is string)
                {
                    string s = (string)value;
                    obj[key] = s.Length <= 120 ? s : s.Substring(0, 120);
                }
                else if (value is bool) obj[key] = (bool)value;
                else if (value is int) obj[key] = (int)value;
                else if (value is long) obj[key] = (long)value;
                else if (value is double) obj[key] = Math.Round((double)value, 2);
                else obj[key] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }
            return obj;
        }

        private static bool RecordFindings(List<JObject> findings, string host, string office)
        {
            int dropped;
            return RecordFindings(findings, host, office,
                out dropped);
        }

        private static bool RecordFindings(List<JObject> findings,
            string host, string office, out int dropped)
        {
            // One document rewrite for the whole batch (see
            // BugMonitor). Result returned: callers used to claim
            // findings recorded even when persistence failed or
            // findings were dropped before persist.
            dropped = 0;
            try
            {
                return BugMonitor.RecordAuditFindings(
                    findings, host, office, out dropped);
            }
            catch { return false; }
        }

        /// <summary>Session timing/provider aggregates for the sendable
        /// report: normal samples are evidence too, not only over-budget
        /// findings. Numbers and safe tokens only.</summary>
        internal static JObject PerformanceSnapshot()
        {
            var operations = new JObject();
            var providers = new JObject();
            lock (Gate)
            {
                foreach (KeyValuePair<string, List<long>> pair in Timings)
                {
                    if (pair.Value.Count == 0) continue;
                    var sorted = new List<long>(pair.Value);
                    sorted.Sort();
                    long sum = 0;
                    foreach (long v in sorted)
                    {
                        long clamped = Math.Max(0,
                            Math.Min(v,
                                7L * 24 * 3600 * 1000));
                        sum = sum > long.MaxValue - clamped
                            ? long.MaxValue : sum + clamped;
                    }
                    long totalCount;
                    TimingTotals.TryGetValue(pair.Key,
                        out totalCount);
                    operations[pair.Key] = new JObject
                    {
                        ["count"] = totalCount > 0
                            ? totalCount : sorted.Count,
                        ["retainedCount"] = sorted.Count,
                        ["omittedCount"] = Math.Max(0,
                            totalCount - sorted.Count),
                        ["lastMs"] = pair.Value[pair.Value.Count - 1],
                        ["minMs"] = sorted[0],
                        ["maxMs"] = sorted[sorted.Count - 1],
                        ["avgMs"] = sum / sorted.Count,
                        ["p95Ms"] = sorted[Math.Min(sorted.Count - 1,
                            (int)Math.Ceiling(sorted.Count * 0.95) - 1)]
                    };
                }
                foreach (KeyValuePair<string, ProviderStats> pair in Providers)
                {
                    ProviderStats st = pair.Value;
                    providers[pair.Key] = new JObject
                    {
                        ["count"] = st.Count,
                        ["errors"] = st.Errors,
                        // 6dp: 1/10000 rounded to 0.0 at 3dp
                        // while errors=1.
                        ["errorRate"] = st.Count == 0 ? 0 :
                            Math.Round((double)st.Errors / st.Count, 6),
                        ["maxMs"] = st.MaxMs,
                        ["lastMs"] = st.LastMs,
                        ["lastStatus"] = st.LastStatus
                    };
                }
            }
            return new JObject
            {
                ["operations"] = operations,
                ["providers"] = providers,
                ["budgetsMs"] = new JObject
                {
                    ["startupWarn"] = StartupWarnMs,
                    ["startupFail"] = StartupFailMs,
                    ["uiBlockWarn"] = UiBlockWarnMs,
                    ["uiBlockFail"] = UiBlockFailMs,
                    ["providerWarn"] = ProviderWarnMs,
                    ["providerFail"] = ProviderFailMs
                }
            };
        }

        private static string SafeToken(string value, int max)
        {
            var chars = new List<char>();
            foreach (char ch in (value ?? "").Trim())
            {
                if (chars.Count >= max) break;
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.')
                    chars.Add(ch);
            }
            return chars.Count == 0 ? "unknown" : new string(chars.ToArray());
        }

        private static double Round2(double value) { return Math.Round(value, 2); }

        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _lastReport = null;
                Timings.Clear();
                    TimingTotals.Clear();
                Providers.Clear();
            }
        }
    }
}
