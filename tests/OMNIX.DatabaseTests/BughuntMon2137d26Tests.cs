using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 21:37. Backlog: journal/mirror
// disagreements (detailTruncated synthetic, outcome kind
// mapping, invented host, no shared sequence key,
// breadcrumbs self-inclusion, lastFailure 400 cap,
// negative clamp stamps, ellipsis caps, DiagnosticReport
// drops, overflow phaseElapsedMs, concurrency pair/trace).
internal static class BughuntMon2137d26Tests
{
    private static JObject Find(JArray events, string operation)
    {
        JObject found = null;
        foreach (JToken t in events)
        {
            var ev = t as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    private static string Val(JObject o, string field)
    {
        return o == null ? "null"
            : o[field] == null ? "absent"
            : o[field].ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon2137d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string oldBase = Logger.OverrideBaseDir;
        string oldHost = Logger.HostName;
        // Shard isolation: an enclosing trace left by an
        // earlier lane must not become this lane's host.
        FieldInfo currentField = typeof(
            RuntimeDiagnosticJournal).GetField("Current",
            BindingFlags.NonPublic | BindingFlags.Static);
        object currentLocal = currentField.GetValue(null);
        PropertyInfo valueProp = currentLocal.GetType()
            .GetProperty("Value");
        object oldCurrent = valueProp.GetValue(
            currentLocal, null);
        FieldInfo completedField = typeof(
            RuntimeDiagnosticJournal).GetField(
            "_lastCompleted",
            BindingFlags.NonPublic | BindingFlags.Static);
        object oldCompleted = completedField.GetValue(null);
        valueProp.SetValue(currentLocal, null, null);
        completedField.SetValue(null, null);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.OverrideBaseDir = dir;
            Logger.HostName = "Excel";
            string trace = RuntimeDiagnosticJournal
                .BeginRequest("Excel", false, 1, 0, false);
            RuntimeDiagnosticJournal.SetProvider(
                "groq", "model-x");
            // Mirror-only event between journal events:
            // shared counter must keep the pair joined.
            BugMonitor.RecordStructured("info", "tool",
                "mirror_only2137", "recorded", "mirror only",
                null, 0, null, "Excel", "16.0", trace,
                true);
            // Long detail: journal detail is the stored
            // detail on both sides, stamps identical.
            RuntimeDiagnosticJournal.Event(
                "longdetail_probe2137", null, "failed",
                null, null, "stage=apply;" +
                new string('x', 950));
            // Short original, synthetic mirror prefix
            // would exceed 900: no synthetic truncation.
            string fields = "";
            foreach (string f in new[]
            {
                "rootCause", "stage", "sheet", "property",
                "phase", "step", "target", "provenance"
            })
                fields += f + "=" + new string('y', 70) +
                    ";";
            RuntimeDiagnosticJournal.Event(
                "synthetic_probe2137", null, "failed",
                null, null, fields);
            // Failure event, outcome was other in journal
            // and failure in mirror.
            RuntimeDiagnosticJournal.Event(
                "provider_finish", null, "length", null,
                null, null);
            // Overflow / negative wait evidence.
            RuntimeDiagnosticJournal.Event(
                "overflow_probe2137", null, "heartbeat",
                null, null, "waitingFor=provider;" +
                "phaseElapsedMs=99999999999999999999");
            RuntimeDiagnosticJournal.Event(
                "negwait_probe2137", null, "heartbeat",
                null, null, "waitingFor=provider;" +
                "phaseElapsedMs=-5");
            // Rich refusal: failure outcome, error severity.
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                "refusal", "refused text", "content_filter",
                "finish=content_filter");
            RuntimeDiagnosticJournal.CompleteRequest(
                trace, "success", 1, 0, true);
            // No trace: real process host on both sides.
            RuntimeDiagnosticJournal.Event(
                "notrace_probe2137", null, "failed", null,
                null, null);
            // No trace, no known host: summary mentioning
            // Word must not invent the host.
            Logger.HostName = "";
            RuntimeDiagnosticJournal.Event(
                "word_probe2137", null, "failed", null,
                null, null);
            Logger.HostName = "Excel";
            // Audit timing/provider negative clamp stamps.
            BugMonitorAudit.RecordTiming(
                "timing2137", -5, "Excel");
            BugMonitorAudit.RecordProviderSample(
                "groq", -7, true, 200, "Excel");
            // Ellipsis caps include the ellipsis.
            BugMonitor.RecordStructured("warning", "tool",
                "ellipsis2137", "failed",
                new string('s', 300),
                string.Concat(System.Linq.Enumerable.Repeat("detail word ", 90)), 0, null, "Excel",
                "16.0", trace, true);
            // lastFailure detail: full stored detail.
            BugMonitor.RecordStructured("warning", "tool",
                "lastdetail2137", "failed", "last detail",
                "waitingFor=provider;phaseElapsedMs=-5;" +
                new string('z', 900), -5, null, "Excel",
                "16.0", trace, true);

            var journalEvents = new JArray();
            string journal = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            foreach (string line in
                     File.ReadAllLines(journal))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                journalEvents.Add(JObject.Parse(line));
            }
            BugMonitor.FlushPending();
            JObject doc = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            var mirrorEvents = (JArray)doc["events"];

            JObject jLong = Find(journalEvents,
                "longdetail_probe2137");
            JObject mLong = Find(mirrorEvents,
                "longdetail_probe2137");
            check(jLong != null && mLong != null &&
                  Val(jLong, "seq") == Val(mLong, "seq") &&
                  Val(jLong, "tsUtc") ==
                      Val(mLong, "tsUtc") &&
                  Val(jLong, "detail") ==
                      Val(mLong, "detail") &&
                  Val(jLong, "detailTruncated") == "True" &&
                  Val(mLong, "detailTruncated") == "True" &&
                  Val(jLong, "detailChars") ==
                      Val(mLong, "detailChars"),
                "mon2137d26 pair: shared seq/ts/detail " +
                "journal seq=" + Val(jLong, "seq") +
                " mirror=" + Val(mLong, "seq") +
                " jChars=" + Val(jLong, "detailChars") +
                " mChars=" + Val(mLong, "detailChars") +
                " jDetailLen=" + (jLong == null ? -1 :
                    ((string)jLong["detail"]).Length) +
                " mDetailLen=" + (mLong == null ? -1 :
                    ((string)mLong["detail"]).Length));

            JObject jSyn = Find(journalEvents,
                "synthetic_probe2137");
            JObject mSyn = Find(mirrorEvents,
                "synthetic_probe2137");
            check(jSyn != null && mSyn != null &&
                  Val(jSyn, "detail") ==
                      Val(mSyn, "detail") &&
                  Val(mSyn, "detailTruncated") == "absent",
                "mon2137d26 pair: synthetic detail not " +
                "truncation mirror stamp=" +
                Val(mSyn, "detailTruncated") + "/" +
                Val(mSyn, "detailChars"));

            JObject jFin = Find(journalEvents,
                "provider_finish");
            JObject mFin = Find(mirrorEvents,
                "provider_finish");
            check(Val(jFin, "outcome") == "failure" &&
                  Val(mFin, "outcome") == "failure",
                "mon2137d26 outcome: provider_finish " +
                "length failure journal=" +
                Val(jFin, "outcome") + " mirror=" +
                Val(mFin, "outcome"));

            JObject jOver = Find(journalEvents,
                "overflow_probe2137");
            JObject mOver = Find(mirrorEvents,
                "overflow_probe2137");
            check(Val(jOver, "waitMsCapped") == "True" &&
                  Val(mOver, "waitMsCapped") == "True" &&
                  Val(jOver, "phaseElapsedMsCapped") ==
                      "True" &&
                  Val(mOver, "phaseElapsedMsCapped") ==
                      "True" &&
                  Val(jOver, "waitMs") == "absent" &&
                  Val(mOver, "waitMs") == "absent" &&
                  Val(jOver, "phaseElapsedMs") ==
                      "absent" &&
                  Val(mOver, "phaseElapsedMs") ==
                      "absent",
                "mon2137d26 overflow: phaseElapsedMs " +
                "stamped unknown journal=" +
                Val(jOver, "phaseElapsedMs") + "/" +
                Val(jOver, "waitMsCapped") + " mirror=" +
                Val(mOver, "phaseElapsedMs") + "/" +
                Val(mOver, "waitMsCapped"));

            JObject jNeg = Find(journalEvents,
                "negwait_probe2137");
            JObject mNeg = Find(mirrorEvents,
                "negwait_probe2137");
            check(Val(jNeg, "phaseElapsedMs") == "-5" &&
                  Val(mNeg, "phaseElapsedMs") == "-5" &&
                  Val(jNeg, "waitMsCapped") == "True" &&
                  Val(mNeg, "waitMsCapped") == "True",
                "mon2137d26 negative: phaseElapsedMs " +
                "kept + capped journal=" +
                Val(jNeg, "phaseElapsedMs") + " mirror=" +
                Val(mNeg, "phaseElapsedMs"));

            JObject jRich = Find(journalEvents,
                "user_visible_outcome");
            JObject mRich = Find(mirrorEvents,
                "user_visible_outcome");
            check(Val(jRich, "outcome") == "failure" &&
                  Val(mRich, "outcome") == "failure" &&
                  Val(mRich, "severity") == "error" &&
                  Val(jRich, "seq") == Val(mRich, "seq"),
                "mon2137d26 outcome: refusal error " +
                "journal=" + Val(jRich, "outcome") +
                " mirror=" + Val(mRich, "outcome") +
                "/" + Val(mRich, "severity"));

            // Breadcrumbs: prior steps only, never self.
            bool selfInCrumbs = false;
            bool priorInCrumbs = false;
            var crumbs = mRich == null ? null
                : mRich["breadcrumbs"] as JArray;
            if (crumbs != null)
                foreach (JToken t in crumbs)
                {
                    var c = t as JObject;
                    if (c == null) continue;
                    if (Val(c, "seq") ==
                        Val(mRich, "seq"))
                        selfInCrumbs = true;
                    if (Val(c, "operation") ==
                        "negwait_probe2137")
                        priorInCrumbs = true;
                }
            check(crumbs != null && !selfInCrumbs &&
                  priorInCrumbs,
                "mon2137d26 breadcrumbs: prior only, " +
                "self=" + selfInCrumbs + " prior=" +
                priorInCrumbs);

            JObject jNo = Find(journalEvents,
                "notrace_probe2137");
            JObject mNo = Find(mirrorEvents,
                "notrace_probe2137");
            JObject jWord = Find(journalEvents,
                "word_probe2137");
            JObject mWord = Find(mirrorEvents,
                "word_probe2137");
            check(Val(jNo, "host") == "Excel" &&
                  Val(mNo, "host") == "Excel" &&
                  Val(jWord, "host") == "unknown" &&
                  Val(mWord, "host") == "unknown",
                "mon2137d26 host: real or unknown, " +
                "never invented journal=" +
                Val(jNo, "host") + "/" +
                Val(jWord, "host") + " mirror=" +
                Val(mNo, "host") + "/" +
                Val(mWord, "host"));

            JObject mTiming = Find(mirrorEvents,
                "timing2137");
            JObject mSample = Find(mirrorEvents,
                "provider_sample");
            check(Val(mTiming, "durationMsCapped") ==
                      "True" &&
                  Val(mSample, "durationMsCapped") ==
                      "True",
                "mon2137d26 negative: audit clamp " +
                "stamps timing=" +
                Val(mTiming, "durationMsCapped") +
                " sample=" +
                Val(mSample, "durationMsCapped"));

            JObject mEll = Find(mirrorEvents,
                "ellipsis2137");
            check(mEll != null &&
                  ((string)mEll["summary"]).Length <= 240 &&
                  ((string)mEll["detail"]).Length <= 900 &&
                  ((string)mEll["message"]).Length <= 1000,
                "mon2137d26 ellipsis: caps include " +
                "ellipsis summary=" + (mEll == null ? -1 :
                    ((string)mEll["summary"]).Length) +
                " detail=" + (mEll == null ? -1 :
                    ((string)mEll["detail"]).Length));

            JObject report = BugMonitor
                .BuildSendableReport();
            JObject summary = (JObject)
                ((JObject)report["monitor"])["summary"];
            JObject last = (JObject)summary["lastFailure"];
            check(last != null &&
                  Val(last, "operation") ==
                      "lastdetail2137" &&
                  ((string)last["detail"]).Length > 400 &&
                  Val(last, "detailTruncated") == "True" &&
                  Val(last, "detailChars") != "absent" &&
                  Val(last, "phaseElapsedMs") == "-5" &&
                  Val(last, "waitMsCapped") == "True" &&
                  Val(last, "durationMsCapped") == "True",
                "mon2137d26 lastFailure: full detail + " +
                "stamps detailLen=" + (last == null ? -1 :
                    ((string)last["detail"]).Length) +
                " chars=" + Val(last, "detailChars") +
                " phase=" + Val(last, "phaseElapsedMs") +
                " waitCap=" + Val(last, "waitMsCapped") +
                " durCap=" +
                Val(last, "durationMsCapped"));

            // DiagnosticReport drops.
            var rows = new List<JObject>
            {
                new JObject
                {
                    ["event"] = "provider_finish",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["seq"] = 42,
                    ["status"] = "custom_status2137",
                    ["category"] = "formula",
                    ["outcome"] = "failure",
                    ["durationMs"] = 123,
                    ["elapsedMs"] = -5,
                    ["phaseElapsedMs"] = -5,
                    ["waitMsCapped"] = true,
                    ["detailTruncated"] = true,
                    ["detailChars"] = 200000000L,
                    ["operationTruncated"] = true,
                    ["operationChars"] = 500,
                    ["successfulWrites"] = 200000000L,
                    ["tsUtc"] =
                        "2026-12-26T00:00:00.000Z"
                },
                new JObject
                {
                    ["event"] = "write_apply_start",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "start",
                    ["stepId"] = "step_a2137"
                },
                new JObject
                {
                    ["event"] = "write_apply_start",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "start",
                    ["stepId"] = "step_b2137"
                },
                new JObject
                {
                    ["event"] = "write_apply_end",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "end",
                    ["stepId"] = "step_b2137"
                }
            };
            JObject diag = DiagnosticReport.Analyze(rows);
            JObject req = (JObject)
                ((JArray)diag["requests"])[0];
            JObject first = (JObject)
                ((JArray)req["timeline"])[0];
            JObject finding = null;
            JObject stageFinding = null;
            foreach (JToken t in (JArray)req["findings"])
            {
                var f = t as JObject;
                if (f == null) continue;
                if (Val(f, "code") == "recorded_failure")
                    finding = f;
                if (Val(f, "code") ==
                    "stage_without_end_event")
                    stageFinding = f;
            }
            check(Val(first, "seq") == "42" &&
                  Val(first, "durationMs") == "123" &&
                  Val(first, "category") == "formula" &&
                  Val(first, "status") ==
                      "custom_status2137" &&
                  Val(first, "elapsedMs") == "0" &&
                  Val(first, "durationMsCapped") ==
                      "True" &&
                  Val(first, "phaseElapsedMs") == "-5" &&
                  Val(first, "waitMsCapped") == "True" &&
                  Val(first, "detailChars") ==
                      "200000000" &&
                  Val(first, "operationChars") == "500" &&
                  Val(first, "successfulWrites") ==
                      "200000000" &&
                  finding != null &&
                  Val(finding, "seq") == "42" &&
                  Val(finding, "durationMs") == "123",
                "mon2137d26 diagnostic: particles kept " +
                "seq=" + Val(first, "seq") +
                " category=" + Val(first, "category") +
                " status=" + Val(first, "status") +
                " elapsed=" + Val(first, "elapsedMs") +
                "/" + Val(first, "durationMsCapped") +
                " detailChars=" +
                Val(first, "detailChars"));
            check(stageFinding != null &&
                  Val(stageFinding, "stepId") ==
                      "step_a2137",
                "mon2137d26 concurrency: stage pair by " +
                "stepId, unmatched=" +
                Val(stageFinding, "stepId"));

            // Carry-over trace must not cross a newer
            // request start (concurrent pair/trace).
            string traceA = RuntimeDiagnosticJournal
                .BeginRequest("Excel", false, 1, 0,
                    false);
            RuntimeDiagnosticJournal.CompleteRequest(
                traceA, "success", 1, 0, true);
            string traceB = RuntimeDiagnosticJournal
                .BeginRequest("Word", false, 1, 0, false);
            using (ExecutionContext.SuppressFlow())
            {
                var th = new Thread(() =>
                    RuntimeDiagnosticJournal.Event(
                        "activity_display", null,
                        "shown", null, null, null));
                th.Start();
                th.Join();
            }
            RuntimeDiagnosticJournal.CompleteRequest(
                traceB, "success", 1, 0, true);
            string journal2 = File.ReadAllText(journal);
            string lastActivity = null;
            foreach (string line in journal2.Split('\n'))
            {
                if (!line.Contains(
                        "\"activity_display\"")) continue;
                var ev = JObject.Parse(line);
                lastActivity = Val(ev, "traceId");
            }
            check(!ActivityMonitorGuard
                      .IsForbiddenSwitchText(
                          "model try if busy return") &&
                  !ActivityMonitorGuard
                      .IsForbiddenSwitchText(
                          "ui model select failed") &&
                  !ActivityMonitorGuard
                      .IsForbiddenSwitchText(
                          "provider endpoint privacy key change") &&
                  ActivityMonitorGuard
                      .IsForbiddenSwitchText(
                          "try a different provider") &&
                  ActivityMonitorGuard
                      .IsForbiddenSwitchText(
                          "Provider is unavailable; please switch now"),
                "mon2137d26 guard: reclassified verbs, " +
                "source text clean, dialog caught");
            check(lastActivity == "no-trace",
                "mon2137d26 concurrency: carry-over " +
                "does not cross newer request, trace=" +
                lastActivity);
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            Logger.OverrideBaseDir = oldBase;
            Logger.HostName = oldHost;
            valueProp.SetValue(currentLocal, oldCurrent,
                null);
            completedField.SetValue(null, oldCompleted);
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }
}
