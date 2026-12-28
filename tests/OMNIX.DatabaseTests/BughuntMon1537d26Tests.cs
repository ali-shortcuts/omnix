using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 15:37. Fresh monitor-fidelity hunt:
// dedupe identity/merge staleness, silent truncation/duration
// caps, rich-text misrecord, repeat-weighted failure counts.
internal static class BughuntMon1537d26Tests
{
    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static JObject Find(JObject doc, string operation)
    {
        JObject found = null;
        foreach (JToken t in (JArray)doc["events"])
        {
            var ev = t as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    private static int Count(JObject doc, string operation)
    {
        int n = 0;
        foreach (JToken t in (JArray)doc["events"])
        {
            var ev = t as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation) n++;
        }
        return n;
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1537d26-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";

            // 1. Volatile numbers in the OUTER exception message
            // split dedupe (inner messages were normalized in
            // mon1237, the outer was not): same failure at
            // 100ms and 250ms became two events, repeatCount
            // frozen at 1 each.
            Exception e1 = null, e2 = null;
            try { throw new InvalidOperationException(
                "provider timed out after 100 ms"); }
            catch (Exception ex) { e1 = ex; }
            try { throw new InvalidOperationException(
                "provider timed out after 250 ms"); }
            catch (Exception ex) { e2 = ex; }
            BugMonitor.RecordLifecycle("milestone_a",
                "milestone alpha reached", "Excel", "16.0");
            BugMonitor.RecordError("provider_call1537",
                "Provider call failed", e1, "Excel", "16.0");
            BugMonitor.RecordLifecycle("milestone_b",
                "milestone beta reached", "Excel", "16.0");
            BugMonitor.RecordError("provider_call1537",
                "Provider call failed", e2, "Excel", "16.0");
            JObject doc = Doc();
            JObject merged = Find(doc, "provider_call1537");
            check(merged != null &&
                  Count(doc, "provider_call1537") == 1 &&
                  BugMonitor.SafeInt(merged["repeatCount"], 0) == 2,
                "mon1537d26: volatile exception numbers dedupe" +
                " count=" + Count(doc, "provider_call1537"));
            // 2. Merged repeat keeps LATEST evidence: exception
            // message and breadcrumb trail were frozen at the
            // first occurrence (summary/detail already refresh).
            check(merged != null &&
                  ((string)merged["exceptionMessage"] ?? "")
                      .Contains("250"),
                "mon1537d26: latest exceptionMessage wins got=" +
                (merged == null ? "null"
                    : (string)merged["exceptionMessage"]));
            string crumbs = merged == null ? ""
                : merged["breadcrumbs"].ToString();
            check(crumbs.Contains("milestone_b"),
                "mon1537d26: latest breadcrumbs win");

            // 3. Structured repeat: attempt/stepIndex frozen at
            // first; previousElapsedMs (completed wait) lost
            // the second transition entirely.
            BugMonitor.RecordStructured("warning", "agent",
                "request_phase", "transition", "phase moved",
                "previousPhase=provider_request_sent;" +
                "previousElapsedMs=10000;waitingFor=none;" +
                "attempt=1;stepIndex=1",
                0, null, "Excel", "16.0", "trace1537", true);
            BugMonitor.RecordStructured("warning", "agent",
                "request_phase", "transition", "phase moved",
                "previousPhase=provider_request_sent;" +
                "previousElapsedMs=7000;waitingFor=none;" +
                "attempt=2;stepIndex=2",
                0, null, "Excel", "16.0", "trace1537", true);
            doc = Doc();
            JObject phase = Find(doc, "request_phase");
            check(phase != null &&
                  BugMonitor.SafeInt(phase["attempt"], 0) == 2 &&
                  BugMonitor.SafeInt(phase["stepIndex"], 0) == 2,
                "mon1537d26: latest attempt/stepIndex win");
            JObject summary = (JObject)doc["summary"];
            long wait = BugMonitor.SafeLong(
                ((JObject)summary["waitPhaseMs"])
                    ["provider_first_token"], -1);
            check(wait == 17000,
                "mon1537d26: completed waits accumulate" +
                " wait=" + wait);

            // 4. Silent caps: long summary/detail/message were
            // cut with only an ellipsis, no original length,
            // and summary truncatedEvents never counted them.
            string longSummary = new string('a', 500);
            string longDetail = new string('b', 2000);
            BugMonitor.RecordStructured("error", "tool",
                "long_op1537", "failed", longSummary, longDetail,
                -5, null, "Excel", "16.0", "trace1537", true);
            doc = Doc();
            JObject longEv = Find(doc, "long_op1537");
            check(longEv != null &&
                  BugMonitor.SafeInt(
                      longEv["summaryChars"], 0) == 500 &&
                  BugMonitor.SafeInt(
                      longEv["detailChars"], 0) == 2000 &&
                  BugMonitor.SafeBool(
                      longEv["detailTruncated"]),
                "mon1537d26: truncation particles recorded");
            check(longEv != null &&
                  BugMonitor.SafeBool(
                      longEv["durationMsCapped"]),
                "mon1537d26: negative duration not silent zero");
            BugMonitor.RecordStructured("error", "tool",
                "huge_dur1537", "failed", "huge duration", null,
                long.MaxValue, null, "Excel", "16.0",
                "trace1537", true);
            doc = Doc();
            JObject hugeEv = Find(doc, "huge_dur1537");
            check(hugeEv != null &&
                  BugMonitor.SafeBool(
                      hugeEv["durationMsCapped"]) &&
                  BugMonitor.SafeLong(
                      hugeEv["durationMs"], 0) ==
                      30L * 24 * 60 * 60 * 1000,
                "mon1537d26: huge duration cap marked");

            // 5. RecordRich with an unknown text field dropped
            // the text but recordedChars claimed it stored.
            BugMonitor.RecordRich("warning", "chat",
                "rich_op1537", "error", "rich summary", null,
                "Excel", "16.0", "trace1537", "modelText",
                "hello rich world", 16, false, null, null,
                null, null);
            doc = Doc();
            JObject rich = Find(doc, "rich_op1537");
            check(rich != null &&
                  BugMonitor.SafeInt(
                      rich["recordedChars"], -1) == 0 &&
                  BugMonitor.SafeBool(rich["truncated"]),
                "mon1537d26: unknown rich field honest" +
                " recorded=" + (rich == null ? "null"
                    : rich["recordedChars"].ToString()));

            // 6. failureCount counts stored events; the actual
            // failure OCCURRENCES (repeat-weighted) were not
            // reported anywhere in the summary.
            summary = (JObject)doc["summary"];
            long occurrences = BugMonitor.SafeLong(
                summary["failureOccurrences"], -1);
            long failureCount = BugMonitor.SafeLong(
                summary["failureCount"], -1);
            check(occurrences > failureCount &&
                  occurrences >= failureCount + 2,
                "mon1537d26: failureOccurrences repeat-weighted" +
                " occ=" + occurrences +
                " failures=" + failureCount);
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
