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
        // Integration-lane audit findings cap.
        internal const int MaxFindings = 512;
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
        // Serializes whole audit runs (startup vs About-view dual
        // audit): findings batches, run identity and LastReport
        // publication must never interleave between two runs.
        private static readonly object AuditGate = new object();
        private static bool _ranThisSession;
        private static JObject _lastReport;
        private static readonly Dictionary<string, List<long>> Timings =
            new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        // mon0837: the 200-sample retained window was silent:
        // count/min/avg read as all-time while evicted samples
        // vanished. All-time totals ride alongside.
        private sealed class TimingTotals
        {
            public long Total; public long Dropped;
            public long Sum; public long Min; public long Max;
        }
        private static readonly Dictionary<string, TimingTotals>
            TimingTotalMap = new Dictionary<string, TimingTotals>(
                StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, ProviderStats> Providers =
            new Dictionary<string, ProviderStats>(StringComparer.OrdinalIgnoreCase);

        private sealed class ProviderStats
        {
            public int Count; public int Errors; public long MaxMs; public long LastMs;
            // mon0937: providers had max/last only; typical
            // (avg) and best (min) latency were unrecorded.
            public long MinMs = long.MaxValue; public long SumMs;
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
            // Hold AuditGate across check-and-run: a concurrent caller
            // waits for the whole run instead of reading a stale/null
            // report, and the session latch is set only after a report
            // exists — a throwing audit stays retryable, never latched
            // as "ran" with nothing to show.
            lock (AuditGate)
            {
                lock (Gate) { if (_ranThisSession) return _lastReport != null; }
                try
                {
                    JObject report = Audit(env, null, null, null, null, null);
                    if (report == null) return false;
                    // mon1237: a report whose findings/snapshot
                    // never landed latched the session as "ran"
                    // and was never retried; stay retryable.
                    if (BugMonitor.SafeBool(
                            report["findingsPersisted"]) &&
                        BugMonitor.SafeBool(
                            report["snapshotPersisted"]))
                        lock (Gate) _ranThisSession = true;
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>Record one operation timing; over-budget operations are
        /// recorded as findings immediately (slow = a bug, even if it works).</summary>
        public static void RecordTiming(string operation, long elapsedMs, string host)
        {
            try
            {
                string op = SafeToken(operation, 64);
                // Cap like the monitor event duration: an absurd
                // elapsed wrapped PerformanceSnapshot avgMs
                // negative and poisoned finding evidence.
                // mon2137d26: keep raw for the mirror call
                // so its durationMsCapped stamp can fire;
                // aggregates use the capped value.
                long rawElapsedMs = elapsedMs;
                elapsedMs = BugMonitor.CapDurationMs(elapsedMs);
                lock (Gate)
                {
                    // Bound distinct operation names: an unbounded token
                    // source must not grow this dictionary for the session.
                    // mon0737: overflow folded into a real "other"
                    // operation, and reassigning op made the
                    // monitor event, slow finding and startup/UI
                    // threshold use the bucket name instead of
                    // the operation that actually ran. Only the
                    // dictionary key is bucketed/escaped.
                    string timingKey = BugMonitor.EscapeOverflowKey(op);
                    if (!Timings.ContainsKey(timingKey) &&
                        Timings.Count >= 64 &&
                        !BugMonitor.IsOverflowFamilyKey(timingKey))
                        timingKey = "other_omitted";
                    List<long> list;
                    if (!Timings.TryGetValue(timingKey, out list)) { list = new List<long>(); Timings[timingKey] = list; }
                    list.Add(elapsedMs);
                    TimingTotals totals;
                    if (!TimingTotalMap.TryGetValue(timingKey,
                            out totals))
                    {
                        totals = new TimingTotals
                        { Min = long.MaxValue };
                        TimingTotalMap[timingKey] = totals;
                    }
                    totals.Total++;
                    totals.Sum = elapsedMs > 0 &&
                        totals.Sum > long.MaxValue - elapsedMs
                        ? long.MaxValue : totals.Sum + elapsedMs;
                    if (elapsedMs < totals.Min)
                        totals.Min = elapsedMs;
                    if (elapsedMs > totals.Max)
                        totals.Max = elapsedMs;
                    if (list.Count > 200)
                    {
                        list.RemoveAt(0);
                        totals.Dropped++;
                    }
                }
                // Every timing is a timestamped monitor event too, not
                // only an aggregate: summary slowest/wait phases need it.
                BugMonitor.RecordStructured("info", "performance", op,
                    "timed", "performance/" + op + " timed durationMs=" + elapsedMs,
                    "host=" + (host ?? "") +
                    (rawElapsedMs < 0 || rawElapsedMs >
                        BugMonitor.MaxDurationMs
                        ? ";durationMsCapped=True" : ""),
                    rawElapsedMs, null, host,
                    Logger.OfficeVersion, BugMonitor.CurrentTraceId, true);
                long warn = IsStartupOperation(op)
                    ? StartupWarnMs : UiBlockWarnMs;
                long fail = IsStartupOperation(op)
                    ? StartupFailMs : UiBlockFailMs;
                if (elapsedMs > warn)
                {
                    var findings = new List<JObject>();
                    Add(findings, elapsedMs > fail ? "error" : "warning", "performance",
                        "perf.slow_operation",
                        "عملیات کند است و ممکن است Office را هنگ کند.",
                        "Operation is slow and may make Office feel hung.",
                        Evidence("operation", op, "elapsedMs", elapsedMs,
                                 "elapsedMsCapped",
                                 rawElapsedMs < 0 ||
                                 rawElapsedMs >
                                     BugMonitor.MaxDurationMs,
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
                long rawElapsedMs = elapsedMs;
                elapsedMs = BugMonitor.CapDurationMs(elapsedMs);
                ProviderStats stats;
                // mon0807: bucket count/errors were read after
                // the lock and blamed on the current provider:
                // an innocent first sample inherited the
                // overflow bucket's error rate under its own
                // name. Capture the stats identity + values
                // inside the lock.
                string statsKey = null;
                int statsCount = 0, statsErrors = 0;
                lock (Gate)
                {
                    // mon0737: same overflow family as Timings:
                    // a real "other" provider absorbed folded
                    // samples and the overflowed provider lost
                    // its identity in the event/finding evidence.
                    string providerKey =
                        BugMonitor.EscapeOverflowKey(id);
                    if (!Providers.ContainsKey(providerKey) &&
                        Providers.Count >= 64 &&
                        !BugMonitor.IsOverflowFamilyKey(providerKey))
                        providerKey = "other_omitted";
                    if (!Providers.TryGetValue(providerKey, out stats))
                    { stats = new ProviderStats(); Providers[providerKey] = stats; }
                    stats.Count++;
                    if (!ok) stats.Errors++;
                    stats.LastMs = elapsedMs;
                    stats.LastStatus = httpStatus;
                    if (elapsedMs > stats.MaxMs) stats.MaxMs = elapsedMs;
                    if (elapsedMs < stats.MinMs) stats.MinMs = elapsedMs;
                    stats.SumMs = elapsedMs > 0 &&
                        stats.SumMs > long.MaxValue - elapsedMs
                        ? long.MaxValue : stats.SumMs + elapsedMs;
                    statsKey = providerKey;
                    statsCount = stats.Count;
                    statsErrors = stats.Errors;
                }
                // mon2307: a failed sample recorded as info was
                // invisible to failure counts.
                BugMonitor.RecordStructured(ok ? "info" : "warning",
                    "performance",
                    "provider_sample", ok ? "ok" : "failed",
                    "performance/provider_sample " + (ok ? "ok" : "failed") +
                    " durationMs=" + elapsedMs,
                    "provider=" + id + "; http=" + httpStatus +
                    "; host=" + (host ?? "") +
                    (rawElapsedMs < 0 || rawElapsedMs >
                        BugMonitor.MaxDurationMs
                        ? ";durationMsCapped=True" : ""),
                    rawElapsedMs, null, host, Logger.OfficeVersion,
                    BugMonitor.CurrentTraceId, true);
                var findings = new List<JObject>();
                if (elapsedMs > ProviderWarnMs)
                    Add(findings, elapsedMs > ProviderFailMs ? "error" : "warning", "provider",
                        "provider.slow_response",
                        "پاسخ ارائه‌دهنده بسیار کند است.",
                        "Provider response is very slow.",
                        Evidence("provider", id, "elapsedMs", elapsedMs,
                                 "elapsedMsCapped",
                                 rawElapsedMs < 0 ||
                                 rawElapsedMs >
                                     BugMonitor.MaxDurationMs,
                                 "warnMs", ProviderWarnMs, "httpStatus", httpStatus),
                        "اتصال اینترنت و وضعیت ارائه‌دهندهٔ انتخاب‌شده در تنظیمات را بررسی کنید.",
                        "Check the connection and the selected provider status in Settings.");
                if (statsCount >= 4 && statsErrors * 2 > statsCount)
                    Add(findings, "warning", "provider", "provider.high_error_rate",
                        "بیش از نیمی از درخواست‌های این ارائه‌دهنده خطا داده‌اند.",
                        "More than half of this provider's requests failed.",
                        Evidence("provider", statsKey, "count", statsCount,
                                 "errors", statsErrors, "lastStatus", httpStatus),
                        "کلید، مدل و وضعیت ارائه‌دهندهٔ انتخاب‌شده در تنظیمات را بررسی کنید.",
                        "Check key/model and the selected provider status in Settings.");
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
            // One run at a time: a second (dual) audit must not
            // interleave its findings or overwrite LastReport midway.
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
            // Reconciliation identity for this run: stamped on the
            // report, every finding, LastReport and (as traceId) the
            // persisted summary event, so dual audits can be told
            // apart and matched up in the sendable bug file. It is
            // deliberately NOT in finding evidence: evidence is the
            // dedupe fingerprint basis, and a per-run value there
            // would defeat repeatCount dedupe.
            string runId = Guid.NewGuid().ToString("N");
            // Report identity includes when it ran and how long it
            // took: dual runs must be orderable/timed from the
            // report itself, not only from the persisted summary.
            DateTime startedUtc = BugMonitor.MonotonicUtcNow();
            long startedTicks = Stopwatch.GetTimestamp();
            var findings = new List<JObject>();
            var skippedAreas = new List<string>();
            int checksRun = 0;
            checksRun += Run(findings, "design", () => AuditDesign(findings));
            checksRun += Run(findings, "environment", () => AuditEnvironment(env, findings));
            checksRun += Run(findings, "disk", () => AuditDisk(findings));
            checksRun += Run(findings, "version", () => AuditVersion(findings));
            checksRun += Run(findings, "performance", () => AuditMemory(findings));
            // Areas whose inputs were not supplied are skipped, and a
            // skip is recorded as a skip: it must never read as a pass.
            if (stringsFa != null || stringsEn != null)
                checksRun += Run(findings, "localization",
                    () => AuditLocalization(stringsFa, stringsEn, findings));
            else skippedAreas.Add("localization");
            if (capabilities != null)
                checksRun += Run(findings, "capability",
                    () => AuditCapabilities(capabilities, findings));
            else skippedAreas.Add("capability");
            if (settings != null)
                checksRun += Run(findings, "settings",
                    () => AuditSettings(settings, findings));
            else skippedAreas.Add("settings");
            int bundledSkillTexts = -1, unparsedSkillTexts = 0;
            IList<SkillPack> packs = skillPacks;
            if (packs == null)
                packs = LoadBundledPacks(out bundledSkillTexts,
                    out unparsedSkillTexts);
            IList<SkillPack> packsForAudit = packs;
            checksRun += Run(findings, "skill", () =>
                AuditSkills(packsForAudit, findings));
            checksRun += Run(findings, "provider", () => AuditProviderStats(findings));
            checksRun += Run(findings, "performance", () => AuditTimingStats(findings));
            // No-data areas (integration mon2207): ran but
            // had nothing to check; named, never clean pass.
            var checksNoData = new List<string>();
            lock (Gate)
            {
                if (Providers.Count == 0)
                    checksNoData.Add("provider");
                if (Timings.Count == 0)
                    checksNoData.Add("performance_timing");
            }
            if ((stringsFa == null || stringsFa.Count == 0) &&
                (stringsEn == null || stringsEn.Count == 0))
                checksNoData.Add("localization");

            string host = env == null ? Logger.HostName : env.CurrentHost;
            string office = env == null ? Logger.OfficeVersion : env.OfficeVersionRaw;
            foreach (JObject f in findings) f["runId"] = runId;

            int errors = 0, warnings = 0, infos = 0;
            foreach (JObject f in findings)
            {
                string sev = (string)f["severity"];
                if (sev == "error" || sev == "fatal") errors++;
                else if (sev == "warning") warnings++;
                else infos++;
            }
            // Dual-monitor disagreement (mon0407): compare this
            // run against the previous run's findings. auditRunIds
            // alone only proved both runs happened; a finding that
            // appeared/disappeared/changed severity between runs
            // was recorded nowhere, though disagreement itself is
            // a monitor bug (Ali rule). Comparison is honest about
            // scope: no previous run, or different skipped areas,
            // means NOT compared, never "no disagreement".
            JObject previousReport = LastReport;
            string previousSource = "memory";
            if (previousReport == null)
            {
                // mon0507: dual-monitor compared only
                // consecutive in-memory runs; a restart erased
                // the previous monitor, so cross-session
                // disagreement was recorded nowhere. Fall back
                // to the persisted snapshot in the bug document.
                JObject snapshot =
                    BugMonitor.LoadLastAuditSnapshot(
                        CanonicalAuditHost(host));
                if (snapshot != null &&
                    BugMonitor.SafeString(snapshot["runId"]) !=
                        runId)
                {
                    previousReport = new JObject
                    {
                        ["host"] = snapshot["host"] == null
                            ? null : snapshot["host"].DeepClone(),
                        ["runId"] = snapshot["runId"].DeepClone(),
                        ["skippedAreas"] =
                            snapshot["skippedAreas"].DeepClone(),
                        ["findings"] =
                            snapshot["findings"].DeepClone(),
                        ["snapshotTruncated"] =
                            BugMonitor.SafeBool(
                                snapshot["truncated"]),
                        ["aggregates"] =
                            snapshot["aggregates"] == null
                                ? null
                                : snapshot["aggregates"]
                                    .DeepClone()
                    };
                    previousSource = "persisted";
                }
            }
            JObject dualMonitor;
            if (previousReport == null)
                dualMonitor = new JObject
                {
                    ["compared"] = false,
                    ["reason"] = "no_previous_run",
                    ["runId"] = runId,
                    ["disagreementCount"] = 0,
                    ["disagreements"] = new JArray()
                };
            // mon0837: a previous run from another host is not
            // this host's dual monitor: comparing Excel vs
            // Word findings fabricated disagreements.
            else if (!string.IsNullOrEmpty(BugMonitor.SafeString(
                         previousReport["host"])) &&
                     !string.Equals(CanonicalAuditHost(
                             BugMonitor.SafeString(
                                 previousReport["host"])),
                         CanonicalAuditHost(host),
                         StringComparison.OrdinalIgnoreCase))
                dualMonitor = new JObject
                {
                    ["compared"] = false,
                    ["reason"] = "host_changed",
                    ["previousSource"] = previousSource,
                    ["previousHost"] = CanonicalAuditHost(
                        BugMonitor.SafeString(
                            previousReport["host"])),
                    ["previousRunId"] =
                        BugMonitor.SafeString(previousReport["runId"]),
                    ["runId"] = runId,
                    ["disagreementCount"] = 0,
                    ["disagreements"] = new JArray()
                };
            // mon0707: scope check must precede the truncated
            // branches: aggregate-comparing across different
            // skipped-area scopes fabricated disagreements from
            // areas only one run covered.
            else if (!SameSkippedAreas(previousReport, skippedAreas))
                dualMonitor = new JObject
                {
                    ["compared"] = false,
                    ["reason"] = "scope_changed",
                    ["previousSource"] = previousSource,
                    ["previousRunId"] =
                        BugMonitor.SafeString(previousReport["runId"]),
                    ["runId"] = runId,
                    ["disagreementCount"] = 0,
                    ["disagreements"] = new JArray()
                };
            else if (BugMonitor.SafeBool(
                         previousReport["snapshotTruncated"]) &&
                     !(previousReport["aggregates"] is JObject))
                // Legacy truncated snapshot without aggregates:
                // honestly not compared, never "no disagreement".
                dualMonitor = new JObject
                {
                    ["compared"] = false,
                    ["reason"] = "snapshot_truncated",
                    ["previousSource"] = previousSource,
                    ["previousRunId"] =
                        BugMonitor.SafeString(previousReport["runId"]),
                    ["runId"] = runId,
                    ["disagreementCount"] = 0,
                    ["disagreements"] = new JArray()
                };
            else if (BugMonitor.SafeBool(
                         previousReport["snapshotTruncated"]))
            {
                // mon0537: >1000 findings silenced the whole
                // comparison. Aggregates (totals, by-check,
                // by-severity, identity digest) always fit, so a
                // truncated previous run still compares partially
                // and any change is named, never silent.
                dualMonitor = CompareAuditAggregates(
                    BugMonitor.SafeString(previousReport["runId"]),
                    (JObject)previousReport["aggregates"],
                    runId,
                    AuditAggregates(new JArray(findings.ToArray())));
                dualMonitor["previousSource"] = previousSource;
                dualMonitor["reason"] =
                    "snapshot_truncated_aggregate";
            }
            else
            {
                dualMonitor = CompareAuditRuns(
                    BugMonitor.SafeString(previousReport["runId"]),
                    previousReport["findings"] as JArray,
                    runId, new JArray(findings.ToArray()));
                dualMonitor["previousSource"] = previousSource;
            }
            // mon0837: disagreement itself is a monitor bug;
            // overall read "pass" over a dual disagreement
            // whenever findings were clean.
            int dualDisagreements = BugMonitor.SafeInt(
                dualMonitor["disagreementCount"], 0);
            // mon0237d27 (dual facet): unmerged drop
            // counters were invisible to the audit, so a
            // clean audit read pass over journaled loss
            // the document had not merged yet.
            JObject dropSidecar = null;
            try
            {
                dropSidecar = BugMonitor
                    .DropCounterSidecarParticleForAudit();
            }
            catch { }
            int unmergedDrops = dropSidecar == null ? 0
                : BugMonitor.SafeInt(
                    dropSidecar["unmergedDropped"], 0);
            bool sidecarImperfect = dropSidecar != null &&
                (unmergedDrops > 0 ||
                 BugMonitor.SafeBool(
                     dropSidecar["pendingWrite"]) ||
                 BugMonitor.SafeBool(
                     dropSidecar["unreadable"]) ||
                 BugMonitor.SafeInt(
                     dropSidecar["invalidSessions"], 0) > 0 ||
                 // mon0337d27: merged unknown/invalid-token
                 // counters are still monitor imperfections
                 // this build cannot name; unmerged 0 must
                 // not read pass over them.
                 BugMonitor.SafeInt(dropSidecar[
                     "unknownReasonSessions"], 0) > 0 ||
                 BugMonitor.SafeInt(dropSidecar[
                     "invalidReasonSessions"], 0) > 0 ||
                 // mon0307d27: watermarks unknown /
                 // salvaged oversize / future schema are
                 // monitor imperfections, never pass.
                 BugMonitor.SafeBool(
                     dropSidecar["docWatermarksUnknown"]) ||
                 BugMonitor.SafeBool(
                     dropSidecar["oversized"]) ||
                 (BugMonitor.SafeBool(
                      dropSidecar["present"]) &&
                  BugMonitor.SafeInt(
                      dropSidecar["schema"], 0) != 1));
            // mon0407d27: event core-field integrity
            // (seq/ts/duration/malformed) was invisible
            // to the audit; a clean audit read pass over
            // a document whose sequence was broken.
            JObject eventIntegrity = null;
            try
            {
                eventIntegrity = BugMonitor
                    .EventIntegrityParticleForAudit();
            }
            catch { }
            bool integrityImperfect = eventIntegrity !=
                    null &&
                BugMonitor.SafeBool(
                    eventIntegrity["imperfect"]);
            var report = new JObject
            {
                ["kind"] = "omnix-proactive-audit",
                ["host"] = CanonicalAuditHost(host),
                ["runId"] = runId,
                ["startedUtc"] = BugMonitor.FormatUtc(startedUtc),
                ["durationMs"] = (long)((Stopwatch.GetTimestamp() -
                    startedTicks) * 1000.0 / Stopwatch.Frequency),
                ["appVersion"] = "v0.2",
                // Skipped areas mean the audit is incomplete, not
                // passed: "pass" requires every area to have run.
                ["overall"] = errors > 0 ? "fail"
                    : warnings > 0 || dualDisagreements > 0 ||
                      sidecarImperfect ||
                      integrityImperfect ? "warn"
                    : skippedAreas.Count > 0 ||
                      checksNoData.Count > 0
                        ? "incomplete" : "pass",
                ["checksRun"] = checksRun,
                ["checksFailed"] = errors,
                ["checksSkipped"] =
                    new JArray(skippedAreas.ToArray()),
                ["checksSkippedCount"] = skippedAreas.Count,
                ["checksNoData"] =
                    new JArray(checksNoData.ToArray()),
                ["skippedAreas"] = new JArray(skippedAreas.ToArray()),
                ["findingCount"] = findings.Count,
                ["dualMonitor"] = dualMonitor,
                ["dropCounterSidecar"] = dropSidecar ??
                    new JObject(),
                ["eventIntegrity"] = eventIntegrity ??
                    new JObject(),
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
            // Persist first, record whether it landed, then publish
            // LastReport as one whole clone — a reader never sees a
            // report claiming findings that were not recorded, nor a
            // half-updated mix of two runs.
            bool findingsQueued;
            bool persisted = RecordFindings(findings, host, office,
                out findingsQueued);
            report["findingsPersisted"] = persisted;
            // mon0337: queued-for-retry is not persisted.
            report["findingsQueued"] = findingsQueued;
            // mon0507: persist this run's finding identities so
            // the NEXT session's dual monitor has a previous
            // run to compare against. Bounded; truncation is
            // labelled and disables comparison honestly.
            var snapshotFindings = new JArray();
            foreach (JObject f in findings)
            {
                if (snapshotFindings.Count >= 1000) break;
                snapshotFindings.Add(new JObject
                {
                    ["checkId"] =
                        BugMonitor.SafeString(f["checkId"]) ??
                        "unknown",
                    ["category"] =
                        BugMonitor.SafeString(f["category"]) ?? "",
                    ["severity"] =
                        BugMonitor.SafeString(f["severity"]) ??
                        "info",
                    ["identity"] =
                        BugMonitor.AuditFindingIdentity(
                            f["evidence"])
                });
            }
            report["snapshotPersisted"] =
                BugMonitor.PersistAuditSnapshot(new JObject
                {
                    ["host"] = CanonicalAuditHost(host),
                    ["runId"] = runId,
                    ["startedUtc"] =
                        BugMonitor.FormatUtc(startedUtc),
                    ["skippedAreas"] =
                        new JArray(skippedAreas.ToArray()),
                    ["findingCount"] = findings.Count,
                    ["truncated"] =
                        snapshotFindings.Count < findings.Count,
                    ["findings"] = snapshotFindings,
                    ["aggregates"] = AuditAggregates(
                        new JArray(findings.ToArray())),
                    // mon2237d26: disagreement detail lived
                    // only in the in-memory report; after a
                    // restart only the count in one event
                    // survived. Persist the whole dual
                    // compare (bounded list + omitted count)
                    // in the snapshot itself.
                    ["dualMonitor"] =
                        (JObject)dualMonitor.DeepClone(),
                    ["dropCounterSidecar"] = dropSidecar ==
                        null ? new JObject()
                        : (JObject)dropSidecar.DeepClone()
                });
            // mon0137d27: queued-for-retry vs hard-dropped
            // both read snapshotPersisted=false; name the
            // queued truth for THIS run (an older queued
            // run must not claim this one queued).
            report["snapshotQueued"] =
                !BugMonitor.SafeBool(
                    report["snapshotPersisted"]) &&
                BugMonitor.PendingAuditSnapshotRunId == runId;
            // mon1237 (backlog): overall was computed before
            // persistence, so a clean audit whose findings and
            // dual snapshot never landed still read "pass"
            // (and its summary event was info/evictable).
            // The monitor's own persist failure blocks pass.
            bool persistFailed = !persisted ||
                !BugMonitor.SafeBool(report["snapshotPersisted"]);
            if (persistFailed &&
                (string)report["overall"] == "pass")
                report["overall"] = "incomplete";
            report["durationMs"] = (long)((
                Stopwatch.GetTimestamp() - startedTicks) *
                1000.0 / Stopwatch.Frequency);
            // mon2307: warnings-only / incomplete audits
            // persisted as info (evictable, invisible).
            // mon0007d27: the run summary lived only as
            // message text in the bug document (status
            // recorded, duration 0) and never reached the
            // journal, so the journal-fed diagnostic
            // export saw per-finding particles but no run
            // overall/checks/counts/persist truth -- and
            // a zero-finding run was invisible there.
            // Structured particles + journal-only twin,
            // same detail tokens (mon2337d26 precedent).
            string auditDetail =
                "overall=" + (string)report["overall"] +
                ";checksRun=" + checksRun +
                ";checksSkipped=" + skippedAreas.Count +
                ";findingCount=" + findings.Count +
                ";auditErrors=" + errors +
                ";auditWarnings=" + warnings +
                ";auditInfos=" + infos +
                ";dualDisagreements=" + dualDisagreements +
                ";findingsPersisted=" + persisted +
                // mon0107d27: findingsQueued lived only in
                // the in-memory report; journal/export saw
                // findingsPersisted=false with no way to
                // tell queued-for-retry from dropped.
                // Skipped area NAMES likewise (count only).
                ";findingsQueued=" + findingsQueued +
                (skippedAreas.Count > 0
                    ? ";skippedAreas=" + string.Join("+",
                        skippedAreas.ToArray())
                    : "") +
                ";snapshotPersisted=" +
                BugMonitor.SafeBool(
                    report["snapshotPersisted"]) +
                // mon0137d27: snapshot queued vs dropped.
                ";snapshotQueued=" +
                BugMonitor.SafeBool(
                    report["snapshotQueued"]) +
                ";auditRunId=" + runId;
            report["summaryEventRecorded"] =
            BugMonitor.RecordStructured(
                errors > 0 || warnings > 0 ||
                skippedAreas.Count > 0 || dualDisagreements > 0 ||
                persistFailed
                    ? "warning" : "info", "self_check",
                "proactive_audit",
                (string)report["overall"],
                "Proactive audit: runId=" + runId + " checks=" + checksRun +
                " skipped=" + skippedAreas.Count +
                " findings=" + findings.Count +
                " errors=" + errors + " warnings=" + warnings +
                " findingsPersisted=" + persisted +
                " findingsQueued=" + findingsQueued +
                " snapshotPersisted=" +
                BugMonitor.SafeBool(report["snapshotPersisted"]) +
                " snapshotQueued=" +
                BugMonitor.SafeBool(report["snapshotQueued"]) +
                " overall=" + (string)report["overall"],
                auditDetail,
                BugMonitor.SafeLong(report["durationMs"], 0),
                null, host, office, runId, true);
            RuntimeDiagnosticJournal.EventJournalOnly(
                "proactive_audit", null,
                (string)report["overall"],
                BugMonitor.SafeLong(report["durationMs"], 0),
                auditDetail);
            int disagreementCount = dualDisagreements;
            if (disagreementCount > 0)
            {
                // mon2237d26: the persisted event carried
                // only the count; which kinds/facets
                // disagreed was lost on restart. Name them
                // (bounded: kinds tally + facets + omitted).
                var kindTally =
                    new System.Collections.Generic.Dictionary<
                        string, int>();
                var listedDisagreements =
                    dualMonitor["disagreements"] as JArray;
                if (listedDisagreements != null)
                    foreach (JToken d in listedDisagreements)
                    {
                        string kind = BugMonitor.SafeString(
                            d["kind"]) ?? "unknown";
                        int n;
                        kindTally[kind] = kindTally.TryGetValue(
                            kind, out n) ? n + 1 : 1;
                    }
                var kindNames = new System.Collections.Generic
                    .List<string>(kindTally.Keys);
                kindNames.Sort(StringComparer.Ordinal);
                var kindParts = new System.Collections.Generic
                    .List<string>();
                foreach (string kind in kindNames)
                    kindParts.Add(kind + ":" + kindTally[kind]);
                string facets = "";
                var facetArr =
                    dualMonitor["facetsChanged"] as JArray;
                if (facetArr != null && facetArr.Count > 0)
                {
                    var facetNames = new System.Collections
                        .Generic.List<string>();
                    foreach (JToken f in facetArr)
                        facetNames.Add(
                            BugMonitor.SafeString(f) ?? "");
                    facets = ";facetsChanged=" +
                        string.Join("+", facetNames.ToArray());
                }
                BugMonitor.RecordStructured("warning", "self_check",
                    "dual_monitor_disagreement", "disagreement",
                    "Dual monitor disagreement: previousRunId=" +
                    BugMonitor.SafeString(dualMonitor["previousRunId"]) +
                    " runId=" + runId +
                    " disagreements=" + disagreementCount,
                    "disagreements=" + disagreementCount +
                    ";previousRunId=" +
                    BugMonitor.SafeString(dualMonitor["previousRunId"]) +
                    ";disagreementKinds=" +
                    string.Join("+", kindParts.ToArray()) +
                    facets +
                    ";disagreementsOmitted=" +
                    BugMonitor.SafeInt(
                        dualMonitor["disagreementsOmitted"], 0),
                    0, null, host, office, runId, true);
                // mon2337d26: disagreement lived only in the
                // bug document; the journal-fed diagnostic
                // export dropped it wholesale (not even
                // whitelisted). Journal-only particle, same
                // detail tokens, no mirror double-count
                // (mon0237 audit-finding precedent).
                RuntimeDiagnosticJournal.EventJournalOnly(
                    "dual_monitor_disagreement", null,
                    "disagreement", null,
                    "disagreements=" + disagreementCount +
                    ";previousRunId=" +
                    BugMonitor.SafeString(
                        dualMonitor["previousRunId"]) +
                    ";disagreementKinds=" +
                    string.Join("+", kindParts.ToArray()) +
                    facets +
                    ";disagreementsOmitted=" +
                    BugMonitor.SafeInt(
                        dualMonitor["disagreementsOmitted"],
                        0) +
                    ";auditRunId=" + runId);
            }
            lock (Gate) _lastReport = (JObject)report.DeepClone();
            return report;
        }


        private static string CanonicalAuditHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return "";
            string canonical = BugMonitor.CanonicalHost(
                BugMonitor.CleanToken(host, 32));
            return string.IsNullOrEmpty(canonical)
                ? (host ?? "") : canonical;
        }

        private static bool SameSkippedAreas(JObject previousReport,
            List<string> skippedAreas)
        {
            // mon1137: scope identity is a machine token;
            // case/padding/duplicates in a persisted snapshot
            // disabled the dual compare as scope_changed.
            var prev = new HashSet<string>();
            var arr = previousReport["skippedAreas"] as JArray;
            if (arr != null)
                foreach (JToken t in arr)
                {
                    string area = BugMonitor.SafeString(t);
                    if (!string.IsNullOrWhiteSpace(area))
                        prev.Add(BugMonitor.NormalizeFormC(
                            area.Trim()).ToLowerInvariant());
                }
            var current = new HashSet<string>();
            foreach (string area in skippedAreas)
                if (!string.IsNullOrWhiteSpace(area))
                    current.Add(BugMonitor.NormalizeFormC(
                        area.Trim()).ToLowerInvariant());
            return prev.SetEquals(current);
        }

        private static int SeverityRank(string severity)
        {
            switch (severity)
            {
                case "fatal": return 4;
                case "error": return 3;
                case "warning": return 2;
                default: return 1;
            }
        }

        private sealed class FindingGroup
        {
            public string CheckId;
            public string Category;
            public string Identity;
            public string Severity;
            public int Count;
            // mon0807: exact per-severity distribution. The
            // group max alone charged every finding at the
            // worst severity in aggregates and masked
            // distribution flips in the dual compare.
            public readonly Dictionary<string, int> Severities =
                new Dictionary<string, int>();
        }

        private static string SeverityDistribution(
            FindingGroup group)
        {
            var parts = new List<string>();
            foreach (string sev in new[]
                     { "info", "warning", "error", "fatal" })
            {
                int n;
                if (group.Severities.TryGetValue(sev, out n) &&
                    n > 0)
                    parts.Add(sev + ":" + n.ToString(
                        CultureInfo.InvariantCulture));
            }
            return string.Join(",", parts.ToArray());
        }

        private static Dictionary<string, FindingGroup> GroupFindings(
            JArray findings)
        {
            int malformed;
            return GroupFindings(findings, out malformed);
        }

        private static Dictionary<string, FindingGroup> GroupFindings(
            JArray findings, out int malformed)
        {
            malformed = 0;
            var groups = new Dictionary<string, FindingGroup>();
            if (findings == null) return groups;
            foreach (JToken token in findings)
            {
                var f = token as JObject;
                // mon1007: non-object findings vanished from
                // every dual-monitor count; count them apart.
                // mon1237: malformed OBJECTS masqueraded as
                // real findings ({} -> unknown warning,
                // checkId:123 -> "unknown"); a finding without
                // a string checkId/severity is malformed.
                // mon2137d: a persisted finding whose
                // identity is present but blank/non-string
                // collapsed every same-check finding into
                // one group (or silently recomputed from
                // absent evidence); it is malformed data,
                // counted apart like a missing checkId.
                // mon0107d26: an unknown severity
                // masqueraded as "warning" via the
                // NormalizeSeverity fallback, merging
                // garbage with a real warning while the
                // aggregate bySeverity facet kept it
                // apart; and a punctuation-only checkId
                // cleaned to "unknown", merging !!!/???/
                // a real unknown check (the mon2307d
                // category rule, checkId side). Both are
                // malformed data, counted apart. Known
                // severity aliases still fold.
                string rawCheckId =
                    BugMonitor.SafeString(f == null
                        ? null : f["checkId"]);
                string rawSeverity =
                    BugMonitor.SafeString(f == null
                        ? null : f["severity"]);
                bool checkIdHasToken = false;
                if (rawCheckId != null)
                    foreach (char ch in rawCheckId)
                        if (char.IsLetterOrDigit(ch))
                        { checkIdHasToken = true; break; }
                // mon0137d26: bySeverity keys fold
                // punctuation (mon0107d26) but a finding
                // severity "warning!" was malformed, so
                // the two monitors disagreed on one
                // spelling. FoldSeverityKey is the one
                // spelling rule for both; unknown tokens
                // keep their folded name and stay
                // malformed below.
                string severityKey = rawSeverity == null
                    ? "" : FoldSeverityKey(rawSeverity);
                bool severityKnown =
                    severityKey == "info" ||
                    severityKey == "warning" ||
                    severityKey == "error" ||
                    severityKey == "fatal";
                if (f == null || !checkIdHasToken ||
                    !severityKnown ||
                    (f["identity"] != null &&
                     string.IsNullOrWhiteSpace(
                         BugMonitor.SafeString(
                             f["identity"]))))
                { malformed++; continue; }
                // mon0637: raw checkId became a persisted
                // byCheck key / disagreement label verbatim.
                // mon0907: check/category case split one
                // finding into appeared+disappeared.
                string checkId = BugMonitor.CleanToken(
                    BugMonitor.SafeString(f["checkId"]), 80)
                    .ToLowerInvariant();
                // Identity = check + category + stable-evidence
                // hash (volatile measurements excluded, same basis
                // as dedupe): a slow op getting slower is the same
                // finding, not a disagreement.
                // Persisted snapshot findings carry the identity
                // precomputed (evidence itself is not stored).
                string rawCategory =
                    BugMonitor.SafeString(f["category"]);
                // mon2307d: a punctuation-only category
                // cleaned to "unknown" against an empty
                // category, fabricating a disagreement for
                // the same no-category finding. No letter/
                // digit at all means no category.
                bool hasCategory = false;
                if (rawCategory != null)
                    foreach (char ch in rawCategory)
                        if (char.IsLetterOrDigit(ch))
                        { hasCategory = true; break; }
                string category = hasCategory
                    ? BugMonitor.CleanToken(rawCategory, 32)
                        .ToLowerInvariant()
                    : "";
                // mon2307d: a credential-shaped persisted
                // identity was echoed verbatim into
                // disagreement entries (checkId/category
                // were cleaned, identity was not). Redact
                // the segment; ordinary hashes pass through
                // unchanged, and both sides fold alike.
                string identitySegment =
                    LogRedactor.RedactForExport(
                        (BugMonitor.SafeString(f["identity"]) ??
                         BugMonitor.AuditFindingIdentity(
                             f["evidence"])).Trim());
                string identity = checkId + "|" + category +
                    // mon1137: persisted identity hex case
                    // split one finding into appeared +
                    // disappeared.
                    "|" + BugMonitor.NormalizeFormC(
                        identitySegment).ToLowerInvariant();
                string severity = severityKey;
                FindingGroup group;
                if (!groups.TryGetValue(identity, out group))
                {
                    group = new FindingGroup
                    {
                        CheckId = checkId,
                        // mon1237: group identity/category were
                        // discarded, so dual disagreements of
                        // one check were byte-identical entries.
                        Category = category,
                        Identity = identity,
                        Severity = severity,
                        Count = 0
                    };
                    groups[identity] = group;
                }
                // mon0507: group severity was the FIRST
                // finding's; an added error beside a warning
                // read as count_changed, masking escalation.
                else if (SeverityRank(severity) >
                         SeverityRank(group.Severity))
                    group.Severity = severity;
                group.Count++;
                int sevCount;
                group.Severities[severity] =
                    group.Severities.TryGetValue(
                        severity, out sevCount)
                        ? sevCount + 1 : 1;
            }
            return groups;
        }

        /// <summary>Bounded aggregates over ALL findings
        /// (mon0537): totals, per-check and per-severity counts,
        /// and a digest over sorted group identity|severity|count
        /// lines. Fits the persisted snapshot however many
        /// findings the run had; evidence itself never stored.</summary>
        internal static JObject AuditAggregates(JArray findings)
        {
            int malformed;
            var groups = GroupFindings(findings, out malformed);
            var byCheck = new Dictionary<string, int>();
            var bySeverity = new Dictionary<string, int>();
            var lines = new List<string>();
            int total = 0;
            foreach (KeyValuePair<string, FindingGroup> pair
                     in groups)
            {
                total += pair.Value.Count;
                int n;
                byCheck[pair.Value.CheckId] =
                    byCheck.TryGetValue(pair.Value.CheckId, out n)
                        ? n + pair.Value.Count : pair.Value.Count;
                foreach (KeyValuePair<string, int> sev
                         in pair.Value.Severities)
                    bySeverity[sev.Key] =
                        bySeverity.TryGetValue(sev.Key, out n)
                            ? n + sev.Value : sev.Value;
                lines.Add(pair.Key + "|" +
                    SeverityDistribution(pair.Value) +
                    "|" + pair.Value.Count.ToString(
                        CultureInfo.InvariantCulture));
            }
            lines.Sort(StringComparer.Ordinal);
            var checkObj = new JObject();
            var checkKeys = new List<string>(byCheck.Keys);
            checkKeys.Sort(StringComparer.Ordinal);
            int omitted = 0;
            foreach (string key in checkKeys)
            {
                // mon1337: the bucket name depended on which
                // real other_omitted* checks existed (bucket
                // other_omitted vs _2), fabricating/erasing
                // byCheck changes between runs. Escape real
                // bucket-family checks like the streaming
                // summary; the bucket is always other_omitted.
                string outKey = BugMonitor.EscapeOverflowKey(key);
                if (checkObj[outKey] == null &&
                    checkObj.Count >= 256 &&
                    !BugMonitor.IsOverflowFamilyKey(outKey))
                { omitted += byCheck[key]; continue; }
                checkObj[outKey] = BugMonitor.SafeInt(
                    checkObj[outKey], 0) + byCheck[key];
            }
            if (omitted > 0)
                checkObj["other_omitted"] = omitted;
            var sevObj = new JObject();
            foreach (KeyValuePair<string, int> pair in bySeverity)
                sevObj[pair.Key] = pair.Value;
            return new JObject
            {
                ["findingCount"] = total,
                ["malformedFindings"] = malformed,
                ["groupCount"] = groups.Count,
                ["byCheck"] = checkObj,
                // mon1407: v2 = bucket always other_omitted, real
                // bucket-family checks escaped *_real. A persisted
                // aggregate without this used legacy naming and
                // cannot be un-folded exactly.
                ["byCheckVersion"] = 2,
                ["bySeverity"] = sevObj,
                ["digest"] = BugMonitor.Sha256Hex(
                    "omnix-audit-aggregates-v2\n" +
                    string.Join("\n", lines.ToArray())),
                ["digestVersion"] = 2
            };
        }

        // mon1707: one canonical whole-count predicate for
        // every aggregate map. mon1637 fixed the bucket
        // collapse only; the general map still rounded a
        // float 5.4 to 5 (real change compared clean) and
        // called string "5.0" malformed while float 5.0
        // was numeric (identical count fabricated a
        // disagreement). Whole values in any spelling are
        // counts; non-whole / out-of-range are malformed.
        private static bool IsWholeCount(JToken v)
        {
            if (v == null) return false;
            if (v.Type == JTokenType.Integer)
            {
                try { _ = (long)v; return true; }
                catch { return false; }
            }
            double d;
            if (v.Type == JTokenType.Float)
                d = (double)v;
            else if (v.Type == JTokenType.String)
            {
                string text = ((string)v).Trim();
                long parsed;
                if (long.TryParse(text, out parsed))
                    return true;
                if (!double.TryParse(text,
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture, out d))
                    return false;
            }
            else return false;
            return !double.IsNaN(d) &&
                !double.IsInfinity(d) &&
                d == Math.Truncate(d) &&
                d >= -9223372036854775808.0 &&
                d < 9223372036854775808.0;
        }

        private static string NormalizeDigest(string digest)
        {
            return digest == null ? null
                : digest.Trim().ToLowerInvariant();
        }

        // Known severity aliases fold to the canonical
        // token; unknown keys keep their own folded name
        // (NormalizeSeverity would merge garbage into
        // "warning").
        private static string FoldSeverityKey(string key)
        {
            // mon0107d26: "warning!" kept its punctuation
            // and fabricated a facet change (byCheck keys
            // already folded punctuation). Severity keys
            // are machine tokens: letters/digits only.
            // mon0637d26: shared with BugMonitor so the
            // bug doc and dual monitor fold identically.
            string k = BugMonitor.FoldSeverityToken(key);
            switch (k)
            {
                case "warn": return "warning";
                case "err":
                case "severe": return "error";
                case "critical": return "fatal";
                case "debug":
                case "trace":
                case "information":
                case "verbose": return "info";
                default: return k;
            }
        }

        // mon0137d26: version fields went through SafeInt,
        // which rounds 2.4/1.6 to 2 and defaults "bogus"/
        // true to legacy 1, silently making a malformed
        // digestVersion/byCheckVersion comparable or
        // incomparable. State: 0 absent (legacy), 1 whole
        // non-negative version, 2 present but malformed.
        private static int VersionState(JObject agg,
            string field, out long version)
        {
            version = -1;
            if (agg == null || agg[field] == null) return 0;
            if (!IsWholeCount(agg[field])) return 2;
            long whole = BugMonitor.SafeLong(agg[field], -2);
            if (whole < 0) return 2;
            version = whole;
            return 1;
        }

        // Whole-count scalar state: -1 absent, -2 malformed
        // (non-whole or negative), else the value.
        private static long WholeScalarCount(JObject agg,
            string field)
        {
            if (agg == null || agg[field] == null) return -1;
            if (!IsWholeCount(agg[field])) return -2;
            long whole = BugMonitor.SafeLong(agg[field], -2);
            return whole < 0 ? -2 : whole;
        }

        /// <summary>Partial comparison for a truncated previous
        /// snapshot: totals/by-check/by-severity changes are
        /// named per key; an identity-only change (same totals)
        /// still surfaces via the digest. compared=true,
        /// partial=true — never a silent clean.</summary>
        internal static JObject CompareAuditAggregates(
            string previousRunId, JObject previousAggregates,
            string runId, JObject currentAggregates)
        {
            var disagreements = new List<JObject>();
            // mon2337d26: per-map valid-sum delta + malformed
            // key presence, so findingCount suppression can
            // require arithmetic explanation (see below).
            var mapValidDelta =
                new Dictionary<string, long>();
            var mapHasMalformed =
                new Dictionary<string, bool>();
            Func<string, string, JObject, JObject, bool, int>
                compareMap = delegate(string kind, string field,
                    JObject before, JObject after, bool record)
                {
                    int added = 0;
                    // mon1137: aggregate map keys are machine
                    // tokens; case variants in a persisted
                    // aggregate fabricated facet changes.
                    // Fold keys, summing case duplicates.
                    // mon1237: unchecked int fold wrapped
                    // (int.MaxValue+int.MaxValue -> -2, matching
                    // a real -2) and malformed values (true)
                    // folded to a real 0. Fold in long and
                    // name malformed keys apart.
                    var beforeMalformed =
                        new HashSet<string>();
                    var afterMalformed =
                        new HashSet<string>();
                    Func<JObject, HashSet<string>,
                        Dictionary<string, long>>
                        foldMap = delegate(JObject map,
                            HashSet<string> malformedKeys)
                    {
                        var folded =
                            new Dictionary<string, long>();
                        if (map != null)
                            foreach (JProperty prop in
                                     map.Properties())
                            {
                                // mon2137d: fold keys the
                                // way the finding compare
                                // does -- severity aliases
                                // (warn vs warning) and
                                // byCheck punctuation/case
                                // (Design.Contrast! vs
                                // design.contrast) fabricated
                                // facet disagreements.
                                string foldedKey = field ==
                                        "bySeverity"
                                    ? FoldSeverityKey(
                                          prop.Name)
                                    : field == "byCheck"
                                        ? BugMonitor.CleanToken(
                                              prop.Name, 80)
                                              .ToLowerInvariant()
                                        : BugMonitor.NormalizeFormC(
                                              prop.Name.Trim())
                                              .ToLowerInvariant();
                                JToken v = prop.Value;
                                bool numeric = IsWholeCount(v);
                                long add = numeric
                                    ? BugMonitor.SafeLong(v, 0)
                                    : 0;
                                // mon2107d: a negative count is
                                // malformed, not a value (the
                                // scalar rule); -5 vs -7
                                // fabricated a disagreement
                                // and -5 vs -5 compared clean.
                                if (!numeric || add < 0)
                                {
                                    malformedKeys.Add(foldedKey);
                                    continue;
                                }
                                long existing;
                                folded[foldedKey] =
                                    folded.TryGetValue(
                                        foldedKey, out existing)
                                        ? (add > 0 && existing >
                                               long.MaxValue - add
                                           ? long.MaxValue
                                           : add < 0 && existing <
                                               long.MinValue - add
                                           ? long.MinValue
                                           : existing + add)
                                        : add;
                            }
                        return folded;
                    };
                    var beforeFolded = foldMap(before,
                        beforeMalformed);
                    var afterFolded = foldMap(after,
                        afterMalformed);
                    long beforeSum = 0, afterSum = 0;
                    foreach (long v in beforeFolded.Values)
                        beforeSum = v > 0 &&
                            beforeSum > long.MaxValue - v
                            ? long.MaxValue : beforeSum + v;
                    foreach (long v in afterFolded.Values)
                        afterSum = v > 0 &&
                            afterSum > long.MaxValue - v
                            ? long.MaxValue : afterSum + v;
                    mapValidDelta[field] =
                        afterSum - beforeSum;
                    // mon0107d27: an UNCHANGED malformed
                    // key barred arithmetic explanation,
                    // double-counting a total the valid
                    // delta exactly explained. Only a
                    // malformed-presence CHANGE (unknown
                    // delta) bars it.
                    mapHasMalformed[field] =
                        !beforeMalformed.SetEquals(
                            afterMalformed);
                    var keys = new HashSet<string>(
                        beforeFolded.Keys);
                    keys.UnionWith(afterFolded.Keys);
                    keys.UnionWith(beforeMalformed);
                    keys.UnionWith(afterMalformed);
                    var sorted = new List<string>(keys);
                    sorted.Sort(StringComparer.Ordinal);
                    foreach (string key in sorted)
                    {
                        long prevCount, curCount;
                        if (!beforeFolded.TryGetValue(
                                key, out prevCount))
                            prevCount = 0;
                        if (!afterFolded.TryGetValue(
                                key, out curCount))
                            curCount = 0;
                        if (prevCount != curCount ||
                            beforeMalformed.Contains(key) !=
                                afterMalformed.Contains(key))
                        {
                            added++;
                            if (record)
                            disagreements.Add(new JObject
                            {
                                ["checkId"] = field == "byCheck"
                                    ? key : field + ":" + key,
                                ["kind"] = kind,
                                ["previousCount"] = prevCount,
                                ["currentCount"] = curCount
                            });
                        }
                    }
                    return added;
                };
            // mon0837: byCheck/bySeverity/digest/groupCount are
            // facets of the same underlying change; counting
            // every facet turned one appeared finding into
            // four disagreements. Name the primary facet only:
            // byCheck, else bySeverity, else digest/groupCount
            // (identity-only changes the maps cannot see).
            // mon1407: legacy byCheck naming (unescaped real
            // other_omitted, bucket other_omitted_2...) vs v2
            // fabricated disagreements for identical findings.
            // mon1437: skipping the whole facet for that one
            // transitional compare hid real non-bucket check
            // changes. mon1507: stripping the bucket family
            // hid real changes in its total; the total is
            // invariant under the renaming, so collapse the
            // family to its total (plus a malformed count)
            // and compare that. mon1607: the sorted value
            // multiset is invariant too and catches
            // redistribution preserving the total; only a
            // pure swap inside the family stays unknowable
            // from a legacy map.
            // mon0637d26 (dual): a wrong-typed byCheck/
            // bySeverity map read as an empty map --
            // malformed masked, or fabricated per-check
            // changes, while byCheckCompared claimed
            // true. State: 0 absent, 1 object, 2 present
            // but not an object (digest/scalar rule).
            Func<JObject, string, int> mapState =
                delegate(JObject agg, string field)
                {
                    if (agg == null || agg[field] == null)
                        return 0;
                    return agg[field] is JObject ? 1 : 2;
                };
            int prevByCheckState = mapState(
                previousAggregates, "byCheck");
            int curByCheckState = mapState(
                currentAggregates, "byCheck");
            int prevBySeverityState = mapState(
                previousAggregates, "bySeverity");
            int curBySeverityState = mapState(
                currentAggregates, "bySeverity");
            bool byCheckMapMalformed =
                prevByCheckState == 2 ||
                curByCheckState == 2;
            bool bySeverityMapMalformed =
                prevBySeverityState == 2 ||
                curBySeverityState == 2;
            // mon0107d27: absent byCheck folded to an
            // empty map and claimed compared, fabricating
            // per-check facets from legacy absence (the
            // digest/scalar rule: absent is incomparable).
            bool byCheckComparable =
                prevByCheckState == 1 &&
                curByCheckState == 1;
            long prevByCheckVersion, curByCheckVersion;
            int prevByCheckVersionState = VersionState(
                previousAggregates, "byCheckVersion",
                out prevByCheckVersion);
            int curByCheckVersionState = VersionState(
                currentAggregates, "byCheckVersion",
                out curByCheckVersion);
            bool byCheckVersionMalformedChanged =
                (prevByCheckVersionState == 2) !=
                    (curByCheckVersionState == 2);
            bool bucketCollapsed = false;
            // mon0007d27/mon0107d27: the family is
            // compared as one facet with true totals, so
            // findingCount suppression is arithmetic
            // (a +1 family change never explains +95)
            // and one family change is one disagreement.
            long prevFamilyTotal = 0, curFamilyTotal = 0;
            int prevFamilyMalformed = 0,
                curFamilyMalformed = 0;
            var prevFamilyValues = new List<long>();
            var curFamilyValues = new List<long>();
            int prevByCheckRawCount = -1,
                curByCheckRawCount = -1;
            JObject prevByCheck = previousAggregates == null
                ? null : previousAggregates["byCheck"] as JObject;
            JObject curByCheck = currentAggregates == null
                ? null : currentAggregates["byCheck"] as JObject;
            // mon0107d27: map-changed counts read the
            // collapsed map (synthetic keys), not the map.
            prevByCheckRawCount = prevByCheck == null
                ? -1 : prevByCheck.Count;
            curByCheckRawCount = curByCheck == null
                ? -1 : curByCheck.Count;
            // Collapse the bucket family whenever either
            // side is not a known v2+ naming (legacy,
            // absent or malformed): the family total/
            // multiset is invariant under the renaming.
            // mon0107d27: family is only the bucket /
            // numeric-variant / _real-escaped spellings;
            // other_omitted_foo is a distinguishable real
            // check in both namings and collapsing it hid
            // foo->bar swaps. Collapse only when both
            // maps are objects (absent/malformed is named
            // by the map-state entries, not family facets).
            Func<string, bool> isBucketFamilyKey =
                delegate(string k)
                {
                    if (!k.StartsWith("other_omitted",
                            StringComparison.Ordinal))
                        return false;
                    string rest = k.Substring(13);
                    if (rest.StartsWith("_",
                            StringComparison.Ordinal))
                    {
                        int i = 1;
                        while (i < rest.Length &&
                               char.IsDigit(rest[i])) i++;
                        if (i > 1) rest = rest.Substring(i);
                    }
                    while (rest.StartsWith("_real",
                            StringComparison.Ordinal))
                        rest = rest.Substring(5);
                    return rest.Length == 0;
                };
            if (previousAggregates != null &&
                currentAggregates != null &&
                prevByCheckState == 1 &&
                curByCheckState == 1 &&
                (prevByCheckVersionState != 1 ||
                 prevByCheckVersion < 2 ||
                 curByCheckVersionState != 1 ||
                 curByCheckVersion < 2))
            {
                Func<JObject, bool> hasBucketFamily =
                    delegate(JObject map)
                    {
                        if (map == null) return false;
                        foreach (JProperty prop in map.Properties())
                        {
                            string k = prop.Name.Trim()
                                .ToLowerInvariant();
                            if (isBucketFamilyKey(k))
                                return true;
                        }
                        return false;
                    };
                if (hasBucketFamily(prevByCheck) ||
                    hasBucketFamily(curByCheck))
                {
                    // mon0107d27: strip the family and
                    // compare it as ONE named facet below.
                    // Synthetic total+vN keys multi-counted
                    // one presence/value change under names
                    // in neither aggregate. The sorted
                    // nonzero value multiset (mon1607) and
                    // malformed count are the comparison;
                    // totals are the reported counts. Zero
                    // entries are absent in one naming,
                    // present in the other: skip them.
                    Func<JObject, List<long>, int[], long[],
                            JObject> stripBucket = delegate(JObject map,
                            List<long> values,
                            int[] malformed, long[] total)
                        {
                            var kept = new JObject();
                            foreach (JProperty prop in
                                     map.Properties())
                            {
                                string k = prop.Name.Trim()
                                    .ToLowerInvariant();
                                if (!isBucketFamilyKey(k))
                                {
                                    kept[prop.Name] =
                                        prop.Value.DeepClone();
                                    continue;
                                }
                                JToken v = prop.Value;
                                bool numeric = IsWholeCount(v);
                                long add = numeric
                                    ? BugMonitor.SafeLong(v, 0)
                                    : 0;
                                if (!numeric || add < 0)
                                {
                                    malformed[0]++;
                                    continue;
                                }
                                if (add != 0) values.Add(add);
                                total[0] = add > 0 &&
                                    total[0] >
                                        long.MaxValue - add
                                    ? long.MaxValue
                                    : total[0] + add;
                            }
                            values.Sort();
                            return kept;
                        };
                    var prevMalformedBox = new int[1];
                    var curMalformedBox = new int[1];
                    var prevTotalBox = new long[1];
                    var curTotalBox = new long[1];
                    prevByCheck = stripBucket(prevByCheck,
                        prevFamilyValues, prevMalformedBox,
                        prevTotalBox);
                    curByCheck = stripBucket(curByCheck,
                        curFamilyValues, curMalformedBox,
                        curTotalBox);
                    prevFamilyMalformed = prevMalformedBox[0];
                    curFamilyMalformed = curMalformedBox[0];
                    prevFamilyTotal = prevTotalBox[0];
                    curFamilyTotal = curTotalBox[0];
                    bucketCollapsed = true;
                }
            }
            // Malformed map contents are never compared
            // (that fabricated per-check changes); the
            // malformed-vs-not change itself is named.
            int checkFacets = !byCheckComparable ? 0
                : compareMap(
                    "aggregate_check_changed", "byCheck",
                    prevByCheck, curByCheck, true);
            if (bucketCollapsed && byCheckComparable)
            {
                // Family delta joins the map delta (the
                // stripped compare saw non-family only);
                // a malformed-count CHANGE bars arithmetic
                // explanation, an unchanged one does not.
                mapValidDelta["byCheck"] =
                    mapValidDelta["byCheck"] +
                    (curFamilyTotal - prevFamilyTotal);
                if (prevFamilyMalformed !=
                        curFamilyMalformed)
                    mapHasMalformed["byCheck"] = true;
                bool familyChanged =
                    prevFamilyMalformed !=
                        curFamilyMalformed ||
                    prevFamilyValues.Count !=
                        curFamilyValues.Count;
                if (!familyChanged)
                    for (int i = 0;
                         i < prevFamilyValues.Count; i++)
                        if (prevFamilyValues[i] !=
                                curFamilyValues[i])
                        { familyChanged = true; break; }
                if (familyChanged)
                {
                    checkFacets++;
                    disagreements.Add(new JObject
                    {
                        ["checkId"] =
                            "other_omitted_family",
                        ["kind"] =
                            "aggregate_check_changed",
                        ["previousCount"] =
                            prevFamilyTotal,
                        ["currentCount"] = curFamilyTotal
                    });
                }
            }
            if ((prevByCheckState == 2) !=
                (curByCheckState == 2))
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] =
                        "aggregate_bycheck_map_changed",
                    ["previousCount"] =
                        prevByCheckState == 2 ? -2
                        : prevByCheckRawCount,
                    ["currentCount"] =
                        curByCheckState == 2 ? -2
                        : curByCheckRawCount
                });
            // mon0137d26: malformed byCheckVersion against
            // a valid/absent one is data quality, named
            // like the malformed digest (mon0107d26);
            // malformed against malformed is not.
            if (byCheckVersionMalformedChanged)
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] =
                        "aggregate_bycheck_version_changed",
                    ["previousCount"] =
                        prevByCheckVersionState == 2 ? -2
                        : prevByCheckVersion,
                    ["currentCount"] =
                        curByCheckVersionState == 2 ? -2
                        : curByCheckVersion
                });
            // mon0937: facet suppression dropped the severity
            // facet entirely when byCheck also changed, hiding
            // an independent severity flip. Count it always,
            // record it as a disagreement only when primary,
            // and name every changed facet in facetsChanged.
            int severityFacetChanges =
                prevBySeverityState != 1 ||
                curBySeverityState != 1 ? 0
                : compareMap(
                    "aggregate_severity_changed",
                    "bySeverity",
                    previousAggregates == null ? null
                        : previousAggregates["bySeverity"]
                            as JObject,
                    currentAggregates == null ? null
                        : currentAggregates["bySeverity"]
                            as JObject,
                    checkFacets == 0);
            if ((prevBySeverityState == 2) !=
                (curBySeverityState == 2))
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] =
                        "aggregate_byseverity_map_changed",
                    ["previousCount"] =
                        prevBySeverityState == 2 ? -2
                        : previousAggregates == null ||
                          !(previousAggregates["bySeverity"]
                              is JObject) ? -1
                        : ((JObject)previousAggregates
                              ["bySeverity"]).Count,
                    ["currentCount"] =
                        curBySeverityState == 2 ? -2
                        : currentAggregates == null ||
                          !(currentAggregates["bySeverity"]
                              is JObject) ? -1
                        : ((JObject)currentAggregates
                              ["bySeverity"]).Count
                });
            int severityFacets = checkFacets > 0 ? 0
                : severityFacetChanges;
            // mon2137d: digest hex case/padding in a
            // persisted aggregate fabricated a digest
            // disagreement (identity hex case was folded
            // in mon1137, the aggregate digest was not).
            string prevDigest = previousAggregates == null ? null
                : NormalizeDigest(BugMonitor.SafeString(
                    previousAggregates["digest"]));
            string curDigest = currentAggregates == null ? null
                : NormalizeDigest(BugMonitor.SafeString(
                    currentAggregates["digest"]));
            // mon0637: a legacy previous aggregate without a
            // digest fabricated a digest disagreement against
            // every current run. Compare only when both exist.
            // mon0807: v2 digest lines carry the severity
            // distribution; a persisted v1 digest (no
            // digestVersion) is a different basis, comparing
            // it would fabricate one disagreement.
            long prevDigestVersionValue,
                curDigestVersionValue;
            int prevDigestVersionState = VersionState(
                previousAggregates, "digestVersion",
                out prevDigestVersionValue);
            int curDigestVersionState = VersionState(
                currentAggregates, "digestVersion",
                out curDigestVersionValue);
            long prevDigestVersion =
                prevDigestVersionState == 1
                    ? prevDigestVersionValue : 1;
            long curDigestVersion =
                curDigestVersionState == 1
                    ? curDigestVersionValue : 1;
            bool digestVersionMalformedChanged =
                (prevDigestVersionState == 2) !=
                    (curDigestVersionState == 2);
            bool digestComparable = prevDigest != null &&
                curDigest != null &&
                prevDigestVersionState != 2 &&
                curDigestVersionState != 2 &&
                prevDigestVersion == curDigestVersion;
            // mon0107d26: a present but non-string/blank
            // digest read as legacy-absent (SafeString
            // null) and silently disabled the facet,
            // while a blank string disagreed. Malformed
            // against valid/absent is a disagreement;
            // malformed against malformed is not (map
            // rule); absent against valid stays legacy.
            Func<JObject, int> digestState =
                delegate(JObject agg)
                {
                    if (agg == null ||
                        agg["digest"] == null) return 0;
                    string text = BugMonitor.SafeString(
                        agg["digest"]);
                    return agg["digest"].Type ==
                               JTokenType.String &&
                           !string.IsNullOrWhiteSpace(text)
                        ? 1 : 2;
                };
            int prevDigestState =
                digestState(previousAggregates);
            int curDigestState =
                digestState(currentAggregates);
            bool digestMalformedChanged =
                (prevDigestState == 2) !=
                    (curDigestState == 2) ||
                digestVersionMalformedChanged;
            if (digestMalformedChanged ||
                (checkFacets == 0 && severityFacets == 0 &&
                 digestComparable && prevDigest != curDigest))
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] = "aggregate_digest_changed",
                    // mon2237d26: SafeInt rounded a
                    // malformed 2.6 findingCount to a real
                    // 3 in this entry (whole-scalar rule:
                    // absent -1, malformed -2).
                    ["previousCount"] = WholeScalarCount(
                        previousAggregates, "findingCount"),
                    ["currentCount"] = WholeScalarCount(
                        currentAggregates, "findingCount")
                });
            // mon1407: legacy aggregate without groupCount
            // defaulted to 0, fabricating a disagreement
            // (malformedFindings already had the -1 sentinel).
            // mon1737d: scalars still went through SafeInt
            // after mon1707 fixed the maps, so groupCount
            // 4.4 rounded to 4 (clean) and true/"4.4" fell
            // to the sentinel (not compared, silently
            // clean). Whole-count scalars only; a malformed
            // scalar against a whole one is a disagreement,
            // malformed against malformed is not (map rule).
            Func<JObject, string, long> wholeScalar =
                delegate(JObject agg, string field)
                {
                    if (agg == null || agg[field] == null)
                        return -1;
                    if (!IsWholeCount(agg[field])) return -2;
                    long whole = BugMonitor.SafeLong(
                        agg[field], -2);
                    // A negative count is malformed, not a
                    // value (and -1 is the absent sentinel).
                    return whole < 0 ? -2 : whole;
                };
            long prevGroups = wholeScalar(
                previousAggregates, "groupCount");
            long curGroups = wholeScalar(
                currentAggregates, "groupCount");
            bool groupsComparable = prevGroups != -1 &&
                curGroups != -1;
            bool groupsChanged = groupsComparable &&
                ((prevGroups == -2) != (curGroups == -2) ||
                 (prevGroups >= 0 && curGroups >= 0 &&
                  prevGroups != curGroups));
            // mon0107d26: a malformed groupCount scalar
            // is data quality independent of byCheck
            // (like malformedFindings, mon2307d); only a
            // whole-vs-whole delta is a suppressible
            // facet of the byCheck change.
            bool groupsMalformedChanged = groupsComparable &&
                ((prevGroups == -2) != (curGroups == -2));
            if (groupsMalformedChanged ||
                (checkFacets == 0 && severityFacets == 0 &&
                 groupsChanged))
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] = "aggregate_group_count_changed",
                    ["previousCount"] = prevGroups,
                    ["currentCount"] = curGroups
                });
            long prevMalformedAgg = wholeScalar(
                previousAggregates, "malformedFindings");
            long curMalformedAgg = wholeScalar(
                currentAggregates, "malformedFindings");
            bool malformedChanged = prevMalformedAgg != -1 &&
                curMalformedAgg != -1 &&
                ((prevMalformedAgg == -2) !=
                     (curMalformedAgg == -2) ||
                 (prevMalformedAgg >= 0 &&
                  curMalformedAgg >= 0 &&
                  prevMalformedAgg != curMalformedAgg));
            // mon2307d: malformed-count change was
            // suppressed whenever another disagreement
            // existed (facetsChanged named it, the count/
            // entry dropped it). Malformed data quality is
            // independent of byCheck, not a facet of it.
            if (malformedChanged)
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] = "malformed_findings_changed",
                    ["previousCount"] = prevMalformedAgg,
                    ["currentCount"] = curMalformedAgg
                });
            // mon2137d: findingCount was only reported,
            // never compared: identical maps/digest with a
            // different total (inconsistent persisted
            // aggregate) compared clean. Whole-count
            // scalar rule like groupCount/malformed.
            long prevFindingCount = wholeScalar(
                previousAggregates, "findingCount");
            long curFindingCount = wholeScalar(
                currentAggregates, "findingCount");
            bool findingCountChanged =
                prevFindingCount != -1 &&
                curFindingCount != -1 &&
                ((prevFindingCount == -2) !=
                     (curFindingCount == -2) ||
                 (prevFindingCount >= 0 &&
                  curFindingCount >= 0 &&
                  prevFindingCount != curFindingCount));
            // mon0107d26 (backlog): malformed-always
            // (mon2307d) suppressed the reciprocal
            // findingCount change -- malformed findings
            // are excluded from the total, so a malformed
            // entry cannot explain a total change. A
            // malformed findingCount scalar likewise
            // always counts. A whole delta explained by
            // byCheck/severity/digest/group facets stays
            // one facet (no double count).
            bool findingCountMalformedChanged =
                prevFindingCount != -1 &&
                curFindingCount != -1 &&
                ((prevFindingCount == -2) !=
                     (curFindingCount == -2));
            // mon2237d26: onlyMalformedEntry treated every
            // other data-quality entry (malformed version/
            // map/digest/group) as explaining the total,
            // suppressing a real findingCount delta beside
            // them. Only a byCheck/bySeverity distribution
            // change explains a total change.
            // mon2337d26: ANY facet change explained the
            // total -- a malformed-key facet (malformed->0,
            // valid delta 0) or a +1 check change beside a
            // +95 total suppressed the findingCount entry.
            // A map explains the total only when it has no
            // malformed keys and its valid-sum delta equals
            // the findingCount delta. mon0007d27: the
            // bucket-collapsed sum double-counts the
            // family, so correct it by the family delta
            // instead of keeping facet-presence; malformed
            // family entries bar explanation too.
            long findingDelta =
                curFindingCount - prevFindingCount;
            Func<string, int, bool> mapExplains =
                delegate(string field, int facets)
                {
                    long delta;
                    bool malformed;
                    if (!(facets > 0 &&
                        mapValidDelta.TryGetValue(field,
                            out delta) &&
                        !(mapHasMalformed.TryGetValue(field,
                            out malformed) && malformed)))
                        return false;
                    // mon0107d27: byCheck delta already
                    // includes the family delta exactly;
                    // malformed-presence change (above)
                    // is the only bar.
                    return delta == findingDelta;
                };
            bool totalExplained =
                mapExplains("byCheck", checkFacets) ||
                mapExplains("bySeverity",
                    severityFacetChanges);
            if (findingCountChanged &&
                (findingCountMalformedChanged ||
                 !totalExplained))
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] =
                        "aggregate_finding_count_changed",
                    ["previousCount"] = prevFindingCount,
                    ["currentCount"] = curFindingCount
                });
            var facetsChanged = new JArray();
            if (findingCountChanged)
                facetsChanged.Add("findingCount");
            if (malformedChanged)
                facetsChanged.Add("malformedFindings");
            if (checkFacets > 0 ||
                (prevByCheckState == 2) !=
                    (curByCheckState == 2))
                facetsChanged.Add("byCheck");
            if (byCheckVersionMalformedChanged)
                facetsChanged.Add("byCheckVersion");
            if (severityFacetChanges > 0 ||
                (prevBySeverityState == 2) !=
                    (curBySeverityState == 2))
                facetsChanged.Add("bySeverity");
            if (digestMalformedChanged ||
                (digestComparable && prevDigest != curDigest))
                facetsChanged.Add("digest");
            // mon2237d26: a malformed digestVersion was
            // folded into "digest" only, unlike
            // byCheckVersion which is named apart.
            if (digestVersionMalformedChanged)
                facetsChanged.Add("digestVersion");
            if (groupsChanged)
                facetsChanged.Add("groupCount");
            var listed = new JArray();
            for (int i = 0; i < disagreements.Count && i < 100; i++)
                listed.Add(disagreements[i]);
            return new JObject
            {
                ["compared"] = true,
                ["partial"] = true,
                ["facetsChanged"] = facetsChanged,
                ["digestCompared"] = digestComparable,
                ["byCheckCompared"] = byCheckComparable,
                ["bySeverityCompared"] =
                    prevBySeverityState == 1 &&
                    curBySeverityState == 1,
                ["previousRunId"] = previousRunId,
                ["runId"] = runId,
                ["previousFindings"] = prevFindingCount >= 0
                    ? prevFindingCount : 0,
                ["currentFindings"] = curFindingCount >= 0
                    ? curFindingCount : 0,
                ["disagreementCount"] = disagreements.Count,
                ["disagreements"] = listed,
                ["disagreementsOmitted"] =
                    Math.Max(0, disagreements.Count - listed.Count)
            };
        }

        /// <summary>Compare two audit runs finding-by-finding.
        /// Appeared / disappeared / severity_changed /
        /// count_changed are disagreements; identical identity
        /// with only volatile evidence movement is not.</summary>
        internal static JObject CompareAuditRuns(string previousRunId,
            JArray previousFindings, string runId,
            JArray currentFindings)
        {
            int prevMalformed, curMalformed;
            var prev = GroupFindings(previousFindings,
                out prevMalformed);
            var cur = GroupFindings(currentFindings,
                out curMalformed);
            var disagreements = new List<JObject>();
            foreach (KeyValuePair<string, FindingGroup> pair in cur)
            {
                FindingGroup before;
                if (!prev.TryGetValue(pair.Key, out before))
                    disagreements.Add(new JObject
                    {
                        ["checkId"] = pair.Value.CheckId,
                        ["category"] = pair.Value.Category,
                        ["identity"] = pair.Value.Identity,
                        ["kind"] = "appeared",
                        ["previousSeverity"] = null,
                        ["currentSeverity"] = pair.Value.Severity,
                        ["previousCount"] = 0,
                        ["currentCount"] = pair.Value.Count,
                        // mon2237d26: same schema as the
                        // changed entries; consumers reading
                        // countChanged/distributions got
                        // absent here.
                        ["countChanged"] = true,
                        ["severityDistributionChanged"] = true,
                        ["previousSeverityDistribution"] = "",
                        ["currentSeverityDistribution"] =
                            SeverityDistribution(pair.Value)
                    });
                else if (before.Severity != pair.Value.Severity)
                    // mon0937: severity_changed masked a
                    // simultaneous count/distribution change;
                    // name the masked facets on the entry.
                    disagreements.Add(new JObject
                    {
                        ["checkId"] = pair.Value.CheckId,
                        ["category"] = pair.Value.Category,
                        ["identity"] = pair.Value.Identity,
                        ["kind"] = "severity_changed",
                        ["previousSeverity"] = before.Severity,
                        ["currentSeverity"] = pair.Value.Severity,
                        ["previousCount"] = before.Count,
                        ["currentCount"] = pair.Value.Count,
                        ["countChanged"] =
                            before.Count != pair.Value.Count,
                        ["severityDistributionChanged"] =
                            SeverityDistribution(before) !=
                            SeverityDistribution(pair.Value),
                        ["previousSeverityDistribution"] =
                            SeverityDistribution(before),
                        ["currentSeverityDistribution"] =
                            SeverityDistribution(pair.Value)
                    });
                else if (before.Count == pair.Value.Count &&
                         SeverityDistribution(before) !=
                         SeverityDistribution(pair.Value))
                    // mon0807: same max + same count hid a
                    // warning->error distribution flip.
                    // mon2137d: this kind alone carried no
                    // category/identity, so distinct groups
                    // of one check were indistinguishable
                    // and sorted arbitrarily.
                    disagreements.Add(new JObject
                    {
                        ["checkId"] = pair.Value.CheckId,
                        ["category"] = pair.Value.Category,
                        ["identity"] = pair.Value.Identity,
                        ["kind"] =
                            "severity_distribution_changed",
                        ["previousSeverity"] = before.Severity,
                        ["currentSeverity"] = pair.Value.Severity,
                        ["previousCount"] = before.Count,
                        ["currentCount"] = pair.Value.Count,
                        ["countChanged"] = false,
                        ["severityDistributionChanged"] = true,
                        ["previousSeverityDistribution"] =
                            SeverityDistribution(before),
                        ["currentSeverityDistribution"] =
                            SeverityDistribution(pair.Value)
                    });
                else if (before.Count != pair.Value.Count)
                    // mon0937: count_changed masked a
                    // simultaneous distribution flip (the
                    // distribution branch required equal counts).
                    disagreements.Add(new JObject
                    {
                        ["checkId"] = pair.Value.CheckId,
                        ["category"] = pair.Value.Category,
                        ["identity"] = pair.Value.Identity,
                        ["kind"] = "count_changed",
                        ["previousSeverity"] = before.Severity,
                        ["currentSeverity"] = pair.Value.Severity,
                        ["previousCount"] = before.Count,
                        ["currentCount"] = pair.Value.Count,
                        ["countChanged"] = true,
                        ["severityDistributionChanged"] =
                            SeverityDistribution(before) !=
                            SeverityDistribution(pair.Value),
                        ["previousSeverityDistribution"] =
                            SeverityDistribution(before),
                        ["currentSeverityDistribution"] =
                            SeverityDistribution(pair.Value)
                    });
            }
            // mon1007: a malformed-count change is itself a
            // dual-monitor disagreement, never silent.
            if (prevMalformed != curMalformed)
                disagreements.Add(new JObject
                {
                    ["checkId"] = "aggregate",
                    ["kind"] = "malformed_findings_changed",
                    ["previousCount"] = prevMalformed,
                    ["currentCount"] = curMalformed
                });
            foreach (KeyValuePair<string, FindingGroup> pair in prev)
                if (!cur.ContainsKey(pair.Key))
                    disagreements.Add(new JObject
                    {
                        ["checkId"] = pair.Value.CheckId,
                        ["category"] = pair.Value.Category,
                        ["identity"] = pair.Value.Identity,
                        ["kind"] = "disappeared",
                        ["previousSeverity"] = pair.Value.Severity,
                        ["currentSeverity"] = null,
                        ["previousCount"] = pair.Value.Count,
                        ["currentCount"] = 0,
                        ["countChanged"] = true,
                        ["severityDistributionChanged"] = true,
                        ["previousSeverityDistribution"] =
                            SeverityDistribution(pair.Value),
                        ["currentSeverityDistribution"] = ""
                    });
            disagreements.Sort(delegate(JObject a, JObject b)
            {
                int byCheck = string.CompareOrdinal(
                    BugMonitor.SafeString(a["checkId"]),
                    BugMonitor.SafeString(b["checkId"]));
                if (byCheck != 0) return byCheck;
                int byKind = string.CompareOrdinal(
                    BugMonitor.SafeString(a["kind"]),
                    BugMonitor.SafeString(b["kind"]));
                // mon1237: same check+kind groups tied, so
                // which 100 were listed was arbitrary.
                return byKind != 0 ? byKind
                    : string.CompareOrdinal(
                        BugMonitor.SafeString(a["identity"]),
                        BugMonitor.SafeString(b["identity"]));
            });
            var listed = new JArray();
            for (int i = 0; i < disagreements.Count && i < 100; i++)
                listed.Add(disagreements[i]);
            return new JObject
            {
                ["compared"] = true,
                ["previousRunId"] = previousRunId,
                ["runId"] = runId,
                ["previousFindings"] = previousFindings == null
                    ? 0 : previousFindings.Count,
                ["currentFindings"] = currentFindings == null
                    ? 0 : currentFindings.Count,
                ["previousMalformedFindings"] = prevMalformed,
                ["currentMalformedFindings"] = curMalformed,
                ["disagreementCount"] = disagreements.Count,
                ["disagreements"] = listed,
                ["disagreementsOmitted"] =
                    Math.Max(0, disagreements.Count - listed.Count)
            };
        }

        private static int Run(List<JObject> findings, string area, Action check)
        {
            try { check(); }
            catch (Exception ex)
            {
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
            double l1, l2;
            // An unparseable colour is a design defect, not black:
            // reading it as luminance 0 scored a typo'd foreground
            // on white as a perfect 21:1 pass.
            if (!TryLuminance(fgHex, out l1) ||
                !TryLuminance(bgHex, out l2)) return 0;
            if (l1 < l2) { double t = l1; l1 = l2; l2 = t; }
            return (l1 + 0.05) / (l2 + 0.05);
        }

        private static bool TryLuminance(string hex, out double luminance)
        {
            int r, g, b;
            luminance = 0;
            if (!TryParseHex(hex, out r, out g, out b)) return false;
            luminance = 0.2126 * Linear(r) + 0.7152 * Linear(g) +
                0.0722 * Linear(b);
            return true;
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
                h = new string(new[] { h[0], h[0], h[1], h[1],
                    h[2], h[2] });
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
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, BugMonitor.FileName + ".corrupt-*"))
                        corrupt++;
                if (corrupt > 0)
                    Add(findings, "warning", "disk", "disk.corrupt_bug_file_recovered",
                        "فایل باگ قبلی خراب بوده و کنار گذاشته شده است.",
                        "A previous bug file was corrupt and was set aside.",
                        Evidence("corruptBackups", corrupt),
                        "اگر تکرار شد، دیسک و آنتی‌ویروس را بررسی کنید.",
                        "If it repeats, check disk and antivirus.");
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
                                "largestMb",
                                largest / (1024 * 1024),
                                "capMb",
                                LogRedactor.MaxLogBytes /
                                    (1024 * 1024),
                                "rotationFailures",
                                LogFileWriter
                                    .RotationFailureCount),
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
            AuditVersion(
                Assembly.GetExecutingAssembly().GetName().Version,
                findings);
        }

        internal static void AuditVersion(Version v,
            List<JObject> findings)
        {
            try
            {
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
            int omittedMissing = 0;
            // Deterministic order: HashSet iteration made which
            // 20 keys were reported run-dependent.
            var sortedKeys = new List<string>(keys);
            sortedKeys.Sort(StringComparer.Ordinal);
            foreach (string key in sortedKeys)
            {
                string faVal, enVal;
                bool hasFa = fa.TryGetValue(key, out faVal) && !string.IsNullOrWhiteSpace(faVal);
                bool hasEn = en.TryGetValue(key, out enVal) && !string.IsNullOrWhiteSpace(enVal);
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
                if (!hasFa || !hasEn) { omittedMissing++; continue; }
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
            // mon2307: the 20-finding cap was silent; say how
            // many missing translations were left out.
            if (omittedMissing > 0)
                Add(findings, "warning", "localization",
                    "i18n.missing_translation_capped",
                    "چند متن گمشدهٔ دیگر هم هست که در فهرست نیامد.",
                    "More missing translations exist than the 20 listed.",
                    Evidence("omitted", omittedMissing,
                             "reported", reported),
                    "ترجمهٔ هر دو زبان را کامل کنید.",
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
                    // A malformed row is a vanished capability, not a
                    // row to skip silently.
                    Add(findings, "warning", "capability",
                        "capability.malformed_row",
                        "یک ردیف قابلیت ناقص است و خوانده نشد.",
                        "A capability row is malformed and was not read.",
                        Evidence("rowLength", row == null ? -1 : row.Length),
                        "ثبت قابلیت را کامل کنید.",
                        "Complete the capability registration.");
                    continue;
                }
                string host = CanonicalHost(row[0]), id = (row[1] ?? "").Trim();
                if (host.Length == 0 || id.Length == 0)
                {
                    malformedRows++;
                    // A blank host/id row is not a capability: it
                    // must not count toward the baseline surface.
                    Add(findings, "warning", "capability",
                        "capability.malformed_row",
                        "یک ردیف قابلیت ناقص است و خوانده نشد.",
                        "A capability row is malformed and was not read.",
                        Evidence("rowLength", row.Length),
                        "ثبت قابلیت را کامل کنید.",
                        "Complete the capability registration.");
                    continue;
                }
                if (!seen.Add(host + "|" + id))
                    Add(findings, "error", "capability", "capability.duplicate_id",
                        "یک قابلیت دوبار ثبت شده است؛ رفتار نامشخص می‌شود.",
                        "A capability is registered twice; behaviour becomes ambiguous.",
                        Evidence("host", host, "id", id),
                        "ثبت تکراری را حذف کنید.", "Remove the duplicate registration.");
                else
                    // Only the first registration counts toward the
                    // baseline: duplicates must not satisfy it (161
                    // copies of one id are one capability, not 161).
                    counts[host] = (counts.ContainsKey(host) ? counts[host] : 0) + 1;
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

        // One host spelling for audit and counts: "excel" and
        // "Excel" are the same surface; counting them apart made
        // capabilityCounts disagree with the baseline audit.
        private static string CanonicalHost(string host)
        {
            string h = (host ?? "").Trim();
            if (h.Length == 0) return "";
            foreach (string known in new[] { "Excel", "Word", "PowerPoint" })
                if (string.Equals(h, known,
                        StringComparison.OrdinalIgnoreCase))
                    return known;
            return SafeToken(h, 32);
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
            // Unique capabilities only, matching the baseline count:
            // duplicate and malformed rows are reported separately
            // (duplicateRows / malformedRows), never folded into the
            // per-host counts or the total.
            var counts = new JObject();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = 0, duplicateRows = 0, malformedRows = 0;
            foreach (string[] row in rows ?? new List<string[]>())
            {
                if (row == null || row.Length < 5) { malformedRows++; continue; }
                string host = CanonicalHost(row[0]);
                string id = (row[1] ?? "").Trim();
                if (host.Length == 0 || id.Length == 0)
                { malformedRows++; continue; }
                if (!seen.Add(host + "|" + id))
                { duplicateRows++; continue; }
                // mon1407: host named total/duplicateRows/
                // malformedRows was overwritten by aggregates.
                string hostKey = host == "total" ||
                        host == "duplicateRows" ||
                        host == "malformedRows"
                    ? host + "_host" : host;
                counts[hostKey] = ((int?)counts[hostKey] ?? 0) + 1;
                if (hostKey != host)
                    counts["host:" + host] =
                        ((int?)counts["host:" + host] ?? 0) + 1;
                total++;
            }
            // total reconciles: unique + malformed +
            // duplicates = every input row (integration
            // mon0337); unique-only hid dropped rows.
            counts["total"] = total + malformedRows +
                duplicateRows;
            counts["duplicateRows"] = duplicateRows;
            counts["malformedRows"] = malformedRows;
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
            // Scheme allowlist (salvaged mon1707): ftp/ws on a local
            // host passed silently although no provider call can
            // use it; report scheme once, not also not-https.
            if (uri.Scheme != "http" && uri.Scheme != "https")
                Add(findings, "error", "settings",
                    "settings.endpoint_scheme_invalid",
                    "طرح نشانی ارائه‌دهنده معتبر نیست.",
                    "Provider endpoint scheme is not http/https.",
                    Evidence("key", key + ".BaseUrl",
                        "scheme", uri.Scheme),
                    "از نشانی http یا https استفاده کنید.",
                    "Use an http or https endpoint.");
            else if (uri.Scheme != "https" && !local)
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
            // IPv4-mapped IPv6 (::ffff:10.0.0.5) is the same LAN host
            // (salvaged mon1707); unmapped it read as public.
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
                return b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                    (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && b[1] == 168) ||
                    (b[0] == 169 && b[1] == 254) ||
                    // CGNAT shared address space 100.64/10.
                    (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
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
            int present = 0, nullPacks = 0;
            const int MaxIds = 128;
            foreach (SkillPack pack in packs)
            {
                if (pack == null) { nullPacks++; continue; }
                present++;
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
            var inventory = new JObject
            {
                ["count"] = present,
                ["nullPacks"] = nullPacks,
                ["byHost"] = byHost,
                ["ids"] = ids,
                ["idsTruncated"] = present > ids.Count,
                ["idsOmitted"] = Math.Max(0, present - ids.Count),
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
            // mon2307: [null,null] passed with zero findings.
            int nonNullPacks = 0;
            foreach (SkillPack pack in packs)
                if (pack != null) nonNullPacks++;
            if (nonNullPacks == 0)
            {
                Add(findings, "error", "skill", "skill.no_packs_loaded",
                    "هیچ اسکلی بار نشده است؛ مدل بدون راهنما کار می‌کند.",
                    "No skill packs loaded; the model works without guidance.",
                    Evidence("count", 0),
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
                // mon2307: no per-pack count check existed; a
                // deleted expected pack was silent.
                Add(findings, "error", "skill",
                    "skill.missing_expected_pack",
                    "یک اسکل لازم بار نشده است.",
                    "An expected skill pack is not loaded.",
                    Evidence("expected", expectedId,
                             "host", host.ToString()),
                    "نصاب را دوباره اجرا کنید.",
                    "Re-run the installer.");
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
                        Evidence("header", h),
                        "سرستون‌ها را یکتا کنید.", "Make headers unique.");
                foreach (string forbidden in new[]
                    { "بنزین فروشی", "پمپ بنزین", "داروخانه", "رستوران", "بیمارستان",
                      "دانشگاه", "خودرو", "تلفن همراه", "مغازه" })
                    if (h.IndexOf(forbidden, StringComparison.Ordinal) >= 0)
                        Add(findings, "warning", "table", "table.forbidden_dari_term",
                            "واژهٔ غیرافغانی در سرستون به‌کار رفته است.",
                            "A non-Afghan term is used in a header.",
                            Evidence("header", h, "term", forbidden),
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
                        Evidence("formulaHead", Head(f)),
                        "فرمول را با = شروع کنید.", "Start the formula with =.");
                string upper = f.ToUpperInvariant();
                if (upper.Contains("SUM(")) hasTotal = true;
                foreach (string bad in new[]
                    { "WEBSERVICE", "INDIRECT", "OFFSET", "RAND(", "NOW()", "TODAY()",
                      "CUBE", "DDE", "[", "!" })
                {
                    // '!' alone is a normal sheet reference; only flag it
                    // with an external-workbook bracket, handled by "[".
                    if (bad == "!") continue;
                    if (upper.Contains(bad))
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
                        Evidence("formulaHead", Head(f)),
                        "فرمول را اصلاح کنید.", "Fix the formula.");
            }
            if (formulas != null && formulas.Count > 0 && !hasTotal)
                Add(findings, "info", "table", "table.no_total_formula",
                    "هیچ فرمول مجموعی نیست؛ جدول شاید ردیف مجموع ندارد.",
                    "No SUM formula exists; the table may lack a totals row.",
                    Evidence("formulaCount", formulas.Count),
                    "ردیف مجموع زنده اضافه کنید.", "Add a live totals row.");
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

        internal static void AuditTimingStats(List<JObject> findings)
        {
            lock (Gate)
            {
                foreach (KeyValuePair<string, List<long>> pair in Timings)
                {
                    // mon0807: the overflow bucket aggregates
                    // many operations; its p95 named the bucket
                    // as one usually-slow op and applied the UI
                    // threshold to startup samples. Immediate
                    // per-operation slow findings already fired.
                    if (pair.Key == "other_omitted") continue;
                    if (pair.Value.Count < 3) continue;
                    var sorted = new List<long>(pair.Value);
                    sorted.Sort();
                    long p95 = sorted[Math.Min(sorted.Count - 1,
                        (int)Math.Ceiling(sorted.Count * 0.95) - 1)];
                    long warn = IsStartupOperation(pair.Key)
                        ? StartupWarnMs : UiBlockWarnMs;
                    // mon1337: nearest-rank p95 IS the maximum
                    // for n<20, so one outlier in 3 samples fired
                    // "usually slow (not just once)". Require at
                    // least two samples over budget.
                    int overWarn = 0;
                    foreach (long sample in sorted)
                        if (sample > warn) overWarn++;
                    if (p95 > warn && overWarn >= 2)
                        Add(findings, "warning", "performance", "perf.p95_over_budget",
                            "این عملیات معمولاً کند است (نه فقط یک بار).",
                            "This operation is usually slow (not just once).",
                            Evidence("operation", pair.Key, "p95Ms", p95,
                                     "p95Scope", "retained_window",
                                     "count", pair.Value.Count,
                                     "totalSamples", TimingTotalMap
                                         .ContainsKey(pair.Key)
                                         ? TimingTotalMap[pair.Key]
                                             .Total : pair.Value.Count,
                                     "samplesDropped", TimingTotalMap
                                         .ContainsKey(pair.Key)
                                         ? TimingTotalMap[pair.Key]
                                             .Dropped : 0,
                                     "warnMs", warn),
                            "این مسیر را بهینه کنید.", "Optimise this path.");
                }
            }
        }

        internal static void AuditProviderStats(List<JObject> findings)
        {
            lock (Gate)
            {
                foreach (KeyValuePair<string, ProviderStats> pair in Providers)
                {
                    if (pair.Key == "other_omitted") continue;
                    ProviderStats s = pair.Value;
                    // mon1237: 3/3 fast provider failures were
                    // invisible: record-time high_error_rate
                    // needs >=4 samples and the audit checked
                    // only latency, so a dead provider read
                    // clean/pass at errorRate=1.0.
                    if (s.Count >= 3 && s.Errors * 2 > s.Count)
                        Add(findings, "warning", "provider",
                            "provider.high_error_rate",
                            "بیش از نیمی از درخواست‌های این ارائه‌دهنده خطا داده‌اند.",
                            "More than half of this provider's requests failed.",
                            Evidence("provider", pair.Key,
                                     "count", s.Count,
                                     "errors", s.Errors,
                                     "lastStatus", s.LastStatus),
                            "کلید، مدل و وضعیت ارائه‌دهندهٔ انتخاب‌شده در تنظیمات را بررسی کنید.",
                            "Check key/model and the selected provider status in Settings.");
                    if (s.Count >= 3 && s.MaxMs > ProviderWarnMs)
                        Add(findings, "info", "provider", "provider.latency_history",
                            "سابقهٔ پاسخ بسیار کند از این ارائه‌دهنده ثبت شده است.",
                            "Very slow responses from this provider are on record.",
                            Evidence("provider", pair.Key, "count", s.Count,
                                     "maxMs", s.MaxMs, "errors", s.Errors),
                            "اگر ادامه یافت وضعیت ارائه‌دهندهٔ انتخاب‌شده در تنظیمات را بررسی کنید.",
                            "Check the selected provider in Settings if it continues.");
                }
            }
        }

        // ------------------------------------------------------------------
        // Finding plumbing: severity, evidence, fa/en hints, dedupe record.
        // ------------------------------------------------------------------

        internal static void Add(List<JObject> findings, string severity,
            string category, string checkId, string titleFa, string titleEn,
            JObject evidence, string fixFa, string fixEn)
        {
            // Bounded findings (integration mon1907):
            // overflow folds into one counted truncation
            // finding instead of bloating report/document.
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
                    if (s.Length > 120)
                    {
                        s = s.Substring(0, 120);
                        // Never split a surrogate pair: a lone high
                        // surrogate is invalid unicode in the file.
                        if (char.IsHighSurrogate(s[s.Length - 1]))
                            s = s.Substring(0, s.Length - 1);
                    }
                    obj[key] = s;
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
            bool queued;
            return RecordFindings(findings, host, office, out queued);
        }

        private static bool RecordFindings(List<JObject> findings, string host, string office, out bool queued)
        {
            // One document rewrite for the whole batch (see BugMonitor).
            return BugMonitor.RecordAuditFindings(findings, host,
                office, out queued);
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
                        sum = v > 0 && sum > long.MaxValue - v
                            ? long.MaxValue : sum + v;
                    TimingTotals totals;
                    bool hasTotals = TimingTotalMap.TryGetValue(
                        pair.Key, out totals) && totals.Total > 0;
                    operations[pair.Key] = new JObject
                    {
                        ["count"] = hasTotals
                            ? totals.Total : sorted.Count,
                        ["retainedCount"] = sorted.Count,
                        ["omittedCount"] = hasTotals
                            ? Math.Max(0, totals.Total -
                                sorted.Count) : 0,
                        // mon0837: retained window vs all-time,
                        // named; min/max/avg are all-time, p95
                        // is over the retained window.
                        ["totalSamples"] = hasTotals
                            ? totals.Total : sorted.Count,
                        ["samplesDropped"] = hasTotals
                            ? totals.Dropped : 0,
                        ["lastMs"] = pair.Value[pair.Value.Count - 1],
                        ["minMs"] = hasTotals ? totals.Min
                            : sorted[0],
                        ["maxMs"] = hasTotals ? totals.Max
                            : sorted[sorted.Count - 1],
                        // mon0907: integer division truncated
                        // the average (1+2 read as 1).
                        ["avgMs"] = hasTotals
                            ? Math.Round((double)totals.Sum /
                                totals.Total, 2)
                            : Math.Round((double)sum /
                                sorted.Count, 2),
                        ["p95Ms"] = sorted[Math.Min(sorted.Count - 1,
                            (int)Math.Ceiling(sorted.Count * 0.95) - 1)],
                        // mon0907 backlog: p95 covers only the
                        // retained window; label it in-band so
                        // no reader takes it as all-time.
                        ["p95Scope"] = "retained_window",
                        ["p95WindowSamples"] = sorted.Count
                    };
                }
                foreach (KeyValuePair<string, ProviderStats> pair in Providers)
                {
                    ProviderStats st = pair.Value;
                    providers[pair.Key] = new JObject
                    {
                        ["count"] = st.Count,
                        ["errors"] = st.Errors,
                        ["errorRate"] = st.Count == 0 ? 0 :
                            Math.Round((double)st.Errors / st.Count, 3),
                        ["minMs"] = st.Count == 0 ? 0 : st.MinMs,
                        ["avgMs"] = st.Count == 0 ? 0 :
                            Math.Round((double)st.SumMs /
                                st.Count, 2),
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

        // mon0907: substring "startup" gave non-startup
        // operations (nonstartup_cleanup) the startup budget.
        private static bool IsStartupOperation(string operation)
        {
            string op = (operation ?? "").Trim();
            return string.Equals(op, "startup",
                       StringComparison.OrdinalIgnoreCase) ||
                   op.StartsWith("startup_",
                       StringComparison.OrdinalIgnoreCase);
        }

        private static string SafeToken(string value, int max)
        {
            // mon1137: tokenizing alone kept a secret-shaped
            // operation/provider id verbatim as a stats key
            // in the sendable snapshot; redact first, like
            // BugMonitor.CleanToken.
            var chars = new List<char>();
            foreach (char ch in LogRedactor.RedactForExport(
                         value ?? "").Trim())
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' ||
                    ch == '-' || ch == '.' || ch == '/' ||
                    ch == ':' || ch == '+' || ch == '@')
                    chars.Add(ch);
            }
            // mon1007: operation/provider tokens fold case
            // like the summary facets; Groq/groq split the
            // stats and evaded the error-rate finding.
            // mon1337: hard truncation merged ids differing
            // only past the cap (and stripping '/' merged
            // a/b with ab); hash-suffix overlong tokens,
            // SheetToken-style. Short tokens unchanged.
            string token = new string(chars.ToArray())
                .ToLowerInvariant();
            if (token.Length == 0) return "unknown";
            return token.Length <= max ? token
                : token.Substring(0, max - 10) + "-h" +
                  BugMonitor.Sha256Hex(token).Substring(0, 8);
        }

        private static double Round2(double value) { return Math.Round(value, 2); }

        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _ranThisSession = false;
                _lastReport = null;
                Timings.Clear();
                TimingTotalMap.Clear();
                Providers.Clear();
            }
        }
    }
}
