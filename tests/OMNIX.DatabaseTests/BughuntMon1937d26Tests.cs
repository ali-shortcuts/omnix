using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 19:37. Backlog: journal/mirror
// cap differences. Root class: the two monitors capped the
// same identity fields at different bounds (status journal
// 80 vs bug-doc 64, host 40 vs 32, waitingFor structured
// 100 vs 64) and only the mirror lowercased status/
// waitingFor, so one event stored two different identities
// and the truncation stamp existed on one side only (or
// measured the other side's pre-cut token). Same producer
// class: FailureReason pre-capped its text at 240 before
// the structured reason stamp (cap 100) measured it, so
// reasonChars reported 240 for a 300-char reason.
internal static class BughuntMon1937d26Tests
{
    private static string Rep(string pattern, int length)
    {
        var sb = new System.Text.StringBuilder();
        while (sb.Length < length) sb.Append(pattern);
        return sb.ToString().Substring(0, length);
    }

    private static bool Stamped(JObject o, string field,
        int chars)
    {
        return o != null &&
            BugMonitor.SafeBool(o[field + "Truncated"]) &&
            BugMonitor.SafeInt(o[field + "Chars"], 0) == chars;
    }

    private static string Val(JObject o, string field)
    {
        return o == null ? "null"
            : (string)o[field] ?? "absent";
    }

    private static JObject Find(JArray events,
        string operation)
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

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1937d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string oldBase = Logger.OverrideBaseDir;
        string oldHost = Logger.HostName;
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.OverrideBaseDir = dir;
            Logger.HostName = "Excel";
            // Host 36 chars: whole under journal cap 40,
            // cut under mirror cap 32.
            RuntimeDiagnosticJournal.BeginRequest(
                Rep("host_", 36), false, 1, 0, false);
            // Status 72 chars, mixed case: whole under
            // journal cap 80, cut+lowercased in mirror.
            RuntimeDiagnosticJournal.Event(
                "cap_probe1937", null,
                Rep("S", 65) + "_FAILED", null, null, null);
            // waitingFor 72 chars, mixed case: whole
            // under journal structured cap 100, cut+
            // lowercased in mirror (cap 64).
            RuntimeDiagnosticJournal.Event(
                "wait_probe1937", null, "failed", null,
                null, "waitingFor=" + Rep("W", 65) +
                "_STREAM;phaseElapsedMs=100");
            // Reason 300 chars: producer pre-cap 240 hid
            // the original from the reason stamp.
            RuntimeDiagnosticJournal.Event(
                "reason_probe1937", null, "failed", null,
                null, RuntimeDiagnosticJournal
                    .FailureReason(Rep("reasonword", 300)));
            // Guards: short identities stay whole and
            // unstamped on both sides.
            RuntimeDiagnosticJournal.Event(
                "short_probe1937", null, "failed", null,
                null, "waitingFor=provider_stream" +
                ";phaseElapsedMs=5");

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

            JObject jStart = Find(journalEvents,
                "request_start");
            JObject mStart = Find(mirrorEvents,
                "request_start");
            check(Stamped(jStart, "host", 36) &&
                  Stamped(mStart, "host", 36) &&
                  Val(jStart, "host") ==
                      Val(mStart, "host") &&
                  Val(jStart, "host").Length == 32,
                "mon1937d26: host cap/stamp agree" +
                " journal=" + Val(jStart, "host") +
                " mirror=" + Val(mStart, "host"));

            JObject jCap = Find(journalEvents,
                "cap_probe1937");
            JObject mCap = Find(mirrorEvents,
                "cap_probe1937");
            check(Stamped(jCap, "status", 72) &&
                  Stamped(mCap, "status", 72) &&
                  Val(jCap, "status") ==
                      Val(mCap, "status") &&
                  Val(jCap, "status").Length == 64 &&
                  Val(jCap, "status") ==
                      Val(jCap, "status")
                          .ToLowerInvariant(),
                "mon1937d26: status cap/case/stamp agree" +
                " journal=" + Val(jCap, "status") +
                " mirror=" + Val(mCap, "status"));

            JObject jWait = Find(journalEvents,
                "wait_probe1937");
            JObject mWait = Find(mirrorEvents,
                "wait_probe1937");
            check(Stamped(jWait, "waitingFor", 72) &&
                  Stamped(mWait, "waitingFor", 72) &&
                  Val(jWait, "waitingFor") ==
                      Val(mWait, "waitingFor") &&
                  Val(jWait, "waitingFor").Length == 64,
                "mon1937d26: waitingFor cap/case/stamp" +
                " agree journal=" +
                Val(jWait, "waitingFor") + " mirror=" +
                Val(mWait, "waitingFor"));

            JObject jReason = Find(journalEvents,
                "reason_probe1937");
            JObject mReason = Find(mirrorEvents,
                "reason_probe1937");
            check(Stamped(jReason, "reason", 300) &&
                  Stamped(mReason, "reason", 300),
                "mon1937d26: FailureReason original" +
                " length journal=" +
                (jReason == null ? "null"
                    : (jReason["reasonChars"] ?? "absent")
                        .ToString()) + " mirror=" +
                (mReason == null ? "null"
                    : (mReason["reasonChars"] ?? "absent")
                        .ToString()));

            JObject jShort = Find(journalEvents,
                "short_probe1937");
            JObject mShort = Find(mirrorEvents,
                "short_probe1937");
            check(jShort != null && mShort != null &&
                  jShort["statusTruncated"] == null &&
                  mShort["statusTruncated"] == null &&
                  jShort["waitingForTruncated"] == null &&
                  mShort["waitingForTruncated"] == null &&
                  Val(jShort, "waitingFor") ==
                      "provider_stream" &&
                  Val(mShort, "waitingFor") ==
                      "provider_stream" &&
                  RuntimeDiagnosticJournal.FailureReason(
                      "HTTP 404") == "reason=HTTP 404",
                "mon1937d26 guard: short identities" +
                " whole/unstamped, short reason exact");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            Logger.OverrideBaseDir = oldBase;
            Logger.HostName = oldHost;
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }
}
