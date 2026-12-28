using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 16:37. Fresh fidelity hunt adjacent
// to mon1537d26: merge staleness for non-identity structured
// particles, remaining silent CleanText caps (evidence/model/
// exceptionMessage/stack), silent wait/previous-wait caps.
internal static class BughuntMon1637d26Tests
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

    private static void DeepThrow(int depth)
    {
        if (depth <= 0)
            throw new InvalidOperationException(
                new string('x', 2000));
        DeepThrow(depth - 1);
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1637d26-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";

            // 1. Non-identity structured particles froze at
            // the first occurrence on merge: generation/lines/
            // rejections/stepMs/totalMs/suppressedRepeats/
            // properties/click/checkKinds/provenance showed
            // stale evidence beside the latest summary.
            BugMonitor.RecordStructured("warning", "agent",
                "particle_op1637", "failed", "particle failed",
                "generation=1;lines=10;rejections=1;stepMs=100;" +
                "totalMs=1000;suppressedRepeats=0;properties=2;" +
                "click=1;checkKinds=alpha;provenance=first",
                0, null, "Excel", "16.0", "trace1637", true);
            BugMonitor.RecordStructured("warning", "agent",
                "particle_op1637", "failed", "particle failed",
                "generation=2;lines=99;rejections=7;stepMs=250;" +
                "totalMs=9000;suppressedRepeats=5;properties=8;" +
                "click=3;checkKinds=beta;provenance=second",
                0, null, "Excel", "16.0", "trace1637", true);
            JObject doc = Doc();
            JObject particle = Find(doc, "particle_op1637");
            check(particle != null &&
                  BugMonitor.SafeInt(particle["generation"], 0) == 2 &&
                  BugMonitor.SafeInt(particle["lines"], 0) == 99 &&
                  BugMonitor.SafeInt(particle["rejections"], 0) == 7 &&
                  BugMonitor.SafeInt(particle["stepMs"], 0) == 250 &&
                  BugMonitor.SafeInt(particle["totalMs"], 0) == 9000 &&
                  BugMonitor.SafeInt(
                      particle["suppressedRepeats"], 0) == 5 &&
                  BugMonitor.SafeInt(particle["properties"], 0) == 8 &&
                  BugMonitor.SafeInt(particle["click"], 0) == 3 &&
                  (string)particle["checkKinds"] == "beta" &&
                  (string)particle["provenance"] == "second",
                "mon1637d26: latest structured particles win" +
                " gen=" + (particle == null ? "null"
                    : particle["generation"].ToString()));

            // 2. RecordRich evidence/model CleanText caps were
            // silent (no chars/truncated particles, summary
            // truncatedEvents never counted them).
            BugMonitor.RecordRich("warning", "chat",
                "rich_cap1637", "error", "rich cap", null,
                "Excel", "16.0", "trace1637", "chatText",
                "hello", 5, false, "provider1637",
                new string('m', 300), null,
                new string('e', 2000));
            doc = Doc();
            JObject rich = Find(doc, "rich_cap1637");
            check(rich != null &&
                  BugMonitor.SafeInt(rich["evidenceChars"], 0) == 2000 &&
                  BugMonitor.SafeBool(rich["evidenceTruncated"]) &&
                  BugMonitor.SafeInt(rich["modelChars"], 0) == 300 &&
                  BugMonitor.SafeBool(rich["modelTruncated"]),
                "mon1637d26: evidence/model truncation recorded");
            long truncatedEvents = BugMonitor.SafeLong(
                ((JObject)doc["summary"])["truncatedEvents"], -1);
            check(truncatedEvents >= 1,
                "mon1637d26: summary counts evidence truncation" +
                " truncatedEvents=" + truncatedEvents);

            // 3. exceptionMessage/stack caps silent: a long
            // provider exception lost its tail with only an
            // ellipsis, original lengths unrecorded.
            Exception deep = null;
            try { DeepThrow(250); }
            catch (Exception ex) { deep = ex; }
            BugMonitor.RecordError("deep_op1637",
                "Deep failure", deep, "Excel", "16.0");
            doc = Doc();
            JObject deepEv = Find(doc, "deep_op1637");
            check(deepEv != null &&
                  BugMonitor.SafeInt(
                      deepEv["exceptionMessageChars"], 0) == 2000 &&
                  BugMonitor.SafeBool(
                      deepEv["exceptionMessageTruncated"]),
                "mon1637d26: exceptionMessage truncation recorded");
            check(deepEv != null &&
                  BugMonitor.SafeBool(deepEv["stackTruncated"]) &&
                  BugMonitor.SafeInt(deepEv["stackChars"], 0) > 6000,
                "mon1637d26: stack truncation recorded" +
                " stackChars=" + (deepEv == null ? "null"
                    : (deepEv["stackChars"] ?? "absent").ToString()));

            // 4. Wait caps silent: huge phaseElapsedMs became
            // a measured 30-day waitMs; negative was dropped
            // indistinguishably from unreported. Same for the
            // completed previousElapsedMs.
            BugMonitor.RecordStructured("warning", "agent",
                "wait_cap1637", "waiting", "waiting huge",
                "waitingFor=provider;phaseElapsedMs=" +
                (30L * 24 * 60 * 60 * 1000 + 5000),
                0, null, "Excel", "16.0", "trace1637", true);
            BugMonitor.RecordStructured("warning", "agent",
                "wait_neg1637", "waiting", "waiting negative",
                "waitingFor=provider;phaseElapsedMs=-7000",
                0, null, "Excel", "16.0", "trace1637", true);
            BugMonitor.RecordStructured("warning", "agent",
                "prev_cap1637", "transition", "phase moved",
                "previousPhase=provider_request_sent;" +
                "previousElapsedMs=" +
                (30L * 24 * 60 * 60 * 1000 + 9000) +
                ";waitingFor=none",
                0, null, "Excel", "16.0", "trace1637", true);
            doc = Doc();
            JObject waitCap = Find(doc, "wait_cap1637");
            check(waitCap != null &&
                  BugMonitor.SafeBool(waitCap["waitMsCapped"]) &&
                  BugMonitor.SafeLong(waitCap["waitMs"], 0) ==
                      30L * 24 * 60 * 60 * 1000,
                "mon1637d26: huge wait cap marked");
            JObject waitNeg = Find(doc, "wait_neg1637");
            check(waitNeg != null &&
                  BugMonitor.SafeBool(waitNeg["waitMsCapped"]),
                "mon1637d26: negative wait not silent drop");
            JObject prevCap = Find(doc, "prev_cap1637");
            check(prevCap != null &&
                  BugMonitor.SafeBool(
                      prevCap["previousElapsedMsCapped"]),
                "mon1637d26: huge previous wait cap marked");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
